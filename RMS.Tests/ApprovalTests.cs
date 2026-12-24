using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Libraries.Approvals;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;

namespace RMS.Tests;

/// <summary>The confirmed approval policy, followed by real requisitions.</summary>
public sealed class ApprovalTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static string Path(RequisitionDetail d) => string.Join(" ", d.Rounds[0].Steps.Select(s => $"{s.StepName}:{s.Status}"));

    [Fact]
    public async Task A_new_position_needs_manager_head_and_management_in_that_order()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        Assert.Equal("Reporting manager:Pending Department head:Waiting Management:Waiting", Path(await s.DetailAsync(id)));
        Assert.Equal(1, await s.NotificationsAsync(s.Manager.User, "Approval needed"));
        Assert.Equal(0, await s.NotificationsAsync(s.Head.User, "Approval needed"));
        // Someone whose turn has not come cannot open it yet.
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.DetailAsync(s.Head.User, id));

        await s.DecideAsync(s.Manager.User, id, comments: "Needed");
        Assert.Equal(1, await s.NotificationsAsync(s.Head.User, "Approval needed"));
        await s.DecideAsync(s.Head.User, id);
        Assert.Equal("Pending", await s.StatusAsync(id));
        await s.DecideAsync(s.Management, id);

        var done = await s.DetailAsync(id);
        Assert.Equal("Approved", done.Status);
        Assert.Equal("Reporting manager:Approved Department head:Approved Management:Approved", Path(done));
        Assert.Equal("Needed", done.Rounds[0].Steps[0].Comments);
        Assert.NotNull(done.Rounds[0].Steps[0].DecidedOn);
        Assert.Equal(1, await s.NotificationsAsync(s.Requester.User, "Requisition approved"));
        Assert.Equal(1, await s.NotificationsAsync(s.Hr, "Requisition approved")); // Told to create the job.
    }

    [Theory]
    [InlineData(-15, 2)]
    [InlineData(30, 2)]
    [InlineData(31, 3)]
    public async Task A_replacement_needs_management_only_after_30_days(int daysAgo, int steps)
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync(await s.ReplacementAsync(daysAgo));
        Assert.Equal(steps, (await s.DetailAsync(id)).Rounds[0].Steps.Count);
    }

    [Fact]
    public async Task The_employee_record_decides_the_last_working_date()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.ReplacementAsync(5); // Typed: 5 days ago. Recorded: 60.
        await app.ExecuteAsync("UPDATE employee_master SET last_working_date = @Date, is_active = false WHERE employee_id = @Id", new { Date = HiringScene.Today.AddDays(-60), Id = form.ReplacedEmployeeId });
        var d = await s.DetailAsync(await s.SubmitAsync(form));
        Assert.Equal(HiringScene.Today.AddDays(-60), d.LastWorkingDate);
        Assert.Equal(3, d.Rounds[0].Steps.Count);
    }

    [Fact]
    public async Task One_person_in_two_steps_approves_once_and_it_is_recorded()
    {
        var s = await HiringScene.CreateAsync(app);
        await app.ExecuteAsync("UPDATE department_master SET head_employee_id = @Id WHERE department_id = @DepartmentId", new { Id = s.Manager.EmployeeId, s.DepartmentId });
        var id = await s.SubmitAsync(await s.ReplacementAsync(0));
        await s.DecideAsync(s.Manager.User, id);
        var d = await s.DetailAsync(id);
        Assert.Equal("Approved", d.Status);
        Assert.Equal("Reporting manager:Approved Department head:Covered", Path(d));
        Assert.Contains("Already approved as Reporting manager", d.Rounds[0].Steps[1].Comments);
        Assert.Equal(1, await s.NotificationsAsync(s.Manager.User, "Approval needed"));
    }

    [Fact]
    public async Task A_requester_who_is_the_department_head_approves_their_own_step()
    {
        var s = await HiringScene.CreateAsync(app);
        await app.ExecuteAsync("UPDATE department_master SET head_employee_id = @Id WHERE department_id = @DepartmentId", new { Id = s.Requester.EmployeeId, s.DepartmentId });
        var id = await s.SubmitAsync(await s.ReplacementAsync(0));
        await s.DecideAsync(s.Manager.User, id);
        Assert.Equal("Pending", await s.StatusAsync(id)); // Not skipped.
        await s.DecideAsync(s.Requester.User, id);
        var steps = (await s.DetailAsync(id)).Rounds[0].Steps;
        Assert.False(steps[0].IsRequester);
        Assert.True(steps[1].IsRequester);
        Assert.Equal("Approved", await s.StatusAsync(id));
    }

    [Fact]
    public async Task Any_one_management_holder_is_enough_and_the_others_have_nothing_left()
    {
        var s = await HiringScene.CreateAsync(app);
        var second = await app.CreateUserAsync("MANAGEMENT", "RTL");
        var elsewhere = await app.CreateUserAsync("MANAGEMENT", "RAL");
        var id = await s.SubmitAsync();
        await s.DecideAsync(s.Manager.User, id);
        await s.DecideAsync(s.Head.User, id);
        Assert.NotNull((await s.DetailAsync(s.Management, id)).MyTaskId);
        Assert.Equal(0, await s.NotificationsAsync(elsewhere, "Approval needed"));
        await s.DecideAsync(second, id);
        Assert.Equal("Approved", await s.StatusAsync(id));
        Assert.Null((await s.DetailAsync(s.Management, id)).MyTaskId);
    }

    [Fact]
    public async Task Rejection_ends_the_request_and_no_job_can_be_created()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        var missing = await Assert.ThrowsAsync<BusinessRuleException>(() => s.DecideAsync(s.Manager.User, id, ApprovalDecision.Reject));
        Assert.Equal("Comments", missing.Field);
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.Reject, "No budget");
        var d = await s.DetailAsync(id);
        Assert.Equal("Rejected", d.Status);
        Assert.Equal("Reporting manager:Rejected Department head:Cancelled Management:Cancelled", Path(d));
        Assert.Equal(1, await s.NotificationsAsync(s.Requester.User, "Requisition rejected"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.JobFormAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id)));
    }

    [Fact]
    public async Task Sent_back_can_be_corrected_and_starts_again_from_the_first_step()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        await s.DecideAsync(s.Manager.User, id);
        await s.DecideAsync(s.Head.User, id, ApprovalDecision.SendBack, "Which project?");
        Assert.Equal("Clarification", await s.StatusAsync(id));

        var form = await app.AsAsync(s.Requester.User, "RTL", x => x.GetRequiredService<RequisitionService>().GetFormAsync(id));
        form.Justification = "For the billing project.";
        await s.SubmitAsync(form);
        var d = await s.DetailAsync(id);
        Assert.Equal(2, d.Rounds.Count);
        Assert.Equal("Reporting manager:Pending Department head:Waiting Management:Waiting", Path(d));
        Assert.Equal("Which project?", d.Rounds[1].Steps[1].Comments);
        // It keeps its number.
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(DISTINCT document_title) FROM approval_request WHERE document_id = @id AND document_type = 'Requisition'", new { id }));
        await s.ApproveAllAsync(id);
        Assert.Equal("Approved", await s.StatusAsync(id));
    }

    [Fact]
    public async Task Only_the_approver_can_decide()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        var task = await app.ScalarAsync<int>("SELECT task_id FROM approval_task JOIN approval_request USING (request_id) WHERE document_id = @id AND document_type = 'Requisition' AND step_no = 1", new { id });
        Task Decide(TestUser user, string company) => app.AsAsync(user, company, x => x.GetRequiredService<ApprovalService>().DecideAsync(task, ApprovalDecision.Approve, null));
        foreach (var user in new[] { s.Requester.User, s.Head.User, s.Management, s.Hr, await app.CreateUserAsync("SUPER_ADMIN", null) })
            await Assert.ThrowsAsync<RecordNotFoundException>(() => Decide(user, "RTL"));
        await Assert.ThrowsAsync<RecordNotFoundException>(async () => await Decide(await app.CreateUserAsync("MANAGEMENT", "RAL"), "RAL"));
        await Decide(s.Manager.User, "RTL");
        await Assert.ThrowsAsync<BusinessRuleException>(() => Decide(s.Manager.User, "RTL"));
    }

    [Fact]
    public async Task Deciding_twice_at_the_same_moment_counts_once()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        await s.DecideAsync(s.Manager.User, id);
        await s.DecideAsync(s.Head.User, id);
        var task = (await s.DetailAsync(s.Management, id)).MyTaskId!.Value;
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            try { await app.AsAsync(s.Management, "RTL", x => x.GetRequiredService<ApprovalService>().DecideAsync(task, i % 2 == 0 ? ApprovalDecision.Approve : ApprovalDecision.Reject, "x")); return true; }
            catch (BusinessRuleException) { return false; }
        }));
        Assert.Single(results, r => r);
        var vacancies = await app.ScalarAsync<int>("SELECT count(*) FROM vacancy WHERE requisition_id = @id", new { id });
        Assert.Equal(await s.StatusAsync(id) == "Approved" ? 1 : 0, vacancies);
    }

    [Theory]
    [InlineData("UPDATE employee_master SET reporting_manager_id = NULL WHERE employee_id = @Requester", "no reporting manager")]
    [InlineData("UPDATE department_master SET head_employee_id = NULL WHERE department_id = @Department", "no head")]
    [InlineData("UPDATE employee_master SET is_active = false WHERE employee_id = @Head", "no longer active")]
    [InlineData("UPDATE user_master SET is_active = false WHERE employee_id = @Head", "no RMS login")]
    public async Task Submission_stops_when_an_approver_is_missing(string sql, string error)
    {
        var s = await HiringScene.CreateAsync(app);
        await app.ExecuteAsync(sql, new { Requester = s.Requester.EmployeeId, Department = s.DepartmentId, Head = s.Head.EmployeeId });
        var form = await s.FormAsync();
        Assert.Contains(error, (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SubmitAsync(form))).Message);
        // Nothing was half-saved: no draft, no number, no request.
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM requisition WHERE department_id = @DepartmentId", new { s.DepartmentId }));
    }

    [Fact]
    public async Task A_pending_step_can_be_moved_but_not_to_the_people_who_raised_it()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        var task = (await s.DetailAsync(s.Manager.User, id)).MyTaskId!.Value;
        var admin = await s.PersonAsync("HR_HEAD");
        var deputy = await s.PersonAsync("REPORTING_MANAGER");
        var noLogin = await app.CreateEmployeeAsync("RTL", s.DepartmentCode);
        Task Move(TestUser user, int to) => app.AsAsync(user, "RTL", x => x.GetRequiredService<ApprovalService>().ReassignAsync(new ReassignForm { TaskId = task, EmployeeId = to, Reason = "On leave" }));

        await Assert.ThrowsAsync<ForbiddenException>(() => Move(s.Hr, deputy.EmployeeId)); // HR managers only watch.
        foreach (var wrong in new[] { s.Requester.EmployeeId, admin.EmployeeId, s.Manager.EmployeeId, noLogin })
            Assert.Equal("EmployeeId", (await Assert.ThrowsAsync<BusinessRuleException>(() => Move(admin.User, wrong))).Field);
        await Move(admin.User, deputy.EmployeeId);

        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.DetailAsync(s.Manager.User, id));
        await s.DecideAsync(deputy.User, id);
        var step = (await s.DetailAsync(id)).Rounds[0].Steps[0];
        Assert.Equal("Approved", step.Status);
        Assert.NotNull(step.ReassignedFrom);
    }

    [Fact]
    public async Task The_inbox_covers_every_company_but_only_my_own_steps()
    {
        var s = await HiringScene.CreateAsync(app);
        // The manager also approves for someone who works in another company.
        var other = await HiringScene.CreateAsync(app, "RAL");
        await app.ExecuteAsync("UPDATE employee_master SET reporting_manager_id = @M WHERE employee_id = @R", new { M = s.Manager.EmployeeId, R = other.Requester.EmployeeId });
        await s.SubmitAsync();
        await other.SubmitAsync();
        Task<List<InboxRow>> Inbox(TestUser user, string company, bool done = false) => app.AsAsync(user, company, async x => (await x.GetRequiredService<ApprovalService>().InboxAsync(new InboxQuery { Done = done, PageSize = 100 })).Items.ToList());
        Assert.Equal(["RAL", "RTL"], (await Inbox(s.Manager.User, "RTL")).Select(r => r.CompanyCode).Order());
        Assert.Empty(await Inbox(s.Requester.User, "RTL"));
        Assert.Empty(await Inbox(s.Manager.User, "RTL", done: true));
    }
}

