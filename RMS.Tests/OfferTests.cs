using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Compensation;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;
using UglyToad.PdfPig;
using A = RMS.Libraries.Applications.ApplicationAction;
using L = RMS.Libraries.Offers.LetterStatus;
using P = RMS.Libraries.Compensation.ProposalStatus;
using S = RMS.Libraries.Applications.ApplicationStatus;

namespace RMS.Tests;

/// <summary>From the selection to the accepted offer letter.</summary>
public sealed class OfferTests(RmsApp app) : IClassFixture<RmsApp>
{
    private const string Loi = LetterTypes.Loi, Offer = LetterTypes.Offer;
    private Task<int> ReservedAsync(OfferScene scene) => app.ScalarAsync<int>("SELECT count(*) FROM vacancy v JOIN job j USING (requisition_id) WHERE j.job_id = @JobId AND v.status = 'Reserved'", new { scene.Ats.JobId });

    [Fact]
    public async Task From_selection_to_an_accepted_offer()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        Assert.Equal(S.Documentation, await scene.PipelineAsync(id));
        Assert.Equal(8, (await scene.DocumentsAsync(id)).Documents.Count);
        Assert.Equal(1, await scene.Ats.Hiring.NotificationsAsync(scene.HrHead, "Propose the salary"));

        Assert.True(await scene.ProposeAsync(id));
        Assert.Equal(S.SalaryApproval, await scene.PipelineAsync(id));
        Assert.Null((await scene.SalaryPageAsync(id, scene.Management)).SalaryTaskId); // The HR Head decides first.
        await scene.DecideSalaryAsync(scene.HrHead, id);
        await scene.DecideSalaryAsync(scene.Management, id);
        Assert.Equal(S.ManagementApproval, await scene.PipelineAsync(id));

        await scene.SendHireAsync(id);
        var seen = await scene.SalaryPageAsync(id, scene.Management);
        Assert.Equal((2, "Best fit for the team", "Fleet platform"), (seen.Rounds.Count(r => r.IsDone), seen.Facts.SelectionJustification, seen.Hirings[0].Project));
        await scene.DecideHireAsync(id);
        Assert.Equal(S.OfferPreparation, await scene.PipelineAsync(id));

        await scene.PrepareAsync(id);
        await scene.SubmitLetterAsync(id);
        await scene.DecideLetterAsync(id);
        Assert.Equal(L.Approved, (await scene.LetterAsync(id)).Status);
        await scene.ReleaseAsync(id);
        Assert.Equal((S.LoiReleased, 0), (await scene.PipelineAsync(id), await ReservedAsync(scene)));
        await scene.AnswerAsync(id, L.Accepted);
        Assert.Equal((S.LoiAccepted, 1), (await scene.PipelineAsync(id), await ReservedAsync(scene)));
        Assert.Contains((await scene.DocumentsAsync(id)).Documents, d => d.AskedAt == "PreJoining");

        await scene.ReleasedAsync(id, Offer);
        Assert.Equal(S.OfferReleased, await scene.PipelineAsync(id));
        await scene.AnswerAsync(id, L.Accepted, Offer);
        Assert.Equal((S.JoiningPending, 1), (await scene.PipelineAsync(id), await ReservedAsync(scene))); // Reserved once, not twice.

