using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;
using A = RMS.Libraries.Applications.ApplicationAction;

namespace RMS.Tests;

public sealed class InterviewTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static Task RunAsync(AtsScene scene, TestUser user, Func<InterviewService, Task> action) => scene.AsAsync(user, s => action(s.GetRequiredService<InterviewService>()));

    // ---------------------------------------------------------------- scheduling
    [Fact]
    public async Task Scheduling_tells_the_panel_and_moves_the_card()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, interviewer) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        Assert.Equal(ApplicationStatus.Shortlisted, (await scene.DetailAsync(id)).Pipeline);
        var interview = await scene.ScheduleAsync(id, 0, interviewer);
        Assert.Equal(ApplicationStatus.InterviewScheduled, (await scene.DetailAsync(id)).Pipeline);
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(user, "You have an interview to take"));
        await scene.HoldAsync(interview);
        Assert.Equal(ApplicationStatus.FeedbackPending, (await scene.DetailAsync(id)).Pipeline);
        await app.ExecuteAsync("UPDATE interview SET ends_at = now() + interval '1 hour' WHERE interview_id = @interview", new { interview });
        Assert.Equal(ApplicationStatus.InterviewInProgress, (await scene.DetailAsync(id)).Pipeline);
    }

    [Fact]
    public async Task Nobody_is_booked_twice()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, busy) = await scene.InterviewerAsync();
        var (_, free) = await scene.InterviewerAsync();
        var (one, two) = (await scene.ToInterviewAsync(), await scene.ToInterviewAsync());
        await scene.ScheduleAsync(one, 0, busy);
        var clash = await scene.ScheduleFormAsync(two, 0, busy);
        clash.StartTime = new TimeOnly(10, 30);
        Assert.Contains("already has an interview", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(clash))).Message);
        clash.StartTime = new TimeOnly(10, 45); // Straight after the first one is fine.
        await scene.ScheduleAsync(clash);

        var same = await scene.ScheduleFormAsync(one, 1, free);
        same.StartTime = new TimeOnly(10, 15);
        Assert.Equal("StartTime", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(same))).Field); // The candidate is taken.

        var day = IndianTimeZone.Today.AddDays(3);
        await RunAsync(scene, user, s => s.AddBusyAsync(new BusyForm { FromDate = day, FromTime = new(9, 0), ToDate = day, ToTime = new(18, 0), Note = "Private matter" }));
        var away = await scene.ScheduleFormAsync(one, 1, busy);
        away.Date = day;
        Assert.Contains("not available", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(away))).Message);
        var shown = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<InterviewService>().BusyAsync(one, day));
        Assert.Equal("Not available", Assert.Single(shown, b => b.InterviewerId == busy).Reason); // The note stays private.
    }

    [Fact]
    public async Task Two_recruiters_booking_one_interviewer_at_once_get_one_interview()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (_, interviewer) = await scene.InterviewerAsync();
        var forms = new[] { await scene.ScheduleFormAsync(await scene.ToInterviewAsync(), 0, interviewer), await scene.ScheduleFormAsync(await scene.ToInterviewAsync(), 0, interviewer) };
        var results = await scene.RaceAsync("interview", [.. forms.Select(f => (Func<Task>)(() => scene.ScheduleAsync(f)))]);
        Assert.Single(results, r => r);
    }

    [Fact]
    public async Task Only_suitable_interviewers_of_the_company_can_be_chosen()
    {
        var scene = await AtsScene.CreateAsync(app);
        var foreign = await (await AtsScene.CreateAsync(app, "RAL")).InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(id, 0, foreign.InterviewerId));
        var withoutLogin = await scene.AddInterviewerAsync(await app.CreateEmployeeAsync("RTL"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(id, 0, withoutLogin));
        var (_, hrOnly) = await scene.InterviewerAsync();
        await app.ExecuteAsync("UPDATE interviewer SET takes_technical = false WHERE interviewer_id = @hrOnly", new { hrOnly });
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(id, 0, hrOnly));
        var past = await scene.ScheduleFormAsync(id, 1, hrOnly);
        past.Date = IndianTimeZone.Today.AddDays(-1);
        Assert.Equal("Date", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(past))).Field);
    }

    [Fact]
    public async Task Rescheduling_needs_a_reason_and_keeps_the_history()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (first, a) = await scene.InterviewerAsync();
        var (second, b) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        var interview = await scene.ScheduleAsync(id, 0, a);
        var form = await FormAsync();
        form.Date = form.Date!.Value.AddDays(1);
        Assert.Equal("Reason", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScheduleAsync(form))).Field);
        (form.Reason, form.InterviewerIds) = ("Candidate asked", [b]);
        await scene.ScheduleAsync(form);
        Assert.Equal("Candidate asked", Assert.Single((await scene.DetailAsync(id)).Rounds[0].Live!.Changes).Reason);
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(first, "You are no longer needed for an interview"));
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(second, "You have an interview to take"));
        await Assert.ThrowsAsync<StaleRecordException>(() => scene.ScheduleAsync(form));

        async Task<ScheduleForm> FormAsync() => (await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<InterviewService>().GetScheduleAsync(id, null, interview))).Form;
    }

    [Fact]
    public async Task A_no_show_frees_the_round()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (_, interviewer) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        var interview = await scene.ScheduleAsync(id, 0, interviewer);
        Task StopAsync(string? party) => RunAsync(scene, scene.Recruiter, s => s.StopAsync(id, new InterviewStopForm { InterviewId = interview, Type = "NoShow", AbsentParty = party, Reason = "Did not join" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => StopAsync("Candidate")); // Not started yet.
        await scene.HoldAsync(interview);
        await Assert.ThrowsAsync<BusinessRuleException>(() => StopAsync(null));
        await StopAsync("Candidate");
        Assert.Equal(ApplicationStatus.Shortlisted, (await scene.DetailAsync(id)).Pipeline);
        await scene.ScheduleAsync(id, 0, interviewer);
        Assert.Equal(["Scheduled", "NoShow"], (await scene.DetailAsync(id)).Rounds[0].Interviews.Select(i => i.Status));
    }

    [Fact]
    public async Task Rejecting_cancels_coming_interviews()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, interviewer) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        var interview = await scene.ScheduleAsync(id, 0, interviewer);
        await scene.ActAsync(id, A.Reject, reason: "SKILLS");
        Assert.Equal("Cancelled", await app.ScalarAsync<string>("SELECT status FROM interview WHERE interview_id = @interview", new { interview }));
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(user, "Interview cancelled"));
    }

    // ---------------------------------------------------------------- feedback
    [Fact]
    public async Task Feedback_is_complete_and_final()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, interviewer) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        var interview = await scene.ScheduleAsync(id, 0, interviewer);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.FeedbackAsync(user, interview)); // Not started yet.
        await scene.HoldAsync(interview);
        var missing = await Assert.ThrowsAsync<IncompleteException>(() => RunAsync(scene, user, s => s.SubmitAsync(new FeedbackForm { InterviewId = interview, Recommendation = "Yes", Comments = "Fine" })));
        Assert.Equal(6, missing.Missing.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Finalise));
        await scene.FeedbackAsync(user, interview);
        Assert.Equal("Completed", await app.ScalarAsync<string>("SELECT status FROM interview WHERE interview_id = @interview", new { interview }));
        await Assert.ThrowsAnyAsync<BusinessRuleException>(() => scene.FeedbackAsync(user, interview));
        await Assert.ThrowsAnyAsync<Exception>(() => app.ExecuteAsync("UPDATE interview_feedback SET recommendation = 'No' WHERE interview_id = @interview", new { interview }));
    }

    [Fact]
    public async Task An_interview_waits_for_every_mandatory_member_who_do_not_see_each_other_first()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (one, a) = await scene.InterviewerAsync();
        var (two, b) = await scene.InterviewerAsync();
        var (_, c) = await scene.InterviewerAsync();
        var id = await scene.ToInterviewAsync();
        var form = await scene.ScheduleFormAsync(id, 0, a, b, c);
        form.OptionalIds = [c];
        var interview = await scene.ScheduleAsync(form);
        await scene.HoldAsync(interview);
        await scene.FeedbackAsync(one, interview, "No");
        Assert.Equal("Scheduled", await app.ScalarAsync<string>("SELECT status FROM interview WHERE interview_id = @interview", new { interview }));

        var before = await scene.AsAsync(two, s => s.GetRequiredService<InterviewService>().FeedbackPageAsync(interview));
        var hidden = before.Interview.Panel.Single(p => p.FeedbackId is not null);
        Assert.True(hidden.IsHidden);
        Assert.Null(hidden.Comments);
        Assert.Empty(hidden.Scores);
        await scene.FeedbackAsync(two, interview);
        Assert.Equal("Completed", await app.ScalarAsync<string>("SELECT status FROM interview WHERE interview_id = @interview", new { interview }));
        var after = await scene.AsAsync(two, s => s.GetRequiredService<InterviewService>().FeedbackPageAsync(interview));
        Assert.Contains(after.Interview.Panel, p => p.Recommendation == "No" && !p.IsHidden);
    }

    [Fact]
    public async Task An_interviewer_sees_the_interview_but_no_contact_details_or_application()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, interviewer) = await scene.InterviewerAsync();
        var form = await scene.FormAsync();
        var candidate = await scene.SaveAsync(scene.Recruiter, form, AtsScene.Pdf("Hello"));
        var id = await scene.ToInterviewAsync(candidate);
        var interview = await scene.ScheduleAsync(id, 0, interviewer);
        var client = await app.SignInAsync(user);
        var html = await client.TextAsync($"/Interviews/Feedback/{interview}");
        Assert.Contains(form.FullName!, html);
        Assert.DoesNotContain(form.Email!, html);
        Assert.DoesNotContain(form.Mobile!, html);
        Assert.DoesNotContain("CTC", html);
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync($"/Interviews/Feedback/{interview}?handler=Resume&inline=true"));
        Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync($"/Applications/Details/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync($"/Candidates/Details/{candidate}"));
        Assert.StartsWith("BEGIN:VCALENDAR", await client.TextAsync($"/Interviews?handler=File&interviewId={interview}"));

        var (other, _) = await scene.InterviewerAsync();
        var stranger = await app.SignInAsync(other);
        foreach (var url in new[] { $"/Interviews/Feedback/{interview}", $"/Interviews/Feedback/{interview}?handler=Resume", $"/Interviews?handler=File&interviewId={interview}" })
            Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync(url));
        Assert.DoesNotContain(form.FullName!, await stranger.TextAsync("/Interviews?week=" + IndianTimeZone.Today.AddDays(2).ToString("yyyy-MM-dd")));
        Assert.Contains(form.FullName!, await client.TextAsync("/Interviews?week=" + IndianTimeZone.Today.AddDays(2).ToString("yyyy-MM-dd")));
    }

    [Fact]
    public async Task Final_selection_without_feedback_needs_authority_and_a_reason()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ToInterviewAsync();
        Assert.Contains("HR Head", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Finalise))).Message);
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(id, A.Finalise, comments: "Hurry", isOverride: true));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Finalise, scene.Hiring.Hr, isOverride: true));
        await scene.ActAsync(id, A.Finalise, scene.Hiring.Hr, "Interviewed on paper", isOverride: true);
        Assert.Contains((await scene.DetailAsync(id)).Timeline, e => e.EventType == "Override" && e.Detail!.Contains("Interviewed on paper"));
    }

    [Fact]
    public async Task Missing_feedback_is_reminded_once_a_day()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (user, interviewer) = await scene.InterviewerAsync();
        var interview = await scene.ScheduleAsync(await scene.ToInterviewAsync(), 0, interviewer);
        await scene.HoldAsync(interview, 30);
        async Task RemindAsync() { await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<ReminderService>().RunAsync(); }
        await RemindAsync();
        await RemindAsync();
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(user, "Your interview feedback is missing"));
    }

    // ---------------------------------------------------------------- rounds and set-up
    [Fact]
    public async Task Extra_rounds_can_be_added_and_removed_but_template_rounds_stay()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ToInterviewAsync();
        await RunAsync(scene, scene.Recruiter, s => s.AddRoundAsync(new RoundForm { ApplicationId = id, RoundName = "Case study", RoundType = "Technical" }));
        var rounds = (await scene.DetailAsync(id)).Rounds;
        Assert.Equal(4, rounds.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => RunAsync(scene, scene.Recruiter, s => s.RemoveRoundAsync(id, rounds[0].RoundId)));
        await RunAsync(scene, scene.Recruiter, s => s.RemoveRoundAsync(id, rounds[3].RoundId));
        Assert.Equal(3, (await scene.DetailAsync(id)).Rounds.Count);
    }

    [Fact]
    public async Task The_most_specific_template_is_used_and_the_shared_one_is_protected()
    {
        var scene = await AtsScene.CreateAsync(app, "RDSL");
        Task SaveAsync(TestUser user, TemplateForm form) => scene.AsAsync(user, s => s.GetRequiredService<InterviewSetupService>().SaveTemplateAsync(form));
        var form = new TemplateForm { TemplateName = "Engineers", DesignationId = await app.DesignationIdAsync(), Rounds = [new() { RoundName = "Coding", RoundType = "Technical" }] };
        await Assert.ThrowsAsync<ForbiddenException>(() => SaveAsync(scene.Recruiter, form));
        await SaveAsync(scene.Hiring.Hr, form);
        await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(scene.Hiring.Hr, form)); // One per position.
        Assert.Equal("Coding", Assert.Single((await scene.DetailAsync(await scene.ToInterviewAsync())).Rounds).RoundName);

        var shared = await app.ScalarAsync<int>("SELECT template_id FROM interview_template WHERE company_id IS NULL");
        var edit = await scene.AsAsync(scene.Hiring.Hr, s => s.GetRequiredService<InterviewSetupService>().GetTemplateAsync(shared));
        edit.TemplateName = "Mine now";
        await Assert.ThrowsAsync<ForbiddenException>(() => SaveAsync(scene.Hiring.Hr, edit));
    }

    [Fact]
    public async Task Interviewers_are_employees_of_the_company()
    {
        var scene = await AtsScene.CreateAsync(app);
        Task SaveAsync(InterviewerForm form) => scene.AsAsync(scene.Hiring.Hr, s => s.GetRequiredService<InterviewSetupService>().SaveInterviewerAsync(form));
        await Assert.ThrowsAsync<BusinessRuleException>(async () => await SaveAsync(new InterviewerForm { EmployeeId = await app.CreateEmployeeAsync("RAL"), TakesHr = true }));
        var employee = await app.CreateEmployeeAsync("RTL");
        await SaveAsync(new InterviewerForm { EmployeeId = employee, TakesHr = true });
        await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync(new InterviewerForm { EmployeeId = employee, TakesHr = true }));
        var rows = await scene.AsAsync(scene.Hiring.Hr, s => s.GetRequiredService<InterviewSetupService>().InterviewersAsync(new ListQuery { PageSize = 100 }));
        Assert.Contains(rows.Items, r => !r.HasLogin && r.Types == "HR");
    }
}