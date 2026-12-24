using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Applications;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Pages.Shared;
using RMS.Security;

namespace RMS.Pages;

/// <summary>The workspace of one application. Requesters and department heads may open it for their own requisitions; the services decide.</summary>
public sealed class ApplicationDetailsModel(ApplicationService applications, ApplicationFlowService flow, InterviewService interviews) : RmsPageModel
{
    public ApplicationDetail Detail { get; private set; } = null!;
    public List<Stage> Stages { get; private set; } = [];

    // Drawer forms
    public ScreeningForm Screening { get; private set; } = new();
    public ApplicationActionForm Move { get; private set; } = new();
    public ScheduleForm Schedule { get; private set; } = new();
    public RoundForm Round { get; private set; } = new();
    public InterviewStopForm Stop { get; private set; } = new();
    public ApplicationScope Scope { get; private set; } = new();
    public RoundRow ScheduleRound { get; private set; } = new();
    public List<InterviewerOption> Interviewers { get; private set; } = [];
    public List<BusyTime> Busy { get; private set; } = [];
    public List<SelectOption> RejectReasons { get; private set; } = [];
    public List<SelectOption> WithdrawReasons { get; private set; } = [];
    public List<SelectOption> Recruiters { get; private set; } = [];
    public bool OffersOverride { get; private set; }

    public sealed record ActionText(string Button, string Icon, string Help, string? Comment, bool IsRequired, string Done, string Kind = "primary");
    public static readonly IReadOnlyDictionary<string, ActionText> Texts = new Dictionary<string, ActionText>
    {
        [ApplicationAction.Start] = new("Start screening", "play", "Take the application into resume screening.", "Comments", false, "Screening started."),
        [ApplicationAction.ScreenResume] = new("Screen resume", "clipboard-check", "", null, false, ""),
        [ApplicationAction.InformationReceived] = new("Information received", "check", "Screening continues with what the candidate answered.", "What did the candidate answer?", true, "Back in resume screening."),
        [ApplicationAction.ScreenHr] = new("HR screening", "clipboard-check", "", null, false, ""),
        [ApplicationAction.Schedule] = new("Schedule interview", "calendar", "", null, false, ""),
        [ApplicationAction.Finalise] = new("Move to final selection", "badge-check", "Every mandatory round needs complete feedback.", "Comments", false, "Moved to final selection."),
        [ApplicationAction.Recommend] = new("Recommend", "badge-check", "HR confirms your recommendation or returns it to you.", "Why?", true, "Recommendation sent to HR."),
        [ApplicationAction.Decide] = new("Decide", "badge-check", "", "Comments", false, "Decision saved."),
        [ApplicationAction.Promote] = new("Select", "badge-check", "The backup candidate takes a vacancy that is free.", "Why now?", true, "Candidate selected."),
        [ApplicationAction.Resume] = new("Resume", "play", "The application continues where it stopped.", "Comments", false, "Application resumed."),
        [ApplicationAction.Hold] = new("Put on hold", "pause", "The application waits until somebody resumes it.", "Reason", true, "Put on hold."),
        [ApplicationAction.Reject] = new("Reject", "circle-x", "The application ends. An HR Manager or HR Head can reopen it while the job is open.", "Comments", false, "Application rejected.", "danger"),
        [ApplicationAction.Withdraw] = new("Withdraw", "undo-2", "Use this when the candidate does not want to continue.", "Comments", false, "Withdrawal recorded.", "danger"),
        [ApplicationAction.Reopen] = new("Reopen", "rotate-ccw", "The application continues at the stage where it ended.", "Reason", true, "Application reopened.")
    };

    public async Task OnGetAsync(int id, CancellationToken ct)
    {
        Detail = await applications.DetailAsync(id, ct);
        Stages = BuildStages(Detail);
    }

    // ---------------------------------------------------------------- moving on
    /// <summary>The form of an action. "to" comes from a card dropped on a board column, "act" from a button.</summary>
    public async Task<IActionResult> OnGetMoveFormAsync(int id, string? act, string? to, CancellationToken ct)
    {
        var action = to is null ? act ?? "" : await flow.ActionForDropAsync(id, to, ct);
        if (!Texts.ContainsKey(action)) throw new RecordNotFoundException();
        if (action == ApplicationAction.Schedule) return await OnGetScheduleFormAsync(id, null, 0, ct);
        Scope = await flow.PrepareAsync(id, action, ct);
        if (action is ApplicationAction.ScreenResume or ApplicationAction.ScreenHr)
        {
            Screening = await flow.ScreeningFormAsync(Scope, action == ApplicationAction.ScreenResume, ct);
            await LoadReasonsAsync(ct);
            return PagePartial("_ScreeningForm");
        }
        Move = new ApplicationActionForm { ApplicationId = id, RowVersion = Scope.RowVersion, Action = action };
        await LoadMoveAsync(id, action, ct);
        return PagePartial("_MoveForm");
    }

