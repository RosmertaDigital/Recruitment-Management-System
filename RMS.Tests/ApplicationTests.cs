using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;
using A = RMS.Libraries.Applications.ApplicationAction;
using S = RMS.Libraries.Applications.ApplicationStatus;

namespace RMS.Tests;

public sealed class ApplicationTests(RmsApp app) : IClassFixture<RmsApp>
{
    // ---------------------------------------------------------------- rules
    [Theory]
    [InlineData(S.Applied, S.ResumeScreening, false, A.Start)]
    [InlineData(S.ResumeScreening, S.HrScreening, false, A.ScreenResume)]
    [InlineData(S.HrScreening, S.Shortlisted, false, A.ScreenHr)]
    [InlineData(S.Shortlisted, S.InterviewScheduled, false, A.Schedule)]
    [InlineData(S.FeedbackPending, S.FinalSelection, false, A.Finalise)]
    [InlineData(S.FinalSelection, S.Selected, false, A.Recommend)]
    [InlineData(S.FinalSelection, S.Selected, true, A.Decide)]
    [InlineData(S.Backup, S.Selected, false, A.Promote)]
    [InlineData(S.Interview, S.OnHold, false, A.Hold)]
    [InlineData(S.Applied, S.Selected, false, null)]
    [InlineData(S.Applied, S.FinalSelection, false, null)]
    [InlineData(S.HrScreening, S.Selected, false, null)]
    [InlineData(S.InterviewScheduled, S.InterviewInProgress, false, null)]
    [InlineData(S.Shortlisted, S.Selected, false, null)]
    [InlineData(S.Selected, S.Applied, false, null)]
    [InlineData(S.Rejected, S.OnHold, false, null)]
    public void A_dropped_card_means_one_action_or_nothing(string from, string to, bool recommended, string? action) => Assert.Equal(action, ApplicationRules.ActionForDrop(from, to, recommended));

    [Fact]
    public void Every_stage_has_a_name_and_closed_stages_only_reopen()
    {
        Assert.All(S.Pipeline.Concat(S.Board), s => Assert.True(S.Display.ContainsKey(s)));
        foreach (var closed in new[] { S.Rejected, S.Withdrawn })
            Assert.Equal([A.Reopen], new[] { A.Start, A.ScreenResume, A.ScreenHr, A.Schedule, A.Finalise, A.Recommend, A.Decide, A.Promote, A.Hold, A.Resume, A.Reject, A.Withdraw, A.Reopen }.Where(a => ApplicationRules.Can(closed, a)));
    }

    // ---------------------------------------------------------------- the whole way
    [Fact]
    public async Task From_application_to_selection()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ToFinalSelectionAsync();
        await scene.ActAsync(id, A.Recommend, scene.Hiring.Requester.User, "Best fit", recommendation: S.Selected);
        Assert.Equal(S.FinalSelection, await scene.StatusAsync(id)); // HR has the last word.
        Assert.Equal(1, await scene.Hiring.NotificationsAsync(scene.Hiring.Hr, "Selection to confirm"));
        await scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Confirm");
        Assert.Equal(S.Selected, await scene.StatusAsync(id));

        var d = await scene.DetailAsync(id);
        Assert.Equal(("Confirmed", 2), (Assert.Single(d.Selections).Status, d.Rounds.Count(r => r.IsDone)));
        Assert.Contains(d.Timeline, e => e.Title == "Selection confirmed");
        Assert.True(await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE entity_type = 'Application' AND entity_name LIKE '%' || @FullName", new { d.Scope.FullName }) >= 6);
    }

