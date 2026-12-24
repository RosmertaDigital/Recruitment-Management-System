using System.Net;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;

namespace RMS.Tests;

public sealed class CandidateTests(RmsApp app) : IClassFixture<RmsApp>
{
    [Theory]
    [InlineData("98765 43210", "919876543210")]
    [InlineData("09876543210", "919876543210")]
    [InlineData("+91-98765-43210", "919876543210")]
    [InlineData("+44 20 7946 0958", "442079460958")]
    [InlineData("0044 20 7946 0958", "442079460958")]
    [InlineData("12345", null)]
    [InlineData("call me", null)]
    public void Mobile_numbers_are_compared_in_one_form(string typed, string? key) => Assert.Equal(key, ContactRules.MobileKey(typed));

    // ---------------------------------------------------------------- registration
    [Fact]
    public async Task A_recruiter_registers_a_candidate_with_resume_consent_and_application()
    {
        var scene = await AtsScene.CreateAsync(app);
        var form = await scene.FormAsync();
        form.JobId = scene.JobId;
        var d = await scene.CandidateDetailAsync(scene.Recruiter, await scene.SaveAsync(scene.Recruiter, form, AtsScene.Pdf("Kubernetes and Postgres")));
        Assert.StartsWith("CAN-", d.CandidateNo);
        Assert.Equal(["C#", "SQL"], d.Skills.Order());
        Assert.NotNull(d.Consent);
        Assert.Equal(1, d.Resume!.VersionNo);
        Assert.Equal("Applied", Assert.Single(d.Applications).Pipeline);
        Assert.Empty(d.Missing);
    }

