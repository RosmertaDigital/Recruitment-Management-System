using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Joining;
using RMS.Libraries.Offers;
using RMS.Libraries.Shared;

namespace RMS.Tests;

/// <summary>What happens between the accepted offer letter and the first working day.</summary>
public sealed class JoiningTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static DateOnly Today => OfferScene.Today;

    // ---------------------------------------------------------------- before the first day
    [Fact]
    public async Task An_accepted_offer_letter_starts_the_joining_with_its_own_checklist()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        var page = await s.JoiningAsync(id);
        Assert.Equal((JoiningStatus.Planned, Today.AddDays(40), Today.AddDays(40)), (page.Joining.Status, page.Joining.OfferedDate, page.Joining.JoiningDate));
        Assert.NotNull(page.Joining.DateConfirmedOn);
        Assert.Equal(6, page.Items.Count);
        Assert.True(page.IsBlocked);
        Assert.Equal(ApplicationStatus.JoiningPending, await s.PipelineAsync(id));
        Assert.Equal(Today.AddDays(40), (await s.Ats.DetailAsync(id)).AfterSelection!.JoiningDate);

        // Changing the master later does not change a running joining.
        await app.ExecuteAsync("INSERT INTO joining_task_master (joining_task_code, joining_task_name) VALUES ('LATER', 'Added later')");
        Assert.Equal(6, (await s.JoiningAsync(id)).Items.Count);
        await app.ExecuteAsync("DELETE FROM joining_task_master WHERE joining_task_code = 'LATER'");
    }

    [Fact]
    public async Task Moving_the_date_is_kept_in_the_history_and_a_date_we_ask_for_must_be_confirmed_again()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.DeferAsync(id, Today.AddDays(50), "Candidate");
        var page = await s.JoiningAsync(id);
        Assert.Equal(Today.AddDays(50), page.Joining.JoiningDate);
        Assert.NotNull(page.Joining.DateConfirmedOn);

        await s.DeferAsync(id, Today.AddDays(45), "Company");
        page = await s.JoiningAsync(id);
        Assert.Null(page.Joining.DateConfirmedOn);
        Assert.Equal([(Today.AddDays(50), Today.AddDays(45)), (Today.AddDays(40), Today.AddDays(50))], page.Deferrals.Select(d => (d.OldDate, d.NewDate)));
        Assert.Equal(Today.AddDays(40), page.Joining.OfferedDate);
        await s.AsAsync<JoiningService>(s.Hr, x => x.ConfirmDateAsync(id, page.Joining.JoiningId, page.Joining.RowVersion));
        Assert.NotNull((await s.JoiningAsync(id)).Joining.DateConfirmedOn);
        Assert.Equal(2, await s.Ats.Hiring.NotificationsAsync(s.Ats.Hiring.Requester.User, "Joining date moved"));

        Assert.Equal("NewDate", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.DeferAsync(id, Today.AddDays(45), "Company"))).Field);
        Assert.Equal("NewDate", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.DeferAsync(id, Today.AddDays(-1), "Company"))).Field);
        await Assert.ThrowsAsync<StaleRecordException>(() => s.AsAsync<JoiningService>(s.Hr, x => x.DeferAsync(id, new DeferForm { JoiningId = page.Joining.JoiningId, RowVersion = 1, NewDate = Today.AddDays(60), AskedBy = "Company", Reason = "x" })));
        await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync("UPDATE joining_deferral SET reason = 'other' WHERE joining_id = @JoiningId", new { page.Joining.JoiningId }));
    }

    [Fact]
    public async Task Checklist_items_and_notes_are_recorded()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        var joining = (await s.JoiningAsync(id)).Joining.JoiningId;
        await s.AsAsync<JoiningService>(s.Hr, x => x.SetItemAsync(id, joining, 2, true));
        await s.AsAsync<JoiningService>(s.Hr, x => x.SetItemAsync(id, joining, 2, true)); // A double click changes nothing.
        await s.AsAsync<JoiningService>(s.Hr, x => x.AddNoteAsync(id, joining, "Prefers the morning"));
        var page = await s.JoiningAsync(id);
        Assert.Equal([2], page.Items.Where(i => i.DoneOn is not null).Select(i => i.LineNo));
        Assert.Equal(2, page.Activity.Count);
        await s.AsAsync<JoiningService>(s.Hr, x => x.SetItemAsync(id, joining, 2, false));
        Assert.All((await s.JoiningAsync(id)).Items, i => Assert.Null(i.DoneOn));
    }

    // ---------------------------------------------------------------- the first day
    [Fact]
    public async Task Missing_documents_stop_the_joining_unless_the_hr_head_gives_a_reason()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.DueAsync(id);
        // The HR Manager cannot get around it, not even by ticking the box in a hand-made request.
        Assert.Contains("HR Head", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id, reason: "Please"))).Message);
        Assert.Equal("Override", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id, s.HrHead))).Field);
        Assert.Equal("OverrideReason", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id, s.HrHead, reason: " "))).Field);
        Assert.Equal("Selected", await s.Ats.StatusAsync(id));
        Assert.Equal("Reserved", await s.VacanciesAsync());

        await s.JoinAsync(id, s.HrHead, "Degree certificate follows next week");
        Assert.Equal("Joined", await s.Ats.StatusAsync(id));
        Assert.Equal("Degree certificate follows next week", (await s.JoiningAsync(id)).Joining.OverrideReason);
        Assert.Contains((await s.Ats.DetailAsync(id)).Timeline, e => e.Title == "Joined without all documents" && e.Detail!.Contains("Degree certificate follows"));
        // The documents can still be completed.
        await s.UploadAsync(id, "Photograph");
    }

    [Fact]
    public async Task Confirming_the_joining_fills_the_vacancy_and_closes_the_requisition_and_the_job()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.DueAsync(id);
        await s.VerifyAllAsync(id);
        await s.JoinAsync(id);

        Assert.Equal("Joined", await s.Ats.StatusAsync(id));
        Assert.Equal(ApplicationStatus.Joined, await s.PipelineAsync(id));
        Assert.Equal("Filled", await s.VacanciesAsync());
        var requisition = await app.ScalarAsync<int>("SELECT requisition_id FROM job WHERE job_id = @JobId", new { s.Ats.JobId });
        Assert.Equal("Closed", await s.Ats.Hiring.StatusAsync(requisition));
        Assert.Equal("Closed", await s.Ats.Hiring.JobStatusAsync(s.Ats.JobId));
        var page = await s.JoiningAsync(id);
        Assert.Equal((JoiningStatus.Joined, (DateOnly?)Today), (page.Joining.Status, page.Joining.JoinedOn));
        Assert.Null(page.Joining.OverrideReason);
        Assert.Equal(1, await s.Ats.Hiring.NotificationsAsync(s.Ats.Recruiter, "Candidate joined"));
        Assert.Equal(1, await s.Ats.Hiring.NotificationsAsync(s.Ats.Hiring.Requester.User, "Candidate joined"));

        var detail = await s.Ats.DetailAsync(id, s.Hr);
        Assert.Empty(detail.Actions);
        Assert.Empty(detail.Missing);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.NoShowAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.DeferAsync(id, Today.AddDays(5), "Company"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.WithdrawAsync(id, LetterTypes.Offer));
        await Assert.ThrowsAnyAsync<Exception>(() => s.Ats.ActAsync(id, ApplicationAction.Withdraw, s.Hr, reason: "OTHEROFFER"));
        // Not even directly in the database.
        await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync("UPDATE joining SET status = 'Planned', joined_on = NULL WHERE application_id = @id", new { id }));
        await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync("UPDATE application SET vacancy_id = NULL WHERE application_id = @id", new { id }));
        Assert.Equal("Filled", await s.VacanciesAsync());
    }

    [Fact]
    public async Task The_requisition_stays_open_while_positions_are_left()
    {
        var s = await OfferScene.CreateAsync(app, vacancies: 3);
        var id = await s.AcceptedAsync();
        await s.DueAsync(id);
        await s.JoinAsync(id, s.HrHead, "Fine");
        var requisition = await app.ScalarAsync<int>("SELECT requisition_id FROM job WHERE job_id = @JobId", new { s.Ats.JobId });
        Assert.Equal("Filled Open Open", await s.VacanciesAsync());
        Assert.NotEqual("Closed", await s.Ats.Hiring.StatusAsync(requisition));
        Assert.Equal("Open", await s.Ats.Hiring.JobStatusAsync(s.Ats.JobId));

        // HR closes one that is no longer needed and may open it again.
        await s.Ats.Hiring.CloseAsync(requisition, 1);
        Assert.Equal("PartlyClosed", await s.Ats.Hiring.StatusAsync(requisition));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Ats.Hiring.CloseAsync(requisition, 2)); // Never a filled one.
        await s.Ats.Hiring.CloseAsync(requisition, 1);
        Assert.Equal("Closed", await s.Ats.Hiring.StatusAsync(requisition));
        await s.Ats.Hiring.ReopenAsync(requisition, 1);
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM vacancy WHERE requisition_id = @requisition AND status = 'Filled'", new { requisition }));
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM vacancy WHERE requisition_id = @requisition AND status = 'Open'", new { requisition }));
    }

    [Fact]
    public async Task The_first_working_day_lies_between_the_acceptance_and_today()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.VerifyAllAsync(id);
        Assert.Equal("JoinedOn", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id, day: Today.AddDays(1)))).Field);
        Assert.Equal("JoinedOn", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.JoinAsync(id, day: Today.AddDays(-1)))).Field);
        await s.JoinAsync(id); // Earlier than agreed is fine.
        Assert.Equal("Joined", await s.Ats.StatusAsync(id));
    }

    [Fact]
    public async Task Two_people_confirming_at_the_same_moment_fill_one_position()
    {
        var s = await OfferScene.CreateAsync(app, vacancies: 2);
        var id = await s.AcceptedAsync();
        await s.VerifyAllAsync(id);
        var form = await s.JoinFormAsync(id);
        var results = await s.Ats.RaceAsync("joining", () => s.AsAsync<JoiningService>(s.Hr, x => x.ConfirmAsync(id, form)), () => s.AsAsync<JoiningService>(s.HrHead, async x =>
        {
            try { await x.ConfirmAsync(id, form); }
            catch (StaleRecordException) { throw new BusinessRuleException("Second"); }
        }));
        Assert.Equal(1, results.Count(r => r));
        Assert.Equal("Filled Open", await s.VacanciesAsync());
        await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync("INSERT INTO joining (company_id, application_id, letter_id, offered_date, joining_date, created_by_user_id) SELECT company_id, application_id, letter_id, offered_date, joining_date, created_by_user_id FROM joining WHERE application_id = @id", new { id }));
    }

    [Fact]
    public async Task An_application_on_hold_cannot_join()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.DueAsync(id);
        await s.Ats.ActAsync(id, ApplicationAction.Hold, s.Hr, "Budget freeze");
        await Assert.ThrowsAnyAsync<BusinessRuleException>(() => s.JoinAsync(id, s.HrHead, "Go"));
        await s.Ats.ActAsync(id, ApplicationAction.Resume, s.Hr);
        await s.JoinAsync(id, s.HrHead, "Go");
        Assert.Equal("Joined", await s.Ats.StatusAsync(id));
    }

    // ---------------------------------------------------------------- not coming
    [Fact]
    public async Task A_no_show_opens_the_vacancy_and_a_second_offer_starts_a_new_joining()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.NoShowAsync(id)); // The day has not come.
        await s.DueAsync(id, 2);
        Assert.Equal("ReasonId", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.NoShowAsync(id, reason: null))).Field);
        await s.NoShowAsync(id);
        Assert.Equal("Withdrawn", await s.Ats.StatusAsync(id));
        Assert.Equal("Open", await s.VacanciesAsync());
        Assert.Equal(LetterStatus.Withdrawn, (await s.LetterAsync(id, LetterTypes.Offer)).Status);
        Assert.Equal((JoiningStatus.NoShow, "Phone is switched off"), ((await s.JoiningAsync(id)).Joining.Status, (await s.JoiningAsync(id)).Joining.EndedReason));
        Assert.Equal("Open", await s.Ats.Hiring.JobStatusAsync(s.Ats.JobId));

        await s.Ats.ActAsync(id, ApplicationAction.Reopen, s.HrHead, "Was in hospital");
        await s.ApproveSalaryAsync(id);
        await s.SendHireAsync(id);
        await s.DecideHireAsync(id);
        await s.AcceptLettersAsync(id);
        var page = await s.JoiningAsync(id);
        Assert.Equal(JoiningStatus.Planned, page.Joining.Status);
        Assert.Equal(JoiningStatus.NoShow, Assert.Single(page.Earlier).Status);
        Assert.Equal("Reserved", await s.VacanciesAsync());
    }

    [Fact]
    public async Task Withdrawing_the_application_or_the_letter_cancels_the_joining()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.WithdrawAsync(id, LetterTypes.Offer, "Wrong department in the letter");
        Assert.Equal((JoiningStatus.Cancelled, "Wrong department in the letter"), ((await s.JoiningAsync(id)).Joining.Status, (await s.JoiningAsync(id)).Joining.EndedReason));
        Assert.Equal("Reserved", await s.VacanciesAsync());
        await s.ReleasedAsync(id, LetterTypes.Offer);
        await s.AnswerAsync(id, LetterStatus.Accepted, LetterTypes.Offer);
        Assert.Equal(JoiningStatus.Planned, (await s.JoiningAsync(id)).Joining.Status);

        await s.Ats.ActAsync(id, ApplicationAction.Withdraw, s.Hr, reason: "OTHEROFFER");
        Assert.Equal(JoiningStatus.Cancelled, (await s.JoiningAsync(id)).Joining.Status);
        Assert.Equal("Open", await s.VacanciesAsync());
    }

}