        var counts = await scene.AsAsync<RecruitmentDashboardService, RecruitmentCounts>(scene.Ats.Recruiter, s => s.CountsAsync());
        Assert.Equal((1, 0), (counts.ExpectedJoiners, counts.OffersInProgress));
        Assert.Contains((await scene.Ats.DetailAsync(id)).Timeline, e => e.Title == "Offer letter accepted by the candidate");
    }

    [Fact]
    public async Task Nothing_goes_out_without_every_approval()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var form = new LetterForm { ApplicationId = id, LetterType = Loi, ValidUntil = OfferScene.Today.AddDays(7), TemplateId = 1 };
        Task Prepare() => scene.AsAsync<OfferService>(scene.Hr, s => s.PrepareAsync(form, null));

        Assert.Contains("salary is not approved", (await Assert.ThrowsAsync<BusinessRuleException>(Prepare)).Message);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SendHireAsync(id));
        await scene.ApproveSalaryAsync(id);
        Assert.Contains("approved by management", (await Assert.ThrowsAsync<BusinessRuleException>(Prepare)).Message);
        await scene.SendHireAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(Prepare);
        await scene.DecideHireAsync(id);

        form.LetterType = Offer;
        Assert.Contains("accepted the LOI", (await Assert.ThrowsAsync<BusinessRuleException>(Prepare)).Message);
        await scene.PrepareAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ReleaseAsync(id)); // A draft.
        await scene.SubmitLetterAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ReleaseAsync(id)); // Nobody has authorized it yet.
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AnswerAsync(id, L.Accepted));
        await scene.DecideLetterAsync(id, ApprovalDecision.SendBack, "Wrong title");
        Assert.Equal(L.Draft, (await scene.LetterAsync(id)).Status);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ReleaseAsync(id));
    }

    [Fact]
    public async Task An_increase_needs_approval_again_and_a_reduction_does_not()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        Assert.False(await scene.ProposeAsync(id, 950_000));
        var page = await scene.SalaryPageAsync(id);
        Assert.Equal((2, P.Approved, false), (page.Approved!.RevisionNo, page.LiveHiring!.Status, page.Approved.NeededApproval));

        Assert.True(await scene.ProposeAsync(id, 950_000, 20_000)); // Only the buyout rises.
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.PrepareAsync(id));
        await scene.DecideSalaryAsync(scene.HrHead, id);
        await scene.DecideSalaryAsync(scene.Management, id);
        page = await scene.SalaryPageAsync(id);
        Assert.Equal((3, P.Superseded), (page.Approved!.RevisionNo, page.Hirings[0].Status)); // Management decides about the hire again.
        Assert.Equal(1, page.Proposals.Count(p => p.Status == P.Approved));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.PrepareAsync(id));
    }

    [Fact]
    public async Task A_rejected_or_returned_salary_keeps_the_one_approved_before()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.ProposeAsync(id, 1_100_000);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.DecideSalaryAsync(scene.HrHead, id, ApprovalDecision.Reject));
        await scene.DecideSalaryAsync(scene.HrHead, id, ApprovalDecision.Reject, "Above the band");
        var page = await scene.SalaryPageAsync(id);
        Assert.Equal((P.Rejected, 1_000_000m, P.Approved), (page.Proposals[0].Status, page.Approved!.ProposedCtc, page.LiveHiring!.Status));
        await scene.PrepareAsync(id);
        Assert.Equal(1_000_000, (await scene.LetterAsync(id)).Current.ProposedCtc);
        Assert.Equal(1, await scene.Ats.Hiring.NotificationsAsync(scene.Hr, "Salary rejected"));
    }

    [Fact]
    public async Task A_breakdown_must_add_up_and_nobody_overwrites_a_newer_proposal()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var form = await scene.SalaryFormAsync(id);
        form.Lines[0].Amount += 1;
        Assert.Contains("adds up to", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SubmitSalaryAsync(form))).Message);
        form = await scene.SalaryFormAsync(id);
        form.Lines.Add(new SalaryLineForm { Code = "SECRET", Amount = 5 });
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SubmitSalaryAsync(form));

        var (one, two) = (await scene.SalaryFormAsync(id), await scene.SalaryFormAsync(id, 1_200_000));
        var results = await Task.WhenAll(Try(() => scene.SubmitSalaryAsync(one)), Try(() => scene.SubmitSalaryAsync(two)));
        Assert.Single(results, r => r);
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM salary_proposal WHERE application_id = @id", new { id }));
        await Assert.ThrowsAnyAsync<Exception>(() => app.ExecuteAsync("UPDATE salary_proposal SET proposed_ctc = 5 WHERE application_id = @id", new { id })); // Terms are final in the database too.
    }

    private static async Task<bool> Try(Func<Task> action)
    {
        try { await action(); return true; }
        catch (Exception ex) when (ex is BusinessRuleException or StaleRecordException) { return false; }
    }

    [Fact]
    public async Task Negotiation_leads_to_a_new_version_that_needs_authorization()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.ReleasedAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ProposeAsync(id, 1_100_000)); // The candidate holds a letter with the old salary.
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AnswerAsync(id, L.Negotiation, note: null));
        await scene.AnswerAsync(id, L.Negotiation);
        Assert.Single((await scene.SalaryPageAsync(id)).Negotiations);

        await scene.ApproveSalaryAsync(id, 1_100_000);
        await scene.SendHireAsync(id);
        await scene.DecideHireAsync(id);
        var first = await scene.LetterAsync(id);
        await scene.PrepareAsync(id, first.LetterId);
        var letter = await scene.LetterAsync(id);
        Assert.Equal((2, L.Draft, 1_100_000m, 2), (letter.VersionNo, letter.Status, letter.Current.ProposedCtc, letter.Versions.Count));
        Assert.Equal((1_000_000m, L.Negotiation), (letter.Versions[1].ProposedCtc, letter.Versions[1].Response));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ReleaseAsync(id));
        Assert.Equal(first.LetterNo, letter.LetterNo);
    }

    [Fact]
    public async Task A_letter_with_an_outdated_salary_is_not_released()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.PrepareAsync(id);
        await scene.ProposeAsync(id, 900_000); // Allowed while the letter is a draft.
        Assert.Contains("new version", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.SubmitLetterAsync(id))).Message);
    }

    [Fact]
    public async Task The_pdf_states_the_approved_terms()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.PrepareAsync(id);
        var letter = await scene.LetterAsync(id);
        var bytes = await scene.AsAsync<OfferService, byte[]>(scene.Hr, async s =>
        {
            await using var content = (await s.OpenAsync(id, letter.Current.FileId)).Content;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy);
            return copy.ToArray();
        });
        using var pdf = PdfDocument.Open(bytes);
        var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        Assert.Contains((await scene.Ats.DetailAsync(id)).Scope.FullName, text);
        Assert.Contains("10,00,000", text);
        Assert.Contains(letter.LetterNo, text);
        Assert.DoesNotContain("{{", text);

        var form = await scene.LetterFormAsync(id, letter.LetterId);
        form.Source = "Uploaded";
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AsAsync<OfferService>(scene.Hr, s => s.PrepareAsync(form, AtsScene.Docx("My letter", "letter.docx"))));
        await scene.AsAsync<OfferService>(scene.Hr, s => s.PrepareAsync(form, AtsScene.Pdf("My letter", "letter.pdf")));
        Assert.Equal("Uploaded", (await scene.LetterAsync(id)).Current.Source);
    }

    [Fact]
    public async Task Two_candidates_cannot_take_the_last_vacancy()
    {
        var scene = await OfferScene.CreateAsync(app, vacancies: 2);
        var (one, two) = (await scene.ApprovedAsync(), await scene.ApprovedAsync());
        await scene.ReleasedAsync(one);
        await scene.ReleasedAsync(two);
        await app.ExecuteAsync("UPDATE vacancy SET status = 'Closed' WHERE vacancy_id = (SELECT min(v.vacancy_id) FROM vacancy v JOIN job j USING (requisition_id) WHERE j.job_id = @JobId)", new { scene.Ats.JobId });
        var results = await Task.WhenAll(Try(() => scene.AnswerAsync(one, L.Accepted)), Try(() => scene.AnswerAsync(two, L.Accepted)));
        Assert.Single(results, r => r);
        Assert.Equal(1, await ReservedAsync(scene));
    }

    [Fact]
    public async Task Declining_or_withdrawing_frees_the_vacancy()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.ReleasedAsync(id);
        await scene.AnswerAsync(id, L.Accepted);
        await scene.PrepareAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.WithdrawAsync(id)); // The offer letter first.
        await scene.SubmitLetterAsync(id, Offer);
        await scene.DecideLetterAsync(id);
        await scene.ReleaseAsync(id, Offer);
        await scene.AnswerAsync(id, L.Declined, Offer);
        Assert.Equal((0, S.Selected), (await ReservedAsync(scene), await scene.Ats.StatusAsync(id)));
    }

    [Fact]
    public async Task A_letter_without_an_answer_expires_once()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.ReleasedAsync(id);
        await app.ExecuteAsync("UPDATE offer_letter_version SET valid_until = @Day WHERE application_id = @id", new { id, Day = OfferScene.Today.AddDays(-1) });
        async Task<int> RunAsync()
        {
            await using var services = app.Services.CreateAsyncScope();
            return (await services.ServiceProvider.GetRequiredService<ReminderService>().RunAsync()).ExpiredLetters;
        }
        Assert.Equal((1, 0), (await RunAsync(), await RunAsync()));
        Assert.Equal(L.Expired, (await scene.LetterAsync(id)).Status);
        Assert.Equal(1, await scene.Ats.Hiring.NotificationsAsync(scene.Hr, "LOI expired"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.AnswerAsync(id, L.Accepted)); // Too late: it needs a new version.
        await scene.PrepareAsync(id, (await scene.LetterAsync(id)).LetterId);
        Assert.Equal((L.Draft, 2), ((await scene.LetterAsync(id)).Status, (await scene.LetterAsync(id)).VersionNo));
    }

    [Fact]
    public async Task Rejecting_the_candidate_ends_everything_and_reopening_starts_clean()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync();
        await scene.ReleasedAsync(id);
        await scene.AnswerAsync(id, L.Accepted);
        await scene.LinkAsync(id);
        await scene.PrepareAsync(id);
        await scene.SubmitLetterAsync(id, Offer);
        await scene.Ats.ActAsync(id, A.Withdraw, scene.Hr, "Joined elsewhere", "PAY");

        Assert.Equal(S.Withdrawn, await scene.Ats.StatusAsync(id));
        Assert.All((await scene.OffersAsync(id)).Letters, l => Assert.Equal(L.Withdrawn, l.Status));
        var page = await scene.SalaryPageAsync(id);
        Assert.Equal((P.Cancelled, P.Cancelled), (page.Proposals[0].Status, page.Hirings[0].Status));
        Assert.Equal(0, await ReservedAsync(scene));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM upload_link WHERE application_id = @id AND revoked_on IS NULL", new { id }));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM approval_task t JOIN approval_request r USING (request_id) WHERE t.status = 'Pending' AND r.document_type = 'Letter' AND r.document_id IN (SELECT letter_id FROM offer_letter WHERE application_id = @id)", new { id }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ProposeAsync(id));
        await scene.Ats.ActAsync(id, A.Reopen, scene.Hr, "They came back");
        Assert.True(await scene.ProposeAsync(id, 800_000)); // Lower than before, but nothing is approved any more.
    }

    // ---------------------------------------------------------------- access
    [Fact]
    public async Task Salaries_and_letters_stay_with_the_people_who_need_them()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.ApprovedAsync(1_234_567);
        await scene.PrepareAsync(id);
        var file = (await scene.LetterAsync(id)).Current.FileId;
        string[] pages = [$"/Compensation/Details/{id}", $"/Offers/Details/{id}", $"/Offers/Details/{id}?handler=File&fileId={file}", $"/Compensation/Details/{id}?handler=Resume"];

        var outsider = await app.CreateUserAsync("HR_HEAD", "RAL");
        foreach (var user in new[] { scene.Ats.Recruiter, scene.Ats.Hiring.Requester.User, outsider, await app.CreateUserAsync("INTERVIEWER", "RTL"), await app.CreateUserAsync("BGV_EXECUTIVE", "RTL") })
        {
            var client = await app.SignInAsync(user);
            foreach (var url in pages) Assert.Equal((url, HttpStatusCode.NotFound), (url, await client.StatusAsync(url)));
        }
        foreach (var user in new[] { scene.Ats.Recruiter, scene.Ats.Hiring.Requester.User })
        {
            var html = await (await app.SignInAsync(user)).TextAsync($"/Applications/Details/{id}");
            Assert.Contains("After selection", html);
            Assert.DoesNotContain("12,34,567", html);
        }
        Assert.Contains("12,34,567", await (await app.SignInAsync(scene.Management)).TextAsync(pages[0]));
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.AsAsync<SalaryService>(scene.Management, s => s.CancelAsync(id))); // May look, not change.
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(outsider, "RAL", s => s.GetRequiredService<OfferService>().WithdrawAsync(new LetterActionForm { ApplicationId = id, LetterId = 1, Reason = "x" })));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE changes::text LIKE '%1234567%' OR changes::text LIKE '%12,34,567%'"));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM candidate_event WHERE concat(title, detail) LIKE '%12,34,567%'"));
    }

    [Fact]
    public async Task An_approver_without_a_salary_permission_opens_only_what_they_decide()
    {
        var scene = await OfferScene.CreateAsync(app, vacancies: 2);
        var id = await scene.SelectedAsync();
        await scene.ProposeAsync(id);
        // The rule may name any role, here one without any compensation permission.
        var approver = await app.CreateUserAsync("DOC_VERIFIER", "RTL");
        await app.ExecuteAsync("UPDATE approval_task SET approver_role_id = (SELECT role_id FROM role_master WHERE role_code = 'DOC_VERIFIER') WHERE status = 'Pending' AND request_id = (SELECT max(request_id) FROM approval_request WHERE document_type = 'Salary proposal')");
        var client = await app.SignInAsync(approver);
        Assert.Contains("Your decision on this salary", await client.TextAsync($"/Compensation/Details/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Compensation"));
        var other = await scene.SelectedAsync();
        Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync($"/Compensation/Details/{other}"));
    }

    [Fact]
    public async Task The_salary_form_calculates_and_submits_in_the_browser()
    {
        var scene = await OfferScene.CreateAsync(app);
        var id = await scene.SelectedAsync();
        var client = await app.SignInAsync(scene.Hr);
        var url = $"/Compensation/Edit/{id}";
        var html = await (await RmsApp.PostAsync(client, url, url + "?handler=Calculate", ("Form.BasedOnRevision", 0), ("Form.ProposedCtc", 1_000_000))).Content.ReadAsStringAsync();
        Assert.Contains("value=\"500000\"", html);
        Assert.Contains($"formaction=\"{url}\"", html); // The address still says Calculate; submitting must not calculate again.
        Assert.DoesNotContain("input-validation-error", html); // Calculate does not ask for the rest yet.
        var fields = System.Text.RegularExpressions.Regex.Matches(html, "name=\"(Form\\.Lines\\[\\d+\\]\\.(?:Code|Amount))\" value=\"([^\"]*)\"|name=\"(Form\\.Lines[^\"]+Amount)\" value=\"([^\"]*)\"")
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value, (object?)(m.Groups[1].Success ? m.Groups[2].Value : m.Groups[4].Value))).ToList();
        fields.AddRange([("Form.BasedOnRevision", 0), ("Form.ProposedCtc", 1_000_000), ("Form.JoiningDate", OfferScene.Today.AddDays(30).ToString("yyyy-MM-dd")), ("Form.Justification", "Fair")]);
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.PostAsync(client, url, url, [.. fields])).StatusCode);
        Assert.Contains("The salary is waiting for approval", await client.TextAsync($"/Compensation/Details/{id}"));
    }

    [Fact]
    public async Task Templates_of_every_company_change_only_with_group_access()
    {
        var hr = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        var shared = await app.ScalarAsync<int>("SELECT min(template_id) FROM letter_template WHERE company_id IS NULL");
        Task<T> As<T>(TestUser user, string company, Func<LetterTemplateService, Task<T>> f) => app.AsAsync(user, company, s => f(s.GetRequiredService<LetterTemplateService>()));
        var form = await As(hr, "RTL", s => s.GetAsync(shared));
        form.TemplateName = "Changed";
        await Assert.ThrowsAsync<ForbiddenException>(() => As(hr, "RTL", s => s.SaveAsync(form)));
        (form.TemplateId, form.TemplateName) = (0, "RTL letter");
        var own = await As(hr, "RTL", s => s.SaveAsync(form));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await As(hr, "RTL", s => s.SampleAsync(own)))[..4]);
        var other = await app.CreateUserAsync("COMPANY_ADMIN", "RAL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => As(other, "RAL", s => s.GetAsync(own)));
        form.Body += " {{Salry}}";
        Assert.Equal("Body", (await Assert.ThrowsAsync<BusinessRuleException>(() => As(hr, "RTL", s => s.SaveAsync(form)))).Field);
    }
}

