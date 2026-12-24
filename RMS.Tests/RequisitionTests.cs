using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Approvals;
using RMS.Libraries.Files;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;

namespace RMS.Tests;

public sealed class RequisitionTests(RmsApp app) : IClassFixture<RmsApp>
{
    // ---------------------------------------------------------------- raising
    [Fact]
    public async Task A_draft_may_be_incomplete_but_submission_lists_every_gap()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = new RequisitionForm { DepartmentId = s.DepartmentId, DesignationId = await app.DesignationIdAsync() };
        var id = await s.SaveAsync(s.Requester.User, form, submit: false);
        var draft = await s.DetailAsync(s.Requester.User, id);
        Assert.Null(draft.RequisitionNo);
        Assert.Equal(8, draft.Missing.Count);

        form = await app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id));
        var error = await Assert.ThrowsAsync<IncompleteException>(() => s.SubmitAsync(form));
        Assert.Equal(8, error.Missing.Count);
        Assert.Equal("Draft", await s.StatusAsync(id));
    }

    [Fact]
    public async Task Numbers_are_unique_and_without_gaps_when_many_submit_at_once()
    {
        var s = await HiringScene.CreateAsync(app, "RDSL");
        var forms = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => s.FormAsync()));
        // One of them fails after taking a number; the number is given to the next one.
        forms[3].LocationId = 999_999;
        await Task.WhenAll(forms.Select(async f => { try { await s.SubmitAsync(f); } catch (BusinessRuleException) { } }));
        var numbers = await app.ScalarAsync<string[]>("SELECT array_agg(requisition_no::text ORDER BY requisition_no) FROM requisition WHERE company_id = @Id", new { Id = await app.CompanyIdAsync("RDSL") });
        Assert.Equal(Enumerable.Range(1, 7).Select(n => $"RDSL-REQ-{HiringScene.Today.Year}-{n:0000}"), numbers);
    }

    [Fact]
    public async Task Hr_raises_for_a_manager_but_others_only_for_themselves()
    {
        var s = await HiringScene.CreateAsync(app);
        var d = await s.DetailAsync(await s.SaveAsync(s.Hr, await s.FormAsync()));
        Assert.Equal((s.Requester.EmployeeId, s.Hr.UserId), (d.RequesterEmployeeId, d.CreatedByUserId));
        Assert.Equal(1, await s.NotificationsAsync(s.Manager.User, "Approval needed")); // The requester's manager, not HR's.

        var form = await s.FormAsync();
        form.RequesterEmployeeId = s.Head.EmployeeId; // A tampered form.
        d = await s.DetailAsync(await s.SubmitAsync(form));
        Assert.Equal(s.Requester.EmployeeId, d.RequesterEmployeeId);

        var unlinked = await app.CreateUserAsync("HIRING_MANAGER", "RTL");
        await Assert.ThrowsAsync<BusinessRuleException>(async () => await s.SaveAsync(unlinked, await s.FormAsync()));
        await Assert.ThrowsAsync<ForbiddenException>(async () => await s.SaveAsync(await app.CreateUserAsync("RECRUITER", "RTL"), await s.FormAsync()));
    }

    [Fact]
    public async Task One_leaver_is_replaced_once()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.ReplacementAsync(3);
        form.Vacancies = 9;
        var id = await s.SubmitAsync(form);
        Assert.Equal(1, (await s.DetailAsync(id)).Vacancies);
        var again = await s.FormAsync();
        (again.HiringType, again.ReplacedEmployeeId, again.LastWorkingDate) = ("Replacement", form.ReplacedEmployeeId, form.LastWorkingDate);
        Assert.Contains("already replaces", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SubmitAsync(again))).Message);
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.Reject, "Wrong role");
        await s.SubmitAsync(again);
    }

    [Fact]
    public async Task Links_and_departments_outside_the_users_reach_are_refused()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.FormAsync();
        form.DepartmentId = await app.DepartmentIdAsync("RAL", "IT");
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.SubmitAsync(form));

        var limited = await app.CreateUserAsync("HIRING_MANAGER", "RTL", "HR");
        await app.ExecuteAsync("UPDATE user_master SET employee_id = @Id WHERE user_id = @UserId", new { Id = await app.CreateEmployeeAsync("RTL", "HR"), limited.UserId });
        var error = await Assert.ThrowsAsync<BusinessRuleException>(async () => await s.SaveAsync(limited, await s.FormAsync(), submit: false));
        Assert.Equal("DepartmentId", error.Field);
    }

    [Fact]
    public async Task An_old_copy_of_a_draft_is_not_saved()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SaveAsync(s.Requester.User, await s.FormAsync(), submit: false);
        Task<RequisitionForm> Open() => app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id));
        var (first, second) = (await Open(), await Open());
        await s.SaveAsync(s.Requester.User, first, submit: false);
        await Assert.ThrowsAsync<StaleRecordException>(() => s.SaveAsync(s.Requester.User, second));
    }

    // ---------------------------------------------------------------- who sees what
    [Fact]
    public async Task Requisitions_stay_within_the_company_and_drafts_with_their_owners()
    {
        var s = await HiringScene.CreateAsync(app);
        var draft = await s.SaveAsync(s.Requester.User, await s.FormAsync(), submit: false);
        var sent = await s.SubmitAsync();
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.DetailAsync(s.Management, draft));
        Assert.Equal("Pending", (await s.DetailAsync(s.Management, sent)).Status);

        var stranger = await app.SignInAsAsync("HR_HEAD", "RAL");
        foreach (var url in new[] { $"/Requisitions/Details/{sent}", $"/Requisitions/Details/{draft}", $"/Requisitions/Edit/{draft}", $"/Requisitions/Details/{sent}?handler=File", $"/Requisitions/Details/{sent}?handler=AmendForm", $"/Jobs/Edit?requisitionId={sent}" })
            Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync(url));
        var number = await app.ScalarAsync<string>("SELECT requisition_no FROM requisition WHERE requisition_id = @sent", new { sent });
        Assert.DoesNotContain($"/Requisitions/Details/{sent}\"", await stranger.TextAsync("/Requisitions?Search=" + number));
        Assert.DoesNotContain($"/Requisitions/Details/{sent}\"", await stranger.TextAsync("/Search?q=" + number));
        var post = await RmsApp.PostAsync(stranger, "/", $"/Requisitions/Details/{sent}?handler=Cancel", ("Form.Reason", "x"));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        // A colleague of the same rank is not involved either.
        await Assert.ThrowsAsync<RecordNotFoundException>(async () => await s.DetailAsync((await s.PersonAsync("HIRING_MANAGER")).User, sent));
        Assert.Contains(number, await (await app.SignInAsync(s.Hr)).TextAsync("/Requisitions?Search=" + number));
    }

    [Fact]
    public async Task The_budget_is_hidden_without_permission()
    {
        var role = RmsApp.Unique("WATCHER");
        await app.ExecuteAsync("INSERT INTO role_master (role_code, role_name) VALUES (@role, @role); INSERT INTO role_permission SELECT role_id, p FROM role_master, unnest(ARRAY['requisitions.view', 'audit.view', 'requisitions.manage']) p WHERE role_code = @role", new { role });
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync(await s.FormAsync(2, 1_234_567));
        var user = await app.CreateUserAsync(role, "RTL");
        Assert.Null((await s.DetailAsync(user, id)).BudgetCtc);
        var watcher = await app.SignInAsync(user);
        foreach (var url in new[] { $"/Requisitions/Details/{id}", "/Administration/Audit?PageSize=100", "/Requisitions" })
        {
            var html = await watcher.TextAsync(url);
            Assert.DoesNotContain("12,34,567", html);
            Assert.DoesNotContain("1234567", html);
        }
        Assert.Equal(HttpStatusCode.Forbidden, await watcher.StatusAsync("/Requisitions/Budget"));
        // The edit form would show it as well.
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.SendBack, "Why?");
        Assert.False((await s.DetailAsync(user, id)).CanEdit);
        Assert.Equal(HttpStatusCode.NotFound, await watcher.StatusAsync($"/Requisitions/Edit/{id}"));
        Assert.Contains("12,34,567", WebUtility.HtmlDecode(await (await app.SignInAsync(s.Manager.User)).TextAsync($"/Requisitions/Details/{id}")));
    }

    // ---------------------------------------------------------------- vacancies
    private static (int, int, int, int) Tuple(VacancyCounts c) => (c.Open, c.Reserved, c.Filled, c.Closed);

    private Task<T> VacancyAsync<T>(HiringScene s, Func<VacancyService, NpgsqlTransaction, Task<T>> action) => app.AsAsync(s.Hr, s.Company, x =>
        x.GetRequiredService<DapperRepository>().InTransactionAsync(tx => action(x.GetRequiredService<VacancyService>(), tx)));

    [Fact]
    public async Task Vacancies_close_partly_fully_and_reopen()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(3);
        Assert.Equal((3, 0, 0, 0), Tuple((await s.DetailAsync(id)).Counts));
        await s.CloseAsync(id, 1);
        Assert.Equal("PartlyClosed", await s.StatusAsync(id));
        Assert.Contains("Only 2", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.CloseAsync(id, 3))).Message);
        await s.CloseAsync(id, 2);
        Assert.Equal("Closed", await s.StatusAsync(id));
        await s.ReopenAsync(id, 2);
        var d = await s.DetailAsync(id);
        Assert.Equal(("PartlyClosed", (2, 0, 0, 1)), (d.Status, Tuple(d.Counts)));
        await s.ReopenAsync(id, 1);
        Assert.Equal("Approved", await s.StatusAsync(id));
        await Assert.ThrowsAsync<ForbiddenException>(() => app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().CloseAsync(new VacancyChangeForm { RequisitionId = id, Vacancies = 1, Reason = "x" })));
    }

    [Fact]
    public async Task Nobody_is_hired_beyond_the_approved_vacancies()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(2);
        var taken = (await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            try { return await VacancyAsync(s, (v, tx) => v.ReserveAsync(tx, id)); }
            catch (BusinessRuleException) { return 0; }
        }))).Where(v => v != 0).ToList();
        Assert.Equal(2, taken.Distinct().Count());
        Assert.Equal(2, taken.Count);

        // One joins, one withdraws. The open position can be closed; the filled one cannot be lost.
        await VacancyAsync(s, async (v, tx) => { await v.FillAsync(tx, taken[0]); return 0; });
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.CloseAsync(id, 1)); // Reserved is not open.
        await VacancyAsync(s, async (v, tx) => { await v.ReleaseAsync(tx, taken[1]); return 0; });
        Assert.Equal((1, 0, 1, 0), Tuple((await s.DetailAsync(id)).Counts));
        await Assert.ThrowsAsync<BusinessRuleException>(() => VacancyAsync(s, async (v, tx) => { await v.ReleaseAsync(tx, taken[0]); return 0; }));
        await s.CloseAsync(id, 1);
        Assert.Equal("Closed", await s.StatusAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => VacancyAsync(s, (v, tx) => v.ReserveAsync(tx, id)));
    }

    [Fact]
    public async Task Two_offers_accepted_together_cannot_take_the_same_vacancy()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(1);
        Task<int> second = null!;
        await VacancyAsync(s, async (v, tx) =>
        {
            await v.ReserveAsync(tx, id);
            second = VacancyAsync(s, (other, tx2) => other.ReserveAsync(tx2, id));
            await Task.WhenAny(second, Task.Delay(1500)); // Long enough to sign in and reach the lock.
            Assert.False(second.IsCompleted);
            return 0;
        });
        Assert.Contains("already taken", (await Assert.ThrowsAsync<BusinessRuleException>(() => second)).Message);
        Assert.Equal(1, (await s.DetailAsync(id)).Counts.Reserved);
    }

    [Fact]
    public async Task Cancelling_ends_the_approval_the_vacancies_and_the_job()
    {
        var s = await HiringScene.CreateAsync(app);
        Task Cancel(TestUser user, int id) => app.AsAsync(user, "RTL", x => x.GetRequiredService<RequisitionService>().CancelAsync(new ReasonForm { Id = id, Reason = "Plans changed" }));
        var pending = await s.SubmitAsync();
        await Cancel(s.Requester.User, pending);
        Assert.Equal("Cancelled", await s.StatusAsync(pending));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.DetailAsync(s.Manager.User, pending));

        var approved = await s.ApprovedAsync(2);
        var job = await s.JobAsync(approved);
        await Assert.ThrowsAsync<ForbiddenException>(() => Cancel(s.Requester.User, approved)); // After approval only HR may.
        await Cancel(s.Hr, approved);
        Assert.Equal(("Cancelled", "Cancelled"), (await s.StatusAsync(approved), await s.JobStatusAsync(job)));
        Assert.Equal((0, 0, 0, 2), Tuple((await s.DetailAsync(approved)).Counts));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Cancel(s.Hr, approved));
    }

    // ---------------------------------------------------------------- amendments
    [Fact]
    public async Task An_amendment_applies_only_when_approved()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(2);
        var form = await s.AmendmentAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.AmendAsync(form)); // Nothing changed.
        form.Vacancies = 1;
        Assert.Equal("Vacancies", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.AmendAsync(form))).Field);
        (form.Vacancies, form.BudgetCtc, form.LocationId) = (4, 1_500_000, await s.LocationAsync("PUN"));
        await s.AmendAsync(form);

        var d = await s.DetailAsync(id);
        Assert.Equal(("Approved", 2, 2, 1_200_000m), (d.Status, d.Vacancies, d.Counts.Open, d.BudgetCtc));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.CloseAsync(id, 1));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.AmendmentAsync(id)); // One at a time.
        await s.ApproveAllAsync(id);
        d = await s.DetailAsync(id);
        Assert.Equal((4, 4, 1_500_000m, "Pune"), (d.Vacancies, d.Counts.Open, d.BudgetCtc, d.LocationName));
        Assert.Equal(1, await s.NotificationsAsync(s.Requester.User, "Amendment approved"));
    }

    [Fact]
    public async Task A_rejected_or_withdrawn_amendment_changes_nothing()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync();
        var form = await s.AmendmentAsync(id);
        form.Vacancies = 5;
        await s.AmendAsync(form);
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.Reject, "One is enough");
        Assert.Equal(1, (await s.DetailAsync(id)).Counts.Open);

        form = await s.AmendmentAsync(id);
        form.Vacancies = 2;
        await s.AmendAsync(form);
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.SendBack, "Why two?");
        form = await s.AmendmentAsync(id);
        Assert.Equal(2, form.Vacancies);
        form.Reason = "Two shifts";
        await s.AmendAsync(form);
        await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<RequisitionAmendmentService>().WithdrawAsync(id));
        var d = await s.DetailAsync(id);
        Assert.Equal((1, "Cancelled", 2), (d.Counts.Open, d.Amendments[0].Status, d.Amendments[0].Rounds.Count));
        Assert.Null((await s.DetailAsync(s.Manager.User, id)).MyTaskId);
    }

    // ---------------------------------------------------------------- budget
    [Fact]
    public async Task Budget_parts_add_up_to_the_approved_total()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(4, 1_000_000);
        await s.CloseAsync(id, 1);
        var vacancy = await VacancyAsync(s, (v, tx) => v.ReserveAsync(tx, id));
        await VacancyAsync(s, async (v, tx) => { await v.FillAsync(tx, vacancy); return 0; });
        await s.SubmitAsync(await s.FormAsync(2, 500_000));
        var row = (await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<RequisitionService>().BudgetAsync(HiringScene.Today, HiringScene.Today))).Single(r => r.DepartmentName.EndsWith(s.DepartmentCode));
        Assert.Equal((4_000_000m, 1_000_000m, 0m, 2_000_000m, 1_000_000m, 1_000_000m), (row.Approved, row.Filled, row.Reserved, row.OpenAmount, row.Closed, row.Awaiting));
    }

    // ---------------------------------------------------------------- the pages themselves
    [Fact]
    public async Task The_whole_path_works_through_the_pages()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.FormAsync(2);
        var client = await app.SignInAsync(s.Requester.User);

        var html = await client.TextAsync("/Requisitions/Edit");
        async Task<HttpResponseMessage> Send(string handler, string? justification, string fileName, byte[] file)
        {
            var body = new MultipartFormDataContent();
            void Add(string name, object? value) => body.Add(new StringContent(value?.ToString() ?? ""), name);
            foreach (Match m in Regex.Matches(html, "name=\"(__[^\"]+)\"[^>]*value=\"([^\"]*)\"").DistinctBy(m => m.Groups[1].Value)) Add(m.Groups[1].Value, m.Groups[2].Value);
            foreach (var (name, value) in new (string, object?)[]
            {
                ("HiringType", "New"), ("DepartmentId", form.DepartmentId), ("DesignationId", form.DesignationId), ("LocationId", form.LocationId), ("EmploymentTypeId", form.EmploymentTypeId), ("Vacancies", 2),
                ("BudgetCtc", 900000), ("MinExperience", 0), ("Qualification", "Any graduate"), ("Skills", "Excel"), ("Justification", justification)
            }) Add("Form." + name, value);
            var content = new ByteArrayContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            body.Add(content, "File", fileName);
            return await client.PostAsync("/Requisitions/Edit?handler=" + handler, body);
        }

        var pdf = "%PDF-1.7 job description"u8.ToArray();
        var refused = await (await Send("Submit", "", "jd.pdf", pdf)).Content.ReadAsStringAsync();
        Assert.Contains("Explain why this hire is needed", refused);
        Assert.DoesNotContain("not linked to an employee", refused); // The requester is still shown.
        Assert.Contains("not really a PDF", await (await Send("Submit", "Growth", "jd.pdf", "MZ"u8.ToArray())).Content.ReadAsStringAsync());
        Assert.Contains("Upload a PDF or Word", await (await Send("Submit", "Growth", "jd.exe", pdf)).Content.ReadAsStringAsync());
        Assert.False(Directory.Exists(app.FilesPath) && Directory.EnumerateFiles(app.FilesPath).Any(f => new FileInfo(f).Length == 2));
        var sent = await Send("Submit", "Growth", "../../jd final.pdf", pdf);
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var url = sent.Headers.Location!.ToString();
        var id = int.Parse(url.Split('/')[^1]);

        var file = await client.GetAsync(url + "?handler=File");
        Assert.Equal(pdf, await file.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("jd final.pdf", file.Content.Headers.ContentDisposition.FileName!.Trim('"'));

        // The approver finds it in the inbox, opens it and decides.
        var manager = await app.SignInAsync(s.Manager.User);
        Assert.Contains(url, await manager.TextAsync("/Approvals"));
        var page = await manager.TextAsync(url);
        var task = Regex.Match(page, "name=\"Decision.TaskId\" value=\"(\\d+)\"").Groups[1].Value;
        Assert.DoesNotContain("Decision.TaskId", await client.TextAsync(url));
        var back = await RmsApp.PostAsync(manager, url, url + "?handler=Decide&decision=SendBack", ("Decision.TaskId", task), ("Decision.Comments", ""));
        Assert.Contains("Say what needs to be clarified", await back.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.PostAsync(manager, url, url + "?handler=Decide&decision=Approve", ("Decision.TaskId", task), ("Decision.Comments", "Fine <b>x</b>"))).StatusCode);
        Assert.Contains(url, await manager.TextAsync("/Approvals?Done=true"));
        await s.DecideAsync(s.Head.User, id);
        await s.DecideAsync(s.Management, id);

        // HR creates and opens the job, then closes one vacancy.
        var hr = await app.SignInAsync(s.Hr);
        var approved = await hr.TextAsync(url);
        Assert.Contains("Create job", approved);
        Assert.DoesNotContain("<b>x</b>", approved);
        var source = await app.ScalarAsync<int>("SELECT min(recruitment_source_id) FROM recruitment_source_master");
        var created = await RmsApp.PostAsync(hr, $"/Jobs/Edit?requisitionId={id}", "/Jobs/Edit", ("Form.RequisitionId", id), ("Form.JobTitle", "Analyst"), ("Form.MinExperience", 0), ("Form.Qualification", "Any graduate"),
            ("Form.Skills", "Excel"), ("Form.MaxSalary", 900000), ("Form.RecruiterIds", s.Hr.UserId), ("Form.SourceIds", source));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var job = created.Headers.Location!.ToString();
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.PostAsync(hr, job, job + "?handler=Status", ("Form.To", "Open"))).StatusCode);
        Assert.Contains("Put on hold", await hr.TextAsync(job));
        await RmsApp.PostAsync(hr, url, url + "?handler=Close", ("Form.Vacancies", 1), ("Form.Reason", "One is enough"));
        Assert.Equal("PartlyClosed", await s.StatusAsync(id));
        Assert.Contains("1 of 2 vacancies are open", await hr.TextAsync(url));
    }

    [Fact]
    public async Task A_replaced_or_failed_upload_leaves_no_file_behind()
    {
        var s = await HiringScene.CreateAsync(app);
        var before = Directory.Exists(app.FilesPath) ? Directory.GetFiles(app.FilesPath).Length : 0;
        UploadedFile File(string text) { var bytes = System.Text.Encoding.ASCII.GetBytes("%PDF-" + text); return new("jd.pdf", bytes.Length, () => new MemoryStream(bytes)); }
        Task<int> Save(RequisitionForm f, UploadedFile file, bool submit) => app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().SaveAsync(f, file, submit));
        var form = await s.FormAsync();
        var id = await Save(form, File("one"), false);
        form = await app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id));
        await Save(form, File("two"), false);
        Assert.Equal(before + 1, Directory.GetFiles(app.FilesPath).Length);

        form = await app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id));
        form.Justification = null;
        await Assert.ThrowsAsync<IncompleteException>(() => Save(form, File("three"), true)); // Fails after the file was written.
        Assert.Equal(before + 1, Directory.GetFiles(app.FilesPath).Length);
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM requisition JOIN stored_file ON file_id = jd_file_id WHERE requisition_id = @id", new { id }));
    }
}
