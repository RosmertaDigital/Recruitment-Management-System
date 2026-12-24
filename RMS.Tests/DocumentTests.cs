using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Shared;
using RMS.Libraries.Verification;
using D = RMS.Libraries.CandidateDocuments.DocumentStatus;

namespace RMS.Tests;

/// <summary>Documents, the upload link of the candidate, and background verification.</summary>
public sealed class DocumentTests(RmsApp app) : IClassFixture<RmsApp>
{
    // ---------------------------------------------------------------- uploads and verification
    [Fact]
    public async Task A_rejected_document_is_uploaded_again_and_every_upload_is_kept()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var document = await scene.UploadAsync(id, "Educational");
        var first = (await scene.DocumentAsync(id, "Educational")).Current!.SubmissionId;
        Task Review(string decision, int submission, string? note = null) => scene.AsAsync<DocumentService>(scene.Hr, s => s.ReviewAsync(new DocumentReviewForm { ApplicationId = id, DocumentId = document, SubmissionId = submission, Decision = decision, Note = note }));

        await Assert.ThrowsAsync<BusinessRuleException>(() => Review("Reject", first));
        await Review("Reject", first, "Page 2 is missing");
        var row = await scene.DocumentAsync(id, "Educational");
        Assert.Equal((D.Rejected, "Page 2 is missing"), (row.Status, row.Note));
        await scene.UploadAsync(id, "Educational");
        await Assert.ThrowsAsync<BusinessRuleException>(() => Review("Verify", first)); // Somebody still looks at the old upload.
        await Review("Verify", (await scene.DocumentAsync(id, "Educational")).Current!.SubmissionId);
        row = await scene.DocumentAsync(id, "Educational");
        Assert.Equal((D.Verified, 2, "Rejected"), (row.Status, row.Submissions.Count, row.Submissions[1].Status));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.UploadAsync(id, "Educational"));
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.AsAsync<DocumentService>(scene.Ats.Recruiter, s => s.ReviewAsync(new DocumentReviewForm { ApplicationId = id, DocumentId = document, SubmissionId = first, Decision = "Reject", Note = "x" })));
    }

    [Fact]
    public async Task Only_real_pdf_and_picture_files_are_accepted()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var document = (await scene.DocumentAsync(id, "PAN")).ApplicationDocumentId;
        Task Upload(params Libraries.Files.UploadedFile[] files) => scene.AsAsync<DocumentService>(scene.Hr, s => s.UploadAsync(id, document, files));
        foreach (var bad in new[] { AtsScene.Upload("pan.exe", [77, 90, 0]), AtsScene.Upload("pan.pdf", [77, 90, 0, 1, 2]), AtsScene.Upload("pan.png", Encoding.ASCII.GetBytes("<html>")), AtsScene.Docx("x", "pan.docx"), AtsScene.Upload("pan.pdf", []) })
            Assert.Equal("File", (await Assert.ThrowsAsync<BusinessRuleException>(() => Upload(bad))).Field);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Upload());
        await Assert.ThrowsAsync<BusinessRuleException>(() => Upload([.. Enumerable.Range(0, 6).Select(i => AtsScene.Pdf("x", $"{i}.pdf"))]));
        Assert.Equal(D.Requested, (await scene.DocumentAsync(id, "PAN")).Status);
    }

    [Fact]
    public async Task Confidential_documents_open_only_for_the_right_people()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var names = new[] { "PAN", "Bank statement", "Educational" };
        foreach (var name in names) await scene.UploadAsync(id, name);
        async Task<string> Url(string name) => $"/Documents/Details/{id}?handler=File&fileId={(await scene.DocumentAsync(id, name)).Current!.Files[0].FileId}";
        var (pan, bank, education) = (await Url(names[0]), await Url(names[1]), await Url(names[2]));

        async Task Check(TestUser user, HttpStatusCode panStatus, HttpStatusCode bankStatus, HttpStatusCode educationStatus)
        {
            var client = await app.SignInAsync(user);
            Assert.Equal((panStatus, bankStatus, educationStatus), (await client.StatusAsync(pan), await client.StatusAsync(bank), await client.StatusAsync(education)));
        }
        const HttpStatusCode yes = HttpStatusCode.OK, no = HttpStatusCode.Forbidden, hidden = HttpStatusCode.NotFound;
        await Check(scene.Ats.Recruiter, no, no, yes);
        await Check(scene.Hr, yes, yes, yes);
        await Check(await app.CreateUserAsync("DOC_VERIFIER", "RTL"), yes, yes, yes);
        await Check(await app.CreateUserAsync("BGV_EXECUTIVE", "RTL"), yes, no, yes);
        await Check(scene.Ats.Hiring.Requester.User, hidden, hidden, hidden);
        await Check(scene.Management, hidden, hidden, hidden);
        await Check(await app.CreateUserAsync("HR_HEAD", "RAL"), hidden, hidden, hidden);
        Assert.Equal(5, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE action = 'Opened' AND entity_name LIKE '%' || @FullName || '%'", new { (await scene.Ats.DetailAsync(id)).Scope.FullName }));
        Assert.DoesNotContain("handler=Preview&amp;documentId=" + (await scene.DocumentAsync(id, "PAN")).ApplicationDocumentId, await (await app.SignInAsync(scene.Ats.Recruiter)).TextAsync($"/Documents/Details/{id}"));
    }

    [Fact]
    public async Task A_document_can_be_added_or_left_out_with_a_reason()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var statement = await scene.DocumentAsync(id, "Bank statement");
        Task Waive(string? reason, int version) => scene.AsAsync<DocumentService>(scene.Ats.Recruiter, s => s.WaiveAsync(new DocumentWaiveForm { ApplicationId = id, DocumentId = statement.ApplicationDocumentId, RowVersion = version, Reason = reason }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Waive(null, statement.RowVersion));
        await Waive("First job", statement.RowVersion);
        await Assert.ThrowsAsync<StaleRecordException>(() => Waive("Again", statement.RowVersion));
        Assert.Equal(7, (await scene.DocumentsAsync(id)).Needed);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.UploadAsync(id, "Bank statement"));
        await scene.AsAsync<DocumentService>(scene.Ats.Recruiter, async s =>
        {
            var type = (await s.TypesAsync(id)).First(t => t.Name.StartsWith("Relieving"));
            await s.RequestAsync(new DocumentRequestForm { ApplicationId = id, DocumentTypeId = type.Id });
            await Assert.ThrowsAsync<BusinessRuleException>(() => s.RequestAsync(new DocumentRequestForm { ApplicationId = id, DocumentTypeId = type.Id }));
        });
    }

    // ---------------------------------------------------------------- the upload link
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, int documentId, byte[] bytes, string name)
    {
        var token = Regex.Match(await client.TextAsync(url), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(documentId.ToString()), "documentId" }, { new ByteArrayContent(bytes), "files", name } };
        return await client.PostAsync(url, content);
    }

    private static byte[] Bytes(Libraries.Files.UploadedFile file) { using var copy = new MemoryStream(); using var content = file.Open(); content.CopyTo(copy); return copy.ToArray(); }

    [Fact]
    public async Task A_candidate_uploads_through_the_link_without_a_login()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var token = await scene.LinkAsync(id);
        var (client, url) = (app.Browser(), $"/Upload/{token}");
        var html = await client.TextAsync(url);
        Assert.Contains("PAN card", html);
        Assert.DoesNotContain("/Applications", html); // Nothing of the application behind the login.
        Assert.DoesNotMatch("<script(?![^>]*src=)| style=\"", html);

        var pan = (await scene.DocumentAsync(id, "PAN")).ApplicationDocumentId;
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(client, url, pan, Bytes(AtsScene.Pdf("PAN", "mypan.pdf")), "mypan.pdf")).StatusCode);
        var row = await scene.DocumentAsync(id, "PAN");
        Assert.Equal((D.Uploaded, null, "mypan.pdf"), (row.Status, row.Current!.SubmittedByName, row.Current.Files[0].FileName));
        html = await client.TextAsync(url);
        Assert.Contains("Received", html);
        Assert.DoesNotContain("mypan.pdf", html); // Whoever has the link can add, never read.
        Assert.Equal(1, await scene.Ats.Hiring.NotificationsAsync(scene.Ats.Recruiter, "Document to verify"));

        await SendAsync(client, url, pan, [77, 90, 1], "virus.pdf");
        Assert.Single((await scene.DocumentAsync(id, "PAN")).Submissions);
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM upload_link WHERE token_hash = @token", new { token })); // Only a hash is stored.
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE user_name = 'Candidate (upload link)' AND entity_id = @pan::text", new { pan }));

        // What was wrong is shown until the candidate has sent it again.
        await app.ExecuteAsync("UPDATE application_document SET status = 'Rejected', note = 'The photo is blurred.' WHERE application_document_id = @pan", new { pan });
        Assert.Contains("The photo is blurred.", await client.TextAsync(url));
        await SendAsync(client, url, pan, Bytes(AtsScene.Pdf("PAN", "again.pdf")), "again.pdf");
        Assert.DoesNotContain("The photo is blurred.", await client.TextAsync(url));
    }

    [Fact]
    public async Task A_link_reaches_only_its_own_candidate()
    {
        var scene = await OfferScene.CreateAsync(app, vacancies: 2);
        var (mine, other) = (await scene.SelectedAsync(), await scene.SelectedAsync());
        var token = await scene.LinkAsync(mine);
        var foreign = (await scene.DocumentAsync(other, "PAN")).ApplicationDocumentId;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(app.Browser(), $"/Upload/{token}", foreign, Bytes(AtsScene.Pdf("x")), "x.pdf")).StatusCode);
        Assert.Equal(D.Requested, (await scene.DocumentAsync(other, "PAN")).Status);
    }

    [Fact]
    public async Task A_link_ends_when_it_should()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var pan = (await scene.DocumentAsync(id, "PAN")).ApplicationDocumentId;
        var client = app.Browser();
        Task<HttpStatusCode> Open(string token) => client.StatusAsync($"/Upload/{token}");
        async Task Dead(string token)
        {
            Assert.Equal(HttpStatusCode.NotFound, await Open(token));
            await using var scope = app.Services.CreateAsyncScope();
            Assert.False(await scope.ServiceProvider.GetRequiredService<DocumentService>().PortalUploadAsync(token, pan, [AtsScene.Pdf("x")]));
        }

        await Dead("guess");
        var broken = new HttpRequestMessage(HttpMethod.Get, "/Upload/guess") { Content = new ByteArrayContent([]) };
        broken.Content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=x");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(broken)).StatusCode);
        var first = await scene.LinkAsync(id);
        Assert.Equal(HttpStatusCode.OK, await Open(first));
        var second = await scene.LinkAsync(id);
        await Dead(first); // Replaced.
        await scene.AsAsync<DocumentService>(scene.Ats.Recruiter, s => s.RevokeLinkAsync(id));
        await Dead(second); // Ended by the recruiter.
        var third = await scene.LinkAsync(id);
        await app.ExecuteAsync("UPDATE upload_link SET created_on = now() - interval '9 days', expires_on = now() - interval '1 minute' WHERE application_id = @id AND revoked_on IS NULL", new { id });
        await Dead(third); // Expired.
        var fourth = await scene.LinkAsync(id);
        await scene.Ats.ActAsync(id, ApplicationAction.Hold, scene.Hr, "Budget check");
        await Dead(fourth); // On hold.
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.LinkAsync(id));
        Assert.Equal(D.Requested, await app.ScalarAsync<string>("SELECT status FROM application_document WHERE application_document_id = @pan", new { pan }));
    }

    [Fact]
    public async Task Too_many_requests_to_the_upload_page_are_refused()
    {
        await using var strict = app.WithWebHostBuilder(b => b.UseSetting("Security:UploadRequestsPerMinute", "3"));
        var client = strict.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync("/Upload/guess" + i));
        var refused = await client.GetAsync("/Upload/guess");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Too many attempts", html);
        Assert.DoesNotContain("Go to", html); // Candidates have no login to go to.
    }

    // ---------------------------------------------------------------- background verification
    private static FindingForm Finding(int id, CheckItemRow item, string status, int? documentType = null) => new() { ApplicationId = id, ItemId = item.ItemId, RowVersion = item.RowVersion, Status = status, Comments = "Zirkon finding", DocumentTypeId = documentType };

    [Fact]
    public async Task A_discrepancy_needs_an_exception_from_the_hr_head()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var bgv = await app.CreateUserAsync("BGV_EXECUTIVE", "RTL");
        Task Do(TestUser user, Func<VerificationService, Task> action) => scene.AsAsync(user, action);
        async Task Decide(TestUser user, string action, string? comments = "Reviewed") { var version = (await scene.VerificationAsync(id)).Check!.RowVersion; await Do(user, s => s.DecideAsync(new CheckDecisionForm { ApplicationId = id, RowVersion = version, Action = action, Comments = comments })); }

        await Do(bgv, s => s.StartAsync(id, "Check Agency"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Do(bgv, s => s.StartAsync(id, null)));
        var items = (await scene.VerificationAsync(id, bgv)).Check!.Items;
        Assert.Equal(4, items.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Decide(bgv, "Complete"));
        foreach (var item in items.Skip(1)) await Do(bgv, s => s.AddFindingAsync(Finding(id, item, "Clear"), null));
        await Do(bgv, s => s.AddFindingAsync(Finding(id, items[0], "Discrepancy"), AtsScene.Pdf("Report", "report.pdf")));
        await Assert.ThrowsAsync<StaleRecordException>(() => Do(bgv, s => s.AddFindingAsync(Finding(id, items[0], "Clear"), null)));
        await Decide(bgv, "Complete");
        Assert.Equal(VerificationStatus.Discrepancy, (await scene.VerificationAsync(id)).Check!.Status);
        Assert.Equal(1, await scene.Ats.Hiring.NotificationsAsync(scene.HrHead, "Background verification completed"));

        await Assert.ThrowsAsync<ForbiddenException>(() => Decide(bgv, "Exception"));
        await Assert.ThrowsAsync<ForbiddenException>(() => Decide(scene.Hr, "Exception"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Decide(scene.HrHead, "Exception", null));
        await Decide(scene.HrHead, "Exception");
        var check = (await scene.VerificationAsync(id)).Check!;
        Assert.Equal((VerificationStatus.Exception, 2), (check.Status, check.Decisions.Count));

        // What was found stays inside the verification.
        foreach (var user in new[] { scene.Ats.Recruiter, scene.Ats.Hiring.Requester.User, scene.Management })
        {
            var client = await app.SignInAsync(user);
            Assert.NotEqual(HttpStatusCode.OK, await client.StatusAsync($"/Verification/Details/{id}"));
            var html = await client.TextAsync($"/Applications/Details/{id}");
            Assert.DoesNotContain("Discrepancy", html);
            Assert.DoesNotContain("exception", html);
        }
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT (SELECT count(*) FROM audit_log WHERE changes::text LIKE '%Zirkon%') + (SELECT count(*) FROM candidate_event WHERE concat(title, detail) LIKE '%Zirkon%') + (SELECT count(*) FROM notification WHERE message LIKE '%Zirkon%')"));
        await Assert.ThrowsAnyAsync<Exception>(() => app.ExecuteAsync("DELETE FROM background_check_finding"));
        Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsAsync("HR_HEAD", "RAL")).StatusAsync($"/Verification/Details/{id}"));
    }

    [Fact]
    public async Task Verification_asks_for_a_document_again()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        await scene.UploadAsync(id, "PAN");
        await scene.AsAsync<VerificationService>(scene.Hr, s => s.StartAsync(id, null));
        var item = (await scene.VerificationAsync(id)).Check!.Items[0];
        var type = (await scene.DocumentAsync(id, "PAN")).DocumentTypeId;
        await scene.AsAsync<VerificationService>(scene.Hr, s => s.AddFindingAsync(Finding(id, item, "NeedsInformation", type), null));
        var pan = await scene.DocumentAsync(id, "PAN");
        Assert.Equal(D.Rejected, pan.Status);
        Assert.DoesNotContain("Zirkon", pan.Note); // The candidate reads this note.
        await scene.UploadAsync(id, "PAN");
    }

    [Fact]
    public async Task References_are_recorded_once()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        await scene.AsAsync<VerificationService>(scene.Hr, s => s.AddReferenceAsync(new ReferenceForm { ApplicationId = id, RefereeName = "Asha Rao", Organization = "Acme", Relationship = "Former manager", Contact = "asha@acme.test" }));
        async Task Complete(string status, string? outcome)
        {
            var r = (await scene.VerificationAsync(id)).References.Single();
            await scene.AsAsync<VerificationService>(scene.Hr, s => s.CompleteReferenceAsync(new ReferenceResultForm { ApplicationId = id, ReferenceCheckId = r.ReferenceCheckId, RowVersion = r.RowVersion, Status = status, Outcome = outcome, Comments = "Called" }));
        }
        await Assert.ThrowsAsync<BusinessRuleException>(() => Complete("Completed", null));
        await Complete("NotReachable", null);
        await Complete("Completed", "Positive");
        await Assert.ThrowsAsync<BusinessRuleException>(() => Complete("Completed", "Negative"));
    }
}