/// <summary>Publishes workflow versions, which affects every request in the database, so it has its own.</summary>
public sealed class WorkflowTests(RmsApp app) : IClassFixture<RmsApp>
{
    private Task<T> AdminAsync<T>(TestUser admin, Func<WorkflowService, Task<T>> action) => app.AsAsync(admin, "RTL", s => action(s.GetRequiredService<WorkflowService>()));

    private async Task<int> PublishAsync(params WorkflowStepForm[] steps)
    {
        var admin = await app.CreateUserAsync("SUPER_ADMIN", null);
        var form = await AdminAsync(admin, w => w.GetFormAsync("Requisition"));
        (form.Steps, form.ChangeNote) = ([.. steps], "Test version");
        return await AdminAsync(admin, w => w.PublishAsync("Requisition", form));
    }

    private static WorkflowStepForm Step(int no, string type, params WorkflowConditionForm[] conditions) => new() { StepNo = no, StepName = type, ApproverType = type, Conditions = [.. conditions] };

    [Fact]
    public async Task Requests_keep_the_rules_they_started_with()
    {
        await PublishAsync(Step(1, "ReportingManager"), Step(2, "DepartmentHead"));
        var s = await HiringScene.CreateAsync(app);
        var before = await s.SubmitAsync();
        await PublishAsync(Step(1, "DepartmentHead"));
        var after = await s.SubmitAsync();
        await s.DecideAsync(s.Head.User, after);
        Assert.Equal("Approved", await s.StatusAsync(after));
        await s.DecideAsync(s.Manager.User, before);
        Assert.Equal("Pending", await s.StatusAsync(before));
        await s.DecideAsync(s.Head.User, before);
        Assert.Equal("Approved", await s.StatusAsync(before));
    }