/// <summary>Who sees a joining, and what follows it. Apart from JoiningTests so that both run at the same time.</summary>
public sealed class JoiningAccessTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static DateOnly Today => OfferScene.Today;

    [Fact]
    public async Task Only_people_with_access_reach_a_joining()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.DueAsync(id);
        Assert.False((await s.JoiningAsync(id, s.Ats.Recruiter)).CanAct);
        Assert.False((await s.JoiningAsync(id, s.Management)).CanAct);
        await Assert.ThrowsAsync<ForbiddenException>(() => s.JoinAsync(id, s.Ats.Recruiter));
        await Assert.ThrowsAsync<ForbiddenException>(() => s.JoinAsync(id, s.Management));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.JoiningAsync(id, s.Ats.Hiring.Requester.User));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.JoinAsync(id, s.Ats.Hiring.Requester.User, "x", version: 1));

        var url = $"/Joining/Details/{id}";
        foreach (var handler in new[] { "", "?handler=ConfirmForm", "?handler=DeferForm", "?handler=NoShowForm" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsAsync("HR_HEAD", "RAL")).StatusAsync(url + handler));
            Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsAsync("RECRUITER", "RTL")).StatusAsync(url + handler)); // Not their job.
            Assert.Equal(HttpStatusCode.OK, await (await app.SignInAsync(s.Hr)).StatusAsync(url + handler));
        }
        Assert.Contains(await s.ListAsync(s.Ats.Recruiter), r => r.ApplicationId == id);
        Assert.DoesNotContain(await s.ListAsync(await app.CreateUserAsync("RECRUITER", "RTL")), r => r.ApplicationId == id);
        Assert.Contains(await s.ListAsync(s.Hr, "due"), r => r.ApplicationId == id);
        Assert.Contains(await s.ListAsync(s.Hr, "documents"), r => r.ApplicationId == id);
        Assert.DoesNotContain(await s.ListAsync(s.Hr, "joined"), r => r.ApplicationId == id);
        // Somebody limited to another department.
        var limited = await app.CreateUserAsync("HR_MANAGER", "RTL", "IT");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.JoiningAsync(id, limited));
        Assert.DoesNotContain(await s.ListAsync(limited), r => r.ApplicationId == id);
    }

    [Fact]
    public async Task Every_filter_of_the_lists_works()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        foreach (var (list, filters) in AfterSelectionService.Filters)
            foreach (var show in filters.Select(f => f.Key).Append(null!))
                await app.AsAsync(user, "RTL", x => x.GetRequiredService<AfterSelectionService>().ListAsync(list, new SelectionQuery { Show = show, Search = "a" }));
    }

    [Fact]
    public async Task The_calendar_shows_joinings_to_those_who_may_open_them()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        Task<List<JoiningEntry>> On(TestUser user) => s.AsAsync<JoiningService, List<JoiningEntry>>(user, x => x.CalendarAsync(Today.AddDays(38), Today.AddDays(42)));
        Assert.True((await On(s.Hr)).Single(j => j.ApplicationId == id).CanOpen);
        Assert.True((await On(s.Ats.Recruiter)).Single(j => j.ApplicationId == id).CanOpen);
        Assert.False((await On(s.Ats.Hiring.Requester.User)).Single(j => j.ApplicationId == id).CanOpen);
        Assert.DoesNotContain(await On(await app.CreateUserAsync("INTERVIEWER", "RTL")), j => j.ApplicationId == id);
        Assert.Contains((await s.Ats.DetailAsync(id)).Candidate.FullName, await (await app.SignInAsync(s.Hr)).TextAsync($"/Interviews?week={Today.AddDays(40):yyyy-MM-dd}"));
    }

    // ---------------------------------------------------------------- employee record and HRMS
    [Fact]
    public async Task The_employee_record_starts_with_what_recruitment_knows_and_belongs_to_one_joiner()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        var joining = (await s.JoiningAsync(id)).Joining.JoiningId;
        Task<EmployeeForm> Form() => s.AsAsync<JoiningService, EmployeeForm>(s.HrHead, x => x.EmployeeFormAsync(joining));
        await Assert.ThrowsAsync<RecordNotFoundException>(Form); // Not joined yet.
        await s.VerifyAllAsync(id);
        await s.JoinAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.AsAsync<JoiningService>(s.Hr, x => x.MarkHandedOverAsync(joining)));

        var form = await Form();
        Assert.Equal((joining, Today, s.Ats.Hiring.DepartmentId, s.Ats.Hiring.Requester.EmployeeId), (form.JoiningId, form.DateOfJoining, form.DepartmentId, form.ReportingManagerId));
        form.Code = RmsApp.Unique("NEW");
        await s.AsAsync<EmployeeMasterService>(s.HrHead, x => x.SaveAsync(form));
        Assert.Contains(form.Code!, (await s.JoiningAsync(id)).Joining.EmployeeLabel);
        await Assert.ThrowsAsync<RecordNotFoundException>(Form);
        form.Code = RmsApp.Unique("NEW");
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.AsAsync<EmployeeMasterService>(s.HrHead, x => x.SaveAsync(form)));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM employee_master WHERE employee_code = @Code", new { form.Code }));

        Task<PageResult<NewJoinerRow>> Open(string? show = null, TestUser? user = null) => s.AsAsync<JoiningService, PageResult<NewJoinerRow>>(user ?? s.Hr, x => x.HandoverAsync(new HandoverQuery { Show = show, PageSize = 100 }));
        Assert.Contains((await Open()).Items, x => x.JoiningId == joining);
        await s.AsAsync<JoiningService>(s.Hr, x => x.MarkHandedOverAsync(joining));
        Assert.DoesNotContain((await Open()).Items, x => x.JoiningId == joining);
        Assert.Contains((await Open("done")).Items, x => x.JoiningId == joining);
        Assert.Empty((await app.AsAsync(await app.CreateUserAsync("HR_HEAD", "RAL"), "RAL", x => x.GetRequiredService<JoiningService>().HandoverAsync(new HandoverQuery { Show = "done" }))).Items);
        await Assert.ThrowsAsync<ForbiddenException>(() => Open(user: s.Ats.Recruiter));
        var stranger = await app.CreateUserAsync("HR_HEAD", "RAL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(stranger, "RAL", x => x.GetRequiredService<JoiningService>().MarkHandedOverAsync(joining)));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(stranger, "RAL", x => x.GetRequiredService<JoiningService>().EmployeeFormAsync(joining)));

        var file = await (await app.SignInAsync(s.Hr)).GetAsync("/Joining/Handover?handler=File&Show=done");
        using var book = new ClosedXML.Excel.XLWorkbook(await file.Content.ReadAsStreamAsync());
        Assert.Contains("Employee code", book.Worksheet(1).Row(1).CellsUsed().Select(c => c.GetString()));
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE action = 'Exported' AND entity_type = 'Joining' AND user_id = @UserId", new { s.Hr.UserId }));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM information_schema.columns WHERE table_name = 'hrms_new_joiner' AND column_name ~ 'ctc|salary|amount|budget|bank|aadhaar|(^|_)pan(_|$)'"));
    }
}