    public async Task<IActionResult> OnPostScreenAsync(int id, [Bind(Prefix = "Screening")] ScreeningForm form, CancellationToken ct)
    {
        form.ApplicationId = id;
        Screening = form;
        Scope = (await applications.DetailAsync(id, ct)).Scope;
        form.CanSeeCtc = Scope.CanSeeCtc;
        await LoadReasonsAsync(ct);
        return await SaveDrawerAsync("_ScreeningForm", async () => { await flow.ScreenAsync(form); return "Screening saved."; }, prefix: "Screening");
    }

    public async Task<IActionResult> OnPostMoveAsync(int id, [Bind(Prefix = "Move")] ApplicationActionForm form, CancellationToken ct)
    {
        form.ApplicationId = id;
        if (!Texts.TryGetValue(form.Action, out var text)) throw new RecordNotFoundException();
        if (!Request.IsAjax()) return await ActAsync(() => flow.ActAsync(form), text.Done, new { id });
        Move = form;
        await LoadMoveAsync(id, form.Action, ct);
        return await SaveDrawerAsync("_MoveForm", async () => { await flow.ActAsync(form); return text.Done; }, prefix: "Move");
    }

    private async Task LoadMoveAsync(int id, string action, CancellationToken ct)
    {
        Detail = await applications.DetailAsync(id, ct);
        Scope = Detail.Scope;
        OffersOverride = action == ApplicationAction.Finalise && Scope.CanOverride && (Detail.Rounds.Any(r => r.IsMandatory && !r.IsDone) || !Detail.Rounds.Any(r => r.IsDone));
        await LoadReasonsAsync(ct);
    }

    private async Task LoadReasonsAsync(CancellationToken ct)
    {
        RejectReasons = await flow.ReasonsAsync(Scope, ApplicationStatus.Rejected, ct);
        WithdrawReasons = await flow.ReasonsAsync(Scope, ApplicationStatus.Withdrawn, ct);
    }

    // ---------------------------------------------------------------- interviews
    public async Task<IActionResult> OnGetScheduleFormAsync(int id, int? roundId, int interviewId, CancellationToken ct)
    {
        (Scope, Schedule, ScheduleRound) = await interviews.GetScheduleAsync(id, roundId, interviewId, ct);
        await LoadScheduleAsync(ct);
        return PagePartial("_ScheduleForm");
    }

    public async Task<IActionResult> OnPostScheduleAsync(int id, [Bind(Prefix = "Schedule")] ScheduleForm form, CancellationToken ct)
    {
        form.ApplicationId = id;
        (Scope, _, ScheduleRound) = await interviews.GetScheduleAsync(id, form.RoundId, form.InterviewId, ct);
        Schedule = form;
        await LoadScheduleAsync(ct);
        return await SaveDrawerAsync("_ScheduleForm", async () => { await interviews.ScheduleAsync(form); return form.InterviewId == 0 ? "Interview scheduled. The panel is informed in RMS." : "Interview changed. The panel is informed in RMS."; }, prefix: "Schedule");
    }

    private async Task LoadScheduleAsync(CancellationToken ct)
    {
        Interviewers = await interviews.InterviewersAsync(Scope, ScheduleRound.RoundType, ct);
        if (Schedule.Date is { } day) Busy = await interviews.BusyAsync(Schedule.ApplicationId, day, ct);
    }

    public async Task<IActionResult> OnGetBusyAsync(int id, DateOnly? value, CancellationToken ct)
    {
        if (value is not { } day) return new EmptyResult();
        Busy = await interviews.BusyAsync(id, day, ct);
        Schedule = new ScheduleForm { Date = day };
        return PagePartial("_Busy");
    }

    public async Task<IActionResult> OnGetStopFormAsync(int id, int interviewId, string type, CancellationToken ct)
    {
        await LoadStopAsync(id, interviewId, ct);
        Stop = new InterviewStopForm { InterviewId = interviewId, Type = type };
        return PagePartial("_StopForm");
    }

    public async Task<IActionResult> OnPostStopAsync(int id, [Bind(Prefix = "Stop")] InterviewStopForm form, CancellationToken ct)
    {
        await LoadStopAsync(id, form.InterviewId, ct);
        Stop = form;
        return await SaveDrawerAsync("_StopForm", async () => { await interviews.StopAsync(id, form); return form.Type == "NoShow" ? "No-show recorded. The round can be scheduled again." : "Interview cancelled. The panel is informed in RMS."; }, prefix: "Stop");
    }