    [Fact]
    public async Task Steps_with_the_same_order_run_at_the_same_time()
    {
        await PublishAsync(Step(1, "ReportingManager"), Step(1, "DepartmentHead"));
        var s = await HiringScene.CreateAsync(app);
        var id = await s.SubmitAsync();
        Assert.All((await s.DetailAsync(id)).Rounds[0].Steps, step => Assert.Equal("Pending", step.Status));
        await s.DecideAsync(s.Head.User, id); // Either order.
        Assert.Equal("Pending", await s.StatusAsync(id));
        await s.DecideAsync(s.Manager.User, id);
        Assert.Equal("Approved", await s.StatusAsync(id));

        // One rejection ends it for both.
        id = await s.SubmitAsync();
        await s.DecideAsync(s.Manager.User, id, ApprovalDecision.Reject, "No");
        Assert.Null((await s.DetailAsync(s.Head.User, id).ContinueWith(t => t.IsFaulted ? new RequisitionDetail() : t.Result)).MyTaskId);
    }

    [Fact]
    public async Task Parallel_steps_of_the_same_person_need_one_decision()
    {
        await PublishAsync(Step(1, "ReportingManager"), Step(1, "DepartmentHead"));
        var s = await HiringScene.CreateAsync(app);
        await app.ExecuteAsync("UPDATE department_master SET head_employee_id = @Id WHERE department_id = @DepartmentId", new { Id = s.Manager.EmployeeId, s.DepartmentId });
        var id = await s.SubmitAsync();
        await s.DecideAsync(s.Manager.User, id);
        Assert.Equal("Approved", await s.StatusAsync(id));
    }