    [Fact]
    public async Task Screening_outcomes_lead_to_their_stage()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScreenAsync(id, "Resume")); // Not started yet.
        await scene.ActAsync(id, A.Start);
        await scene.ScreenAsync(id, "Resume", "Clarification");
        Assert.Equal(S.Clarification, await scene.StatusAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.InformationReceived));
        await scene.ActAsync(id, A.InformationReceived, comments: "Notice is 30 days");
        await scene.ScreenAsync(id, "Resume");
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScreenAsync(id, "HR", "NotInterested", reason: "SKILLS")); // A rejection reason is not a withdrawal reason.
        await scene.ScreenAsync(id, "HR", "NotInterested", reason: "PAY");
        Assert.Equal(S.Withdrawn, await scene.StatusAsync(id));
    }

    [Fact]
    public async Task Screening_updates_the_notice_period_the_candidate_told()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ToInterviewAsync();
        var d = await scene.DetailAsync(id);
        Assert.Equal(15, d.Candidate.NoticeDays);
        Assert.Equal(1_000_000, d.Candidate.ExpectedCtc);
        Assert.Equal(["Technical interview", "Managerial interview", "HR interview"], d.Rounds.Select(r => r.RoundName));
    }

    [Fact]
    public async Task Interviews_need_consent()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync(consent: false);
        await scene.ActAsync(id, A.Start);
        await scene.ScreenAsync(id, "Resume");
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ScreenAsync(id, "HR"));
        Assert.Contains("consent", error.Message);
        Assert.Equal(S.HrScreening, await scene.StatusAsync(id));
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM application_screening WHERE application_id = @id", new { id })); // Nothing half saved.
    }

    [Fact]
    public async Task Reject_hold_resume_and_reopen()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        await scene.ActAsync(id, A.Start);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Hold));
        await scene.ActAsync(id, A.Hold, comments: "Budget check");
        await scene.ActAsync(id, A.Resume);
        Assert.Equal(S.ResumeScreening, await scene.StatusAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Reject));
        await scene.ActAsync(id, A.Reject, reason: "SKILLS");
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(id, A.Reopen, comments: "Again"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Reopen, scene.Hiring.Hr));
        await scene.ActAsync(id, A.Reopen, scene.Hiring.Hr, "Rejected by mistake");
        Assert.Equal(S.ResumeScreening, await scene.StatusAsync(id));
        await scene.ActAsync(id, A.Reject, reason: "SKILLS");
        await scene.Hiring.MoveJobAsync(scene.JobId, "Closed", "Done");
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Reopen, scene.Hiring.Hr, "Too late"));
    }

    [Fact]
    public async Task An_action_on_an_old_page_is_refused()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        await scene.ActAsync(id, A.Start, version: 1);
        await Assert.ThrowsAsync<StaleRecordException>(() => scene.ActAsync(id, A.Hold, comments: "x", version: 1));
    }

    [Fact]
    public async Task Moving_forward_needs_an_open_job_but_stopping_does_not()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        await scene.Hiring.MoveJobAsync(scene.JobId, "OnHold", "Wait");
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Start));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ApplyAsync());
        await scene.ActAsync(id, A.Withdraw, reason: "PERSONAL");
        Assert.Equal(S.Withdrawn, await scene.StatusAsync(id));
    }

    // ---------------------------------------------------------------- applying
    [Fact]
    public async Task One_application_per_job_and_a_wait_after_a_rejection()
    {
        var scene = await AtsScene.CreateAsync(app);
        var candidate = await scene.CandidateAsync();
        var id = await scene.ApplyAsync(candidate);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ApplyAsync(candidate));
        await scene.ActAsync(id, A.Reject, reason: "SKILLS");

        var job = await scene.Hiring.JobAsync(await scene.Hiring.ApprovedAsync(), scene.Recruiter);
        await scene.Hiring.MoveJobAsync(job, "Open");
        Assert.Contains("rejected recently", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ApplyAsync(candidate, jobId: job, earlyReason: "Please"))).Message);
        Assert.Equal("EarlyReason", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ApplyAsync(candidate, by: scene.Hiring.Hr, jobId: job))).Field);
        var early = await scene.ApplyAsync(candidate, by: scene.Hiring.Hr, jobId: job, earlyReason: "Different role");
        Assert.Contains((await scene.DetailAsync(early)).Timeline, e => e.Title == "Early reapplication allowed");

        await app.ExecuteAsync("UPDATE application SET status_on = now() - interval '7 months' WHERE application_id = @id", new { id });
        job = await scene.Hiring.JobAsync(await scene.Hiring.ApprovedAsync(), scene.Recruiter);
        await scene.Hiring.MoveJobAsync(job, "Open");
        await scene.ApplyAsync(candidate, jobId: job);
    }

    [Fact]
    public async Task A_recruiter_reaches_only_assigned_jobs()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        var other = await app.CreateUserAsync("RECRUITER", "RTL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => scene.DetailAsync(id, other));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => scene.ActAsync(id, A.Start, other));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ApplyAsync(by: other));
        Assert.Equal(0, (await scene.AsAsync(other, s => s.GetRequiredService<ApplicationService>().ListAsync(new ApplicationQuery { Stage = "All" }))).Total);
        Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsync(other)).StatusAsync($"/Applications/Details/{id}"));
        Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsync(other)).StatusAsync($"/Applications/Details/{id}?handler=Resume"));
    }

    [Fact]
    public async Task Another_company_cannot_reach_an_application()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        var stranger = await app.CreateUserAsync("HR_HEAD", "RAL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(stranger, "RAL", s => s.GetRequiredService<ApplicationService>().DetailAsync(id)));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(stranger, "RAL", s => s.GetRequiredService<ApplicationFlowService>().ActAsync(new ApplicationActionForm { ApplicationId = id, RowVersion = 1, Action = A.Start })));
        var client = await app.SignInAsync(stranger);
        foreach (var url in new[] { "", "?handler=MoveForm&act=Start", "?handler=MoveForm&to=ResumeScreening", "?handler=Preview", "?handler=RoundForm", "?handler=AssignForm" })
            Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync($"/Applications/Details/{id}{url}"));
    }

    [Fact]
    public async Task The_hiring_manager_reads_and_recommends_but_does_not_screen()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        var manager = scene.Hiring.Requester.User;
        var d = await scene.DetailAsync(id, manager);
        Assert.Null(d.Candidate.ExpectedCtc);
        Assert.Null(d.Candidate.Mobile);
        Assert.Empty(d.Actions);
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(id, A.Start, manager));
        Assert.Equal(1, (await scene.AsAsync(manager, s => s.GetRequiredService<ApplicationService>().ListAsync(new ApplicationQuery { JobId = scene.JobId }))).Total);
    }

    // ---------------------------------------------------------------- selection
    [Fact]
    public async Task Hr_can_return_a_recommendation_and_only_the_manager_recommends()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ToFinalSelectionAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(id, A.Recommend, scene.Hiring.Hr, "Yes", recommendation: S.Selected));
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Confirm"));
        await scene.ActAsync(id, A.Recommend, scene.Hiring.Head.User, "Good", recommendation: S.Selected);
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(id, A.Decide, decision: "Confirm")); // A recruiter
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Return"));
        await scene.ActAsync(id, A.Decide, scene.Hiring.Hr, "Compare with the others", decision: "Return");
        Assert.Equal(S.FinalSelection, await scene.StatusAsync(id));
        await scene.ActAsync(id, A.Recommend, scene.Hiring.Requester.User, "Not this time", recommendation: S.Rejected);
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Confirm")); // The reason is missing.
        await scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Confirm", reason: "TEAMFIT");
        Assert.Equal(S.Rejected, await scene.StatusAsync(id));
    }

    [Fact]
    public async Task Not_more_people_are_selected_than_vacancies_and_a_backup_can_follow()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (first, second) = (await scene.ToFinalSelectionAsync(), await scene.ToFinalSelectionAsync());
        foreach (var id in new[] { first, second }) await scene.ActAsync(id, A.Recommend, scene.Hiring.Requester.User, "Good", recommendation: S.Selected);
        await scene.ActAsync(first, A.Decide, scene.Hiring.Hr, decision: "Confirm");
        Assert.Contains("vacancy", (await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(second, A.Decide, scene.Hiring.Hr, decision: "Confirm"))).Message);
        await scene.ActAsync(second, A.Decide, scene.Hiring.Hr, "Keep in reserve", decision: "Return");
        await scene.ActAsync(second, A.Recommend, scene.Hiring.Requester.User, "Second choice", recommendation: S.Backup);
        await scene.ActAsync(second, A.Decide, scene.Hiring.Hr, decision: "Confirm");
        await Assert.ThrowsAsync<BusinessRuleException>(() => scene.ActAsync(second, A.Promote, scene.Hiring.Hr, "First declined"));
        await Assert.ThrowsAsync<ForbiddenException>(() => scene.ActAsync(first, A.Reject, reason: "BUDGET")); // After selection a recruiter cannot reject.
        await scene.ActAsync(first, A.Withdraw, reason: "OTHEROFFER");
        await scene.ActAsync(second, A.Promote, scene.Hiring.Hr, "First declined");
        Assert.Equal(S.Selected, await scene.StatusAsync(second));
    }

    [Fact]
    public async Task Two_confirmations_at_once_fill_one_vacancy_once()
    {
        var scene = await AtsScene.CreateAsync(app);
        var ids = new[] { await scene.ToFinalSelectionAsync(), await scene.ToFinalSelectionAsync() };
        foreach (var id in ids) await scene.ActAsync(id, A.Recommend, scene.Hiring.Requester.User, "Good", recommendation: S.Selected);
        var results = await scene.RaceAsync("application", [.. ids.Select(id => (Func<Task>)(() => scene.ActAsync(id, A.Decide, scene.Hiring.Hr, decision: "Confirm")))]);
        Assert.Single(results, r => r);
    }

    // ---------------------------------------------------------------- lists, board, comparison
    [Fact]
    public async Task Table_board_and_filters_agree()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (applied, interview) = (await scene.ApplyAsync(), await scene.ToInterviewAsync());
        var (_, interviewer) = await scene.InterviewerAsync();
        await scene.ScheduleAsync(interview, 0, interviewer);
        var closed = await scene.ApplyAsync();
        await scene.ActAsync(closed, A.Reject, reason: "SKILLS");

        async Task<int[]> ListAsync(ApplicationQuery q) { q.JobId = scene.JobId; return (await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<ApplicationService>().ListAsync(q))).Items.Select(i => i.ApplicationId).Order().ToArray(); }
        async Task ExpectAsync(int[] expected, ApplicationQuery q) => Assert.Equal(expected, await ListAsync(q));
        await ExpectAsync([applied, interview], new());
        await ExpectAsync([applied, interview, closed], new() { Stage = "All" });
        await ExpectAsync([interview], new() { Stage = S.InterviewScheduled });
        await ExpectAsync([interview], new() { InterviewState = "Upcoming" });
        await ExpectAsync([], new() { InterviewState = "Feedback" });
        await ExpectAsync([], new() { InterviewState = "Completed" });
        await ExpectAsync([], new() { InterviewState = "NoShow" });
        await ExpectAsync([applied, interview], new() { RecruiterId = scene.Recruiter.UserId, MinExperience = 1, MaxExperience = 9, MaxNotice = 60, MinCtc = 1, Skill = "c#", SourceId = await scene.SourceAsync(), Requisition = "RTL", AppliedFrom = HiringScene.Today, AppliedTo = HiringScene.Today });
        await ExpectAsync([], new() { Overdue = true });
        await app.ExecuteAsync("UPDATE application SET status_on = now() - interval '5 days' WHERE application_id = @applied", new { applied });
        await ExpectAsync([applied], new() { Overdue = true });
        foreach (var sort in new[] { "newest", "name", "job", "applied", "stage", "experience", "rating" }) Assert.Equal(2, (await ListAsync(new() { Sort = sort, Desc = true })).Length);

        var board = await scene.AsAsync(scene.Recruiter, s => s.GetRequiredService<ApplicationService>().BoardAsync(new ApplicationQuery { JobId = scene.JobId }));
        Assert.Equal(interview, Assert.Single(board.Single(c => c.Stage == S.InterviewScheduled).Cards).ApplicationId);
        Assert.Equal(2, board.Sum(c => c.Total));
    }

    [Fact]
    public async Task Dropping_a_card_opens_a_form_and_changes_nothing()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        var client = await app.SignInAsync(scene.Recruiter);
        Assert.Contains("Start screening", await client.TextAsync($"/Applications/Details/{id}?handler=MoveForm&to=ResumeScreening"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await client.StatusAsync($"/Applications/Details/{id}?handler=MoveForm&to=Selected"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await client.StatusAsync($"/Applications/Details/{id}?handler=MoveForm&to=Nonsense"));
        Assert.Equal(S.Applied, await scene.StatusAsync(id));
    }

    [Fact]
    public async Task Compare_needs_two_candidates_of_one_job()
    {
        var scene = await AtsScene.CreateAsync(app);
        var (a, b) = (await scene.ToFinalSelectionAsync(rating: 5), await scene.ToFinalSelectionAsync(rating: 3));
        Task<List<ComparedCandidate>> CompareAsync(params int[] ids) => scene.AsAsync(scene.Hiring.Hr, s => s.GetRequiredService<ApplicationService>().CompareAsync(ids));
        var result = await CompareAsync(a, b);
        Assert.Equal([5m, 3m], result.Select(r => r.AverageRating!.Value));
        Assert.Equal(6, result[0].Ratings.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => CompareAsync(a, a));
        var other = await AtsScene.CreateAsync(app);
        var c = await other.ApplyAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => CompareAsync(a, c));
        Assert.Contains("Average rating", await (await app.SignInAsync(scene.Hiring.Hr)).TextAsync($"/Applications/Compare?ids={a}&ids={b}"));
    }

    [Fact]
    public async Task The_overview_counts_what_the_user_can_open()
    {
        var scene = await AtsScene.CreateAsync(app);
        await scene.ApplyAsync();
        var id = await scene.ToInterviewAsync();
        await scene.ActAsync(id, A.Reject, reason: "SKILLS");
        await scene.AsAsync(scene.Recruiter, async s =>
        {
            var service = s.GetRequiredService<RecruitmentDashboardService>();
            var c = await service.CountsAsync();
            Assert.Equal((1, 1, 0), (c.ActiveCandidates, c.NewApplications, c.Screening));
            Assert.Equal([2, 1, 1, 1, 0, 0, 0], (await service.FunnelAsync()).Select(f => f.Count));
            Assert.Empty(await service.WorkloadAsync());
        });
        var load = await scene.AsAsync(scene.Hiring.Hr, s => s.GetRequiredService<RecruitmentDashboardService>().WorkloadAsync());
        Assert.Equal((1, 1), load.Where(l => l.UserId == scene.Recruiter.UserId).Select(l => (l.OpenJobs, l.Active)).Single());
    }

    [Fact]
    public async Task Notes_and_reassignment()
    {
        var scene = await AtsScene.CreateAsync(app);
        var id = await scene.ApplyAsync();
        Task RunAsync(TestUser user, Func<ApplicationService, Task> action) => scene.AsAsync(user, s => action(s.GetRequiredService<ApplicationService>()));
        await RunAsync(scene.Hiring.Requester.User, s => s.AddNoteAsync(id, "Please hurry"));
        Assert.Contains((await scene.DetailAsync(id)).Timeline, e => e.Detail == "Please hurry");
        await Assert.ThrowsAsync<BusinessRuleException>(() => RunAsync(scene.Recruiter, s => s.AddNoteAsync(id, " ")));
        await Assert.ThrowsAsync<ForbiddenException>(() => RunAsync(scene.Hiring.Requester.User, s => s.AssignAsync(id, scene.Recruiter.UserId)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => RunAsync(scene.Recruiter, s => s.AssignAsync(id, scene.Hiring.Management.UserId))); // Not a recruiter of this job.
    }
}