/// <summary>Changes the salary approval rules, so it has its own database.</summary>
public sealed class SalaryMatrixTests(RmsApp app) : IClassFixture<RmsApp>
{
    [Fact]
    public async Task Who_approves_a_salary_follows_company_grade_and_ctc()
    {
        Task<int> RoleAsync(string code) => app.ScalarAsync<int>("SELECT role_id FROM role_master WHERE role_code = @code", new { code });
        var grade = await app.ScalarAsync<int>("INSERT INTO grade_master (grade_code, grade_name) VALUES ('X9', 'Senior X') RETURNING grade_id");
        var admin = await app.CreateUserAsync("SUPER_ADMIN", null);
        await app.AsAsync(admin, "RTL", async s =>
        {
            var workflows = s.GetRequiredService<WorkflowService>();
            var form = await workflows.GetFormAsync("Salary");
            form.ChangeNote = "Management decides on high salaries of one company and on one grade";
            form.Steps =
            [
                new() { StepNo = 1, StepName = "HR Head", ApproverType = ApproverTypes.Role, ApproverRoleId = await RoleAsync("HR_HEAD") },
                new() { StepNo = 2, StepName = "High salary", ApproverType = ApproverTypes.Role, ApproverRoleId = await RoleAsync("MANAGEMENT"), MatchAll = true,
                        Conditions = [new() { FactCode = "company", Operator = "=", ComparedValue = "RTL" }, new() { FactCode = "ctc", Operator = ">", ComparedValue = "1200000" }] },
                new() { StepNo = 3, StepName = "Senior grade", ApproverType = ApproverTypes.Role, ApproverRoleId = await RoleAsync("MANAGEMENT"),
                        Conditions = [new() { FactCode = "grade", Operator = "=", ComparedValue = "X9 (Senior X)" }] } // As the list on the page offers it.
            ];
            await workflows.PublishAsync("Salary", form);
        });

        async Task<string> StepsAsync(OfferScene scene, int id, decimal ctc)
        {
            await scene.ProposeAsync(id, ctc);
            var steps = await app.ScalarAsync<string>("SELECT string_agg(step_name, ', ' ORDER BY step_no) FROM approval_task WHERE request_id = (SELECT max(request_id) FROM approval_request WHERE document_type = 'Salary proposal')");
            await scene.AsAsync<SalaryService>(scene.Hr, s => s.CancelAsync(id));
            return steps;
        }

        var rtl = await OfferScene.CreateAsync(app);
        var one = await rtl.SelectedAsync();
        Assert.Equal("HR Head", await StepsAsync(rtl, one, 1_200_000));
        Assert.Equal("HR Head, High salary", await StepsAsync(rtl, one, 1_200_001));
        await app.ExecuteAsync("UPDATE requisition SET grade_id = @grade WHERE requisition_id = (SELECT requisition_id FROM job WHERE job_id = @JobId)", new { grade, rtl.Ats.JobId });
        Assert.Equal("HR Head, Senior grade", await StepsAsync(rtl, one, 1_000_000));

        var ral = await OfferScene.CreateAsync(app, "RAL");
        Assert.Equal("HR Head", await StepsAsync(ral, await ral.SelectedAsync(), 5_000_000));
    }
}