    [Fact]
    public async Task A_step_can_depend_on_the_budget()
    {
        await PublishAsync(Step(1, "ReportingManager"), Step(2, "DepartmentHead", new WorkflowConditionForm { FactCode = "total_budget", Operator = ">", ComparedValue = "2000000" }));
        var s = await HiringScene.CreateAsync(app);
        Assert.Single((await s.DetailAsync(await s.SubmitAsync(await s.FormAsync(1, 1_500_000)))).Rounds[0].Steps);
        Assert.Equal(2, (await s.DetailAsync(await s.SubmitAsync(await s.FormAsync(2, 1_500_000)))).Rounds[0].Steps.Count);
    }

    [Fact]
    public async Task Publishing_needs_group_wide_access_and_the_latest_version()
    {
        var company = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        await Assert.ThrowsAsync<ForbiddenException>(() => AdminAsync(company, w => w.GetFormAsync("Requisition")));
        await Assert.ThrowsAsync<ForbiddenException>(() => AdminAsync(company, w => w.PublishAsync("Requisition", new WorkflowForm { ChangeNote = "x", Steps = [Step(1, "ReportingManager")] })));

        var admin = await app.CreateUserAsync("SUPER_ADMIN", null);
        var stale = await AdminAsync(admin, w => w.GetFormAsync("Requisition"));
        stale.ChangeNote = "Too late";
        var version = await PublishAsync(Step(1, "ReportingManager"));
        await Assert.ThrowsAsync<StaleRecordException>(() => AdminAsync(admin, w => w.PublishAsync("Requisition", stale)));
        var versions = await AdminAsync(admin, w => w.VersionsAsync("Requisition"));
        Assert.Equal(version, Assert.Single(versions, v => v.IsCurrent).VersionNo);
    }