/// <summary>In a class of its own: a reminder run looks at the whole database.</summary>
public sealed class JoiningReminderTests(RmsApp app) : IClassFixture<RmsApp>
{
    private async Task<int> RunAsync()
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ReminderService>().RunAsync()).JoiningReminders;
    }

    [Fact]
    public async Task Hr_and_the_recruiter_are_reminded_before_and_after_the_day()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        Assert.Equal(0, await RunAsync()); // 40 days ahead.
        await s.DueAsync(id, -3);
        Assert.Equal(1, (await Task.WhenAll(RunAsync(), RunAsync())).Sum());
        Assert.Equal(0, await RunAsync());
        Assert.Equal(1, await s.Ats.Hiring.NotificationsAsync(s.Hr, "A new colleague joins soon"));
        Assert.Equal(1, await s.Ats.Hiring.NotificationsAsync(s.Ats.Recruiter, "A new colleague joins soon"));
        Assert.Equal(0, await s.Ats.Hiring.NotificationsAsync(s.Management, "A new colleague joins soon"));

        await s.DueAsync(id, 1);
        await app.ExecuteAsync("UPDATE joining SET last_reminded_on = now() - interval '3 days'");
        Assert.Equal(1, await RunAsync());
        Assert.Equal(0, await RunAsync());
        Assert.Equal(1, await s.Ats.Hiring.NotificationsAsync(s.Hr, "Confirm the joining"));
        await s.JoinAsync(id, s.HrHead, "Fine");
        await app.ExecuteAsync("UPDATE joining SET last_reminded_on = now() - interval '9 days'");
        Assert.Equal(0, await RunAsync());
    }
}