    private async Task LoadStopAsync(int id, int interviewId, CancellationToken ct) => (Scope, _, ScheduleRound) = await interviews.GetScheduleAsync(id, null, interviewId == 0 ? throw new RecordNotFoundException() : interviewId, ct);

    public async Task<IActionResult> OnGetRoundFormAsync(int id, CancellationToken ct)
    {
        Scope = (await applications.DetailAsync(id, ct)).Scope;
        return PagePartial("_RoundForm");
    }

    public Task<IActionResult> OnPostRoundAsync(int id, [Bind(Prefix = "Round")] RoundForm form)
    {
        form.ApplicationId = id;
        Round = form;
        return SaveDrawerAsync("_RoundForm", async () => { await interviews.AddRoundAsync(form); return "Round added."; }, prefix: "Round");
    }

    public Task<IActionResult> OnPostRemoveRoundAsync(int id, int roundId) => ActAsync(() => interviews.RemoveRoundAsync(id, roundId), "Round removed.", new { id });

    public async Task<IActionResult> OnGetInvitationAsync(int id, int interviewId, CancellationToken ct)
    {
        Detail = await applications.DetailAsync(id, ct);
        if (!Detail.Scope.CanWork) throw new ForbiddenException();
        var interview = Detail.Rounds.Select(r => r.Live).FirstOrDefault(i => i?.InterviewId == interviewId) ?? throw new RecordNotFoundException();
        return Partial("_Invitation", InterviewService.Invitation(interview, Detail.Scope.FullName, Detail.Scope.JobTitle, Current.Company!.CompanyName));
    }

    // ---------------------------------------------------------------- resume, recruiter, notes
    public async Task<IActionResult> OnGetPreviewAsync(int id, CancellationToken ct)
    {
        var resume = (await applications.DetailAsync(id, ct)).Candidate.Resume ?? throw new RecordNotFoundException();
        return Partial("_ResumePreview", new ResumePreviewModel(resume.IsPdf ? Url.Page(null, "Resume", new { id, inline = true }) : null, Url.Page(null, "Resume", new { id })!, resume.FileName,
            resume.IsPdf ? null : await applications.ResumeTextAsync(id, resume.ResumeId, ct)));
    }

    public async Task<IActionResult> OnGetResumeAsync(int id, bool inline, CancellationToken ct)
    {
        var (content, file) = await applications.OpenResumeAsync(id, null, ct);
        return Document(content, file, inline);
    }

    public async Task<IActionResult> OnGetAssignFormAsync(int id, CancellationToken ct)
    {
        Scope = (await applications.DetailAsync(id, ct)).Scope;
        Recruiters = await applications.RecruiterOptionsAsync(id, ct);
        return PagePartial("_AssignForm");
    }

    public async Task<IActionResult> OnPostAssignAsync(int id, [Bind(Prefix = "Form.UserId")] int? userId, CancellationToken ct)
    {
        Scope = (await applications.DetailAsync(id, ct)).Scope;
        Recruiters = await applications.RecruiterOptionsAsync(id, ct);
        return await SaveDrawerAsync("_AssignForm", async () => { await applications.AssignAsync(id, userId); return "Recruiter saved."; });
    }

    public Task<IActionResult> OnPostNoteAsync(int id, string? note) => ActAsync(() => applications.AddNoteAsync(id, note), "Note added.", new { id });

    // ---------------------------------------------------------------- progress
    private static List<Stage> BuildStages(ApplicationDetail d)
    {
        var status = d.Scope.Status;
        var at = Step(status is ApplicationStatus.OnHold or ApplicationStatus.Rejected or ApplicationStatus.Withdrawn ? d.Scope.PausedFrom ?? ApplicationStatus.Applied : status);
        var ended = ApplicationStatus.IsClosed(status);
        string[] names = ["Applied", "Screening", "Interviews", "Final selection", "Selected", "Joined"];
        return names.Select((name, i) => new Stage(name,
            i < at || (i == at && status is ApplicationStatus.Selected or ApplicationStatus.Joined) ? "done" : i > at ? "todo" : ended ? "stopped" : "current",
            i == 0 && at > 0 ? IndianTimeZone.FromUtc(d.AppliedOn).ToString("dd MMM yyyy") : i < at || (i == at && status == ApplicationStatus.Joined) ? "Completed" : i == at ? (ApplicationStatus.Display[d.Pipeline].Text is var text && text == name && status != ApplicationStatus.Selected ? "In progress" : text) : null)).ToList();
    }

    private static int Step(string status) => status switch
    {
        ApplicationStatus.Applied => 0, ApplicationStatus.ResumeScreening or ApplicationStatus.Clarification or ApplicationStatus.HrScreening => 1,
        ApplicationStatus.Interview => 2, ApplicationStatus.FinalSelection or ApplicationStatus.Backup => 3, ApplicationStatus.Joined => 5, _ => 4
    };
}