    [Fact]
    public async Task A_step_added_on_the_page_is_published()
    {
        var client = await app.SignInAsAsync("SUPER_ADMIN", null);
        const string url = "/Approvals/Workflows/Requisition";
        var html = await client.TextAsync(url);
        var version = System.Text.RegularExpressions.Regex.Matches(html, "<input[^>]*name=\"Form\\.([A-Za-z]*Version[A-Za-z]*)\"[^>]*value=\"(\\d+)\"").Single();
        // The browser gives a new step a key of its own instead of the next number.
        var saved = await RmsApp.PostAsync(client, url, url, ("Form." + version.Groups[1].Value, version.Groups[2].Value), ("Form.ChangeNote", "Finance joins"),
            ("Form.Steps.Index", "0"), ("Form.Steps[0].StepNo", 1), ("Form.Steps[0].StepName", "Manager"), ("Form.Steps[0].ApproverType", "ReportingManager"),
            ("Form.Steps.Index", "n17"), ("Form.Steps[n17].StepNo", 2), ("Form.Steps[n17].StepName", "Finance check"), ("Form.Steps[n17].ApproverType", "Role"),
            ("Form.Steps[n17].ApproverRoleId", await app.ScalarAsync<int>("SELECT role_id FROM role_master WHERE role_code = 'MANAGEMENT'")));
        Assert.Equal(System.Net.HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains("Finance check", await client.TextAsync("/Approvals/Workflows"));
    }

    [Fact]
    public async Task A_published_version_cannot_be_edited_even_by_sql()
    {
        foreach (var sql in new[] { "UPDATE approval_workflow_step SET step_name = 'x'", "DELETE FROM approval_step_condition" })
            Assert.Contains("cannot be changed", (await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync(sql))).MessageText);
    }
}

/// <summary>Counts everything that is due, so it has its own database.</summary>
public sealed class ReminderTests(RmsApp app) : IClassFixture<RmsApp>
{
    private async Task<ReminderResult> RunAsync()
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ReminderService>().RunAsync();
    }

    private Task AgeAsync(int days) => app.ExecuteAsync("""
        UPDATE approval_task SET activated_on = activated_on - make_interval(days => @days), last_reminded_on = last_reminded_on - make_interval(days => @days);
        UPDATE requisition SET approved_on = approved_on - make_interval(days => @days), unfilled_reminded_on = unfilled_reminded_on - make_interval(days => @days);
        """, new { days });

    [Fact]
    public async Task Approvers_are_reminded_then_the_delay_is_escalated_then_unfilled_vacancies_are_reviewed()
    {
        var s = await HiringScene.CreateAsync(app);
        var hrHead = await app.CreateUserAsync("HR_HEAD", "RTL");
        var otherHead = await app.CreateUserAsync("HR_HEAD", "RAL");
        var id = await s.SubmitAsync();
        Assert.Equal(new ReminderResult(0, 0, 0), await RunAsync());

        await AgeAsync(2);
        // Two servers checking at the same moment send one reminder.
        var both = await Task.WhenAll(RunAsync(), RunAsync());
        Assert.Equal(1, both.Sum(r => r.Reminders));
        Assert.Equal(new ReminderResult(0, 0, 0), await RunAsync());
        Assert.Equal(1, await s.NotificationsAsync(s.Manager.User, "Approval reminder"));
        Assert.Equal(0, await s.NotificationsAsync(s.Head.User, "Approval reminder"));

        await AgeAsync(3);
        Assert.Equal(new ReminderResult(1, 1, 0), await RunAsync());
        Assert.Equal(1, await s.NotificationsAsync(hrHead, "Approval is late"));
        Assert.Equal(0, await s.NotificationsAsync(otherHead, "Approval is late"));
        await AgeAsync(2);
        Assert.Equal(new ReminderResult(1, 0, 0), await RunAsync()); // Escalated once, reminded again.
        await s.DecideAsync(s.Manager.User, id); // Still the approver.

        await s.DecideAsync(s.Head.User, id);
        await s.DecideAsync(s.Management, id);
        await AgeAsync(44);
        Assert.Equal(new ReminderResult(0, 0, 0), await RunAsync());
        await AgeAsync(1);
        Assert.Equal(new ReminderResult(0, 0, 1), await RunAsync());
        Assert.Equal(new ReminderResult(0, 0, 0), await RunAsync());
        Assert.Equal(1, await s.NotificationsAsync(s.Requester.User, "Review an unfilled requisition"));
        await AgeAsync(45);
        await s.CloseAsync(id, 1);
        Assert.Equal(new ReminderResult(0, 0, 0), await RunAsync());
    }
}