    [Fact]
    public async Task Contact_details_are_required_and_checked()
    {
        var scene = await AtsScene.CreateAsync(app);
        var form = await scene.FormAsync();
        (form.Email, form.Mobile) = (null, null);
        Assert.Equal("Email", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SaveAsync(scene.Recruiter, form))).Field);
        form.Mobile = "12";
        Assert.Equal("Mobile", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SaveAsync(scene.Recruiter, form))).Field);
    }

    [Fact]
    public async Task A_referral_source_needs_the_employee()
    {
        var scene = await AtsScene.CreateAsync(app);
        var form = await scene.FormAsync();
        form.SourceId = await scene.SourceAsync("REFERRAL");
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SaveAsync(scene.Recruiter, form));
        form.SourceEmployeeId = scene.Hiring.Requester.EmployeeId;
        Assert.NotNull((await scene.CandidateDetailAsync(scene.Recruiter, await scene.SaveAsync(scene.Recruiter, form))).SourceEmployeeName);
    }

    [Fact]
    public async Task Editing_with_an_old_version_is_refused()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.CandidateAsync();
        var (first, second) = (await EditFormAsync(scene, id), await EditFormAsync(scene, id));
        first.CurrentCompany = "Newer";
        await scene.SaveAsync(scene.Recruiter, first);
        second.CurrentCompany = "Older";
        await Assert.ThrowsAsync<StaleRecordException>(() => scene.SaveAsync(scene.Recruiter, second));
    }

    private static Task<CandidateForm> EditFormAsync(AtsScene scene, int id) => scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().GetFormAsync(id));

    [Fact]
    public async Task Ctc_is_hidden_without_permission_and_survives_an_edit()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.CandidateAsync();
        await app.ExecuteAsync("""
            INSERT INTO role_master (role_code, role_name) VALUES ('NO_CTC', 'No CTC') ON CONFLICT DO NOTHING;
            INSERT INTO role_permission SELECT (SELECT role_id FROM role_master WHERE role_code = 'NO_CTC'), unnest(ARRAY['candidates.view', 'candidates.manage']) ON CONFLICT DO NOTHING;
            """);
        var user = await app.CreateUserAsync("NO_CTC", "RTL");
        Assert.Null((await scene.CandidateDetailAsync(user, id)).ExpectedCtc);
        var form = await scene.AsAsync(user, s => s.GetRequiredService<CandidateService>().GetFormAsync(id));
        Assert.Null(form.ExpectedCtc);
        (form.CurrentCompany, form.ExpectedCtc) = ("Changed", 1);
        await scene.SaveAsync(user, form);
        Assert.Equal(1_000_000, (await scene.CandidateDetailAsync(scene.Recruiter, id)).ExpectedCtc);
        // A filter would reveal the amount as well.
        var found = await scene.AsAsync(user, s => s.GetRequiredService<CandidateService>().ListAsync(new CandidateQuery { MinCtc = 900_000_000, Search = form.FullName }));
        Assert.Equal(1, found.Total);
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log, jsonb_array_elements(changes) x WHERE x->>'field' LIKE '%CTC%' AND concat(x->>'from', x->>'to') ~ '[0-9]'"));
    }

    // ---------------------------------------------------------------- duplicates
    [Fact]
    public async Task The_same_mobile_in_another_format_stops_the_save()
    {
        var scene = await AtsScene.CreateAsync(app);
        var first = await scene.FormAsync();
        var id = await scene.SaveAsync(scene.Recruiter, first);
        var second = await scene.FormAsync();
        second.Mobile = "+91 " + first.Mobile;
        var match = Assert.Single((await Assert.ThrowsAsync<DuplicateFoundException>(() => scene.SaveAsync(scene.Recruiter, second))).Matches);
        Assert.Equal((id, true, true), (match.CandidateId, match.IsHere, match.SameMobile));

        second.DuplicateChoice = "Separate";
        await Assert.ThrowsAsync<DuplicateReasonException>(() => scene.SaveAsync(scene.Recruiter, second));
        second.SeparateReason = "Brother, shares the phone";
        var other = await scene.SaveAsync(scene.Recruiter, second);
        Assert.NotEqual(id, other);
        Assert.True((await scene.CandidateDetailAsync(scene.Recruiter, other)).HasOpenDuplicate);
    }

    [Fact]
    public async Task Another_company_shares_the_person_but_not_the_profile()
    {
        var (rtl, ral) = (await AtsScene.CreateAsync(app), await AtsScene.CreateAsync(app, "RAL"));
        var form = await rtl.FormAsync();
        var id = await rtl.SaveAsync(rtl.Recruiter, form, AtsScene.Pdf("Secret project"));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => ral.CandidateDetailAsync(ral.Recruiter, id));

        var again = await ral.FormAsync();
        (again.Email, again.CurrentCompany) = (form.Email!.ToUpperInvariant(), "Other view");
        var match = Assert.Single((await Assert.ThrowsAsync<DuplicateFoundException>(() => ral.SaveAsync(ral.Recruiter, again))).Matches);
        Assert.False(match.IsHere);

        again.DuplicateChoice = "Use";
        Assert.Equal(id, await ral.SaveAsync(ral.Recruiter, again));
        var seen = await ral.CandidateDetailAsync(ral.Recruiter, id);
        Assert.Equal((form.FullName, "Other view"), (seen.FullName, seen.CurrentCompany));
        Assert.Empty(seen.Resumes);
        Assert.Equal("Acme", (await rtl.CandidateDetailAsync(rtl.Recruiter, id)).CurrentCompany);
    }

    [Fact]
    public async Task Two_recruiters_registering_one_person_at_once_create_one_record()
    {
        var scene = await AtsScene.CreateAsync(app);
        var form = await scene.FormAsync();
        async Task<bool> TryAsync()
        {
            var copy = await scene.FormAsync();
            (copy.Email, copy.Mobile) = (form.Email, form.Mobile);
            try { await scene.SaveAsync(scene.Recruiter, copy); return true; }
            catch (DuplicateFoundException) { return false; }
        }
        var results = await Task.WhenAll(TryAsync(), TryAsync(), TryAsync());
        Assert.Single(results, r => r);
    }

    [Fact]
    public async Task Merging_moves_everything_to_the_kept_record()
    {
        var scene = await AtsScene.CreateAsync(app);
        var first = await scene.FormAsync();
        var kept = await scene.SaveAsync(scene.Recruiter, first);
        var second = await scene.FormAsync();
        (second.Email, second.DuplicateChoice, second.SeparateReason, second.Skills) = (first.Email, "Separate", "Not sure", "Go");
        var gone = await scene.SaveAsync(scene.Recruiter, second, AtsScene.Docx("Go developer"));
        var application = await scene.ApplyAsync(gone);
        var duplicate = await app.ScalarAsync<int>("SELECT duplicate_id FROM candidate_duplicate WHERE second_candidate_id = @gone", new { gone });

        await Assert.ThrowsAsync<ForbiddenException>(() => DecideAsync(scene.Recruiter));
        await DecideAsync(scene.Hiring.Hr);
        Assert.Equal(kept, (await scene.CandidateDetailAsync(scene.Recruiter, gone)).MergedIntoId);
        var d = await scene.CandidateDetailAsync(scene.Recruiter, kept);
        Assert.Contains("Go", d.Skills);
        Assert.NotNull(d.Resume);
        Assert.Equal(application, Assert.Single(d.Applications).ApplicationId);
        Assert.False(d.HasOpenDuplicate);

        Task DecideAsync(TestUser user) => scene.AsAsync(user, s => s.GetRequiredService<CandidateDuplicateService>().DecideAsync(new DuplicateDecisionForm { DuplicateId = duplicate, KeepCandidateId = kept }));
    }

    // ---------------------------------------------------------------- resumes and search
    [Fact]
    public async Task Resume_versions_are_kept_and_the_newest_is_searched()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (one, two) = (RmsApp.Unique("wordone"), RmsApp.Unique("wordtwo"));
        var id = await scene.SaveAsync(scene.Recruiter, await scene.FormAsync(), AtsScene.Pdf($"Knows {one}"));
        Assert.Equal(1, await FindAsync(one));
        await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().UploadResumeAsync(id, AtsScene.Docx($"Knows {two}")));
        Assert.Equal((0, 1), (await FindAsync(one), await FindAsync(two)));
        var d = await scene.CandidateDetailAsync(scene.Recruiter, id);
        Assert.Equal([2, 1], d.Resumes.Select(r => r.VersionNo));

        async Task<long> FindAsync(string word) => (await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().ListAsync(new CandidateQuery { Keywords = word }))).Total;
    }

    [Fact]
    public async Task A_file_that_only_claims_to_be_a_pdf_is_refused_and_leaves_nothing_behind()
    {
        var scene = await AtsScene.CreateAsync(app);
        var form = await scene.FormAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SaveAsync(scene.Recruiter, form, AtsScene.Upload("resume.pdf", "MZ not a pdf"u8.ToArray())));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM candidate WHERE full_name = @FullName", new { form.FullName }));
    }

    [Fact]
    public async Task The_resume_preview_may_be_framed_only_by_our_own_pages()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.SaveAsync(scene.Recruiter, await scene.FormAsync(), AtsScene.Pdf("Hello"));
        var resume = (await scene.CandidateDetailAsync(scene.Recruiter, id)).Resume!.ResumeId;
        var client = await app.SignInAsync(scene.Recruiter);
        var inline = await client.GetAsync($"/Candidates/Details/{id}?handler=Resume&resumeId={resume}&inline=true");
        Assert.Equal("application/pdf", inline.Content.Headers.ContentType!.MediaType);
        Assert.Contains("frame-ancestors 'self'", string.Join("", inline.Headers.GetValues("Content-Security-Policy")));
        Assert.Null(inline.Content.Headers.ContentDisposition);
        var download = await client.GetAsync($"/Candidates/Details/{id}?handler=Resume&resumeId={resume}");
        Assert.Contains("frame-ancestors 'none'", string.Join("", download.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);

        var stranger = await app.SignInAsAsync("RECRUITER", "RAL");
        Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync($"/Candidates/Details/{id}?handler=Resume&resumeId={resume}"));
    }

    [Fact]
    public async Task Filters_combine_and_sorting_works()
    {
        var scene = await AtsScene.CreateAsync(app);
        var marker = RmsApp.Unique("Filter");
        foreach (var (years, notice) in new[] { (2m, 15), (5m, 30), (9m, 90) })
        {
            var form = await scene.FormAsync();
            (form.FullName, form.TotalExperience, form.RelevantExperience, form.NoticeDays) = ($"{marker} {years}", years, 1, notice);
            await scene.SaveAsync(scene.Recruiter, form);
        }
        Task<PageResult<CandidateRow>> ListAsync(CandidateQuery q) { q.Search = marker; return scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().ListAsync(q)); }
        Assert.Equal(2, (await ListAsync(new() { MinExperience = 4 })).Total);
        Assert.Equal(1, (await ListAsync(new() { MinExperience = 4, MaxNotice = 45, Skill = "sql", Designation = "develop", Location = "guru", Qualification = "b.tech", MaxCtc = 1_000_000 })).Total);
        Assert.Equal(3, (await ListAsync(new() { AvailableBy = IndianTimeZone.Today.AddDays(120) })).Total);
        Assert.Equal(3, (await ListAsync(new() { Applications = "none" })).Total);
        foreach (var sort in new[] { "name", "experience", "notice", "added", "newest" }) Assert.Equal(3, (await ListAsync(new() { Sort = sort, Desc = true })).Items.Count);
        Assert.Equal($"{marker} 9", (await ListAsync(new() { Sort = "experience", Desc = true })).Items[0].FullName);
    }

    // ---------------------------------------------------------------- consent
    [Fact]
    public async Task Consent_keeps_its_notice_version_and_can_be_withdrawn()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.CandidateAsync();
        await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().WithdrawConsentAsync(id, "Asked by email"));
        var d = await scene.CandidateDetailAsync(scene.Recruiter, id);
        Assert.Null(d.Consent);
        Assert.Equal("Asked by email", Assert.Single(d.Consents).WithdrawnReason);
        await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().RecordConsentAsync(new ConsentForm { CandidateId = id, Method = "Phone", GivenOn = IndianTimeZone.Today }));
        Assert.NotNull((await scene.CandidateDetailAsync(scene.Recruiter, id)).Consent);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateService>().RecordConsentAsync(new ConsentForm { CandidateId = id, Method = "Phone", GivenOn = IndianTimeZone.Today.AddDays(1) })));
    }

    [Fact]
    public async Task Only_group_wide_administrators_publish_the_privacy_notice()
    {
        Task PublishAsync(TestUser user) => app.AsAsync(user, "RTL", s => s.GetRequiredService<PrivacyNoticeService>().PublishAsync(string.Concat(Enumerable.Repeat("The new text of the notice. ", 6))));
        await Assert.ThrowsAsync<ForbiddenException>(async () => await PublishAsync(await app.CreateUserAsync("COMPANY_ADMIN", "RTL")));
        await PublishAsync(await app.CreateUserAsync("SUPER_ADMIN", null));
        Assert.Equal(2, await app.ScalarAsync<int>("SELECT max(version_no) FROM privacy_notice"));
        await Assert.ThrowsAnyAsync<Exception>(() => app.ExecuteAsync("UPDATE privacy_notice SET notice_text = 'x'"));
    }

    // ---------------------------------------------------------------- import
    private static UploadedFile Workbook(byte[] template, params string?[][] rows)
    {
        using var book = new XLWorkbook(new MemoryStream(template));
        var sheet = book.Worksheet("Candidates");
        for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) sheet.Cell(r + 2, c + 1).Value = rows[r][c];
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return AtsScene.Upload("people.xlsx", stream.ToArray());
    }

    private static string?[] Row(string? name, string? email, string source = "Naukri", string? years = "3")
    {
        var row = new string?[20];
        (row[0], row[1], row[5], row[9], row[16], row[18]) = (name, email, years, "Excel, Tally", source, "By email");
        return row;
    }

    [Fact]
    public async Task An_import_shows_problems_first_and_adds_only_valid_rows()
    {
        var scene = await AtsScene.CreateAsync(app);
        var source = await app.ScalarAsync<string>("SELECT recruitment_source_name FROM recruitment_source_master WHERE recruitment_source_code = 'NAUKRI'");
        var (a, b) = (RmsApp.Unique("ImportA"), RmsApp.Unique("ImportB"));
        var template = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().TemplateAsync());
        var file = Workbook(template, Row(a, a + "@mail.test", source), Row(b, a + "@mail.test", source), Row(null, "x@mail.test", source), Row(b, b + "@mail.test", "Nowhere"), Row(b, "bad address", source, "many"));

        var import = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().UploadAsync(file, scene.JobId));
        var preview = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().PreviewAsync(import));
        Assert.Equal((5, 1), (preview.Rows.Count, preview.ValidCount));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM candidate WHERE full_name = @a", new { a }));

        var other = await app.CreateUserAsync("RECRUITER", "RTL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => scene.AsAsync(other, s => s.GetRequiredService<CandidateImportService>().PreviewAsync(import)));

        var result = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().ConfirmAsync(import));
        Assert.Equal((1, 0, 1, 4), (result.Added, result.Linked, result.Applied, result.Skipped.Count));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().ConfirmAsync(import)));
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM candidate WHERE full_name = @a", new { a }));
    }

    [Fact]
    public async Task An_import_refuses_other_files()
    {
        var scene = await AtsScene.CreateAsync(app);
        Task UploadAsync(UploadedFile file) => scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<CandidateImportService>().UploadAsync(file, null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => UploadAsync(AtsScene.Upload("people.csv", [1, 2])));
        await Assert.ThrowsAsync<BusinessRuleException>(() => UploadAsync(AtsScene.Upload("people.xlsx", [1, 2])));
        using var book = new XLWorkbook();
        book.AddWorksheet("Candidates").Cell(1, 1).Value = "Something else";
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        await Assert.ThrowsAsync<BusinessRuleException>(() => UploadAsync(AtsScene.Upload("people.xlsx", stream.ToArray())));
    }

    // ---------------------------------------------------------------- referrals
    [Fact]
    public async Task An_employee_refers_someone_and_sees_only_the_outcome()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (employee, _) = await scene.Hiring.PersonAsync("INTERVIEWER");
        var name = RmsApp.Unique("Friend");
        var form = new ReferralForm { JobId = scene.JobId, FullName = name, Email = name + "@mail.test", HasAgreed = true };
        Task ReferAsync() => scene.AsAsync(employee, s => s.GetRequiredService<ReferralService>().ReferAsync(form, AtsScene.Pdf("Friend")));
        await Assert.ThrowsAsync<RecordNotFoundException>(ReferAsync); // Not an internal opening, so its existence is not revealed.
        await app.ExecuteAsync("UPDATE job SET is_internal = true WHERE job_id = @JobId", new { scene.JobId });
        await ReferAsync();
        var mine = Assert.Single(await scene.AsAsync(employee, s => s.GetRequiredService<ReferralService>().MineAsync()));
        Assert.Equal((name, "In review"), (mine.FullName, mine.Display.Text));
        await ReferAsync(); // Referring somebody known gives the same answer and no second application.
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM application JOIN candidate USING (candidate_id) WHERE full_name = @name", new { name }));
        Assert.True(await scene.Hiring.NotificationsAsync(scene.Recruiter, "New referral") >= 1);
        Assert.Equal(HttpStatusCode.Forbidden, await (await app.SignInAsync(employee)).StatusAsync("/Candidates"));
    }
}