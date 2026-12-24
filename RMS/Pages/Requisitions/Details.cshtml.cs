using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using RMS.Libraries.Approvals;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;
using RMS.Pages.Shared;

namespace RMS.Pages;

/// <summary>
/// One requisition. Approvers may open it without any requisition permission, so access is decided by
/// the service for this record and not by an attribute.
/// </summary>
public sealed class RequisitionDetailsModel(RequisitionService requisitions, RequisitionAmendmentService amendments, ApprovalService approvals, OrganizationMasterService masters) : RmsPageModel
{
    private readonly Dictionary<string, List<SelectOption>> _options = [];

    public RequisitionDetail Detail { get; private set; } = new();
    public DecisionForm Decision { get; private set; } = new();
    public AmendmentForm Amendment { get; private set; } = new();
    public List<Stage> Stages { get; private set; } = [];
    public (string Title, string Text) NextStep { get; private set; }
    public bool CanWorkOnAmendment => amendments.CanWorkOn(Detail);

    public int? DaysAfter => Detail.FirstSubmittedOn is { } raised
        ? RequisitionRules.DaysAfterLastWorkingDate(Detail.HiringType, Detail.LastWorkingDate, DateOnly.FromDateTime(IndianTimeZone.FromUtc(raised))) : null;
    public string Experience => FormatExperience(Detail.MinExperience, Detail.MaxExperience);
    public static string FormatExperience(decimal? min, decimal? max) => min is null ? "Not set" : max is null ? $"{Money.Plain(min)} years or more" : $"{Money.Plain(min)} to {Money.Plain(max)} years";

    public IEnumerable<SelectListItem> Options(string slug) => _options[slug].Select(o => new SelectListItem(o.IsActive ? o.Name : $"{o.Name} (inactive)", o.Id.ToString()));

    public Task OnGetAsync(int id, CancellationToken ct) => LoadAsync(id, ct);

    private async Task LoadAsync(int id, CancellationToken ct)
    {
        Detail = await requisitions.DetailAsync(id, ct);
        (Stages, NextStep) = (BuildStages(Detail), Describe(Detail));
    }

    public async Task<IActionResult> OnGetFileAsync(int id, CancellationToken ct)
    {
        var (content, file) = await requisitions.OpenFileAsync(id, ct);
        return File(content, file.ContentType, file.FileName); // Always a download, never shown inside the site.
    }

    public async Task<IActionResult> OnPostDecideAsync(int id, ApprovalDecision decision, [Bind(Prefix = "Decision")] DecisionForm form, CancellationToken ct)
    {
        try
        {
            await approvals.DecideAsync(form.TaskId, decision, form.Comments);
            Toast(decision switch { ApprovalDecision.Approve => "Approved.", ApprovalDecision.Reject => "Rejected.", _ => "Sent back for clarification." });
            return RedirectToPage(new { id });
        }
        catch (BusinessRuleException ex) when (ex.Field is not null) { AddError(ex, "Decision"); }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); return RedirectToPage(new { id }); }
        Decision = form;
        await LoadAsync(id, ct);
        return Page();
    }

    // ---------------------------------------------------------------- close, reopen and cancel
    private ReasonDrawerModel ReasonDrawer(string what, string? reason = null, int? vacancies = null) => what switch
    {
        "Close" => new("Close", "Closed vacancies are no longer hired for. When none is left, the requisition and its job close. You can reopen them later.", "Close vacancies", "danger", Detail.Counts.Open, null, reason, vacancies),
        "Reopen" => new("Reopen", "Reopened vacancies can be hired for again. The job must be reopened separately.", "Reopen vacancies", "primary", Detail.Counts.Closed, null, reason, vacancies),
        "Cancel" => new("Cancel", Detail.JobId is null ? "The request ends here and cannot be used again." : $"The request and job {Detail.JobNo} end here and cannot be used again.", "Cancel requisition", "danger", null, null, reason),
        _ => throw new RecordNotFoundException()
    };

    public async Task<IActionResult> OnGetReasonFormAsync(int id, string what, CancellationToken ct)
    {
        Detail = await requisitions.DetailAsync(id, ct);
        return Partial("_ReasonForm", ReasonDrawer(what));
    }

    public Task<IActionResult> OnPostCloseAsync(int id, [Bind(Prefix = "Form")] VacancyChangeForm form, CancellationToken ct) =>
        SaveReasonAsync(id, "Close", form.Reason, form.Vacancies, async () => { form.RequisitionId = id; await requisitions.CloseAsync(form); return "Vacancies closed."; }, ct);

    public Task<IActionResult> OnPostReopenAsync(int id, [Bind(Prefix = "Form")] VacancyChangeForm form, CancellationToken ct) =>
        SaveReasonAsync(id, "Reopen", form.Reason, form.Vacancies, async () => { form.RequisitionId = id; await requisitions.ReopenAsync(form); return "Vacancies reopened."; }, ct);

    public Task<IActionResult> OnPostCancelAsync(int id, [Bind(Prefix = "Form")] ReasonForm form, CancellationToken ct) =>
        SaveReasonAsync(id, "Cancel", form.Reason, null, async () => { form.Id = id; await requisitions.CancelAsync(form); return "Requisition cancelled."; }, ct);

    private async Task<IActionResult> SaveReasonAsync(int id, string what, string? reason, int? vacancies, Func<Task<string>> save, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try { Toast(await save()); return new JsonResult(new { redirect = (string?)null }); }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        Detail = await requisitions.DetailAsync(id, ct);
        var result = Partial("_ReasonForm", ReasonDrawer(what, reason, vacancies));
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    // ---------------------------------------------------------------- amendments
    public async Task<IActionResult> OnGetAmendFormAsync(int id, CancellationToken ct)
    {
        Amendment = await amendments.GetFormAsync(id, ct);
        await LoadOptionsAsync(ct);
        return PagePartial("_AmendmentForm");
    }

    public async Task<IActionResult> OnPostAmendAsync(int id, [Bind(Prefix = "Amendment")] AmendmentForm form, CancellationToken ct)
    {
        (Amendment, form.RequisitionId) = (form, id);
        if (ModelState.IsValid)
        {
            try
            {
                await amendments.SubmitAsync(form);
                Toast("Amendment sent for approval.");
                return new JsonResult(new { redirect = (string?)null });
            }
            catch (BusinessRuleException ex) { AddError(ex, "Amendment"); }
        }
        Detail = await requisitions.DetailAsync(id, ct);
        (Amendment.IsReplacement, Amendment.CurrentVacancies) = (Detail.HiringType == HiringTypes.Replacement, Detail.Vacancies);
        await LoadOptionsAsync(ct);
        var result = PagePartial("_AmendmentForm");
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    public Task<IActionResult> OnPostWithdrawAsync(int id) => ActAsync(() => amendments.WithdrawAsync(id), "Amendment withdrawn.", new { id });

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        foreach (var (slug, currentId) in new (string, int?)[] { ("locations", Amendment.LocationId), ("employment-types", Amendment.EmploymentTypeId), ("grades", Amendment.GradeId) })
            _options[slug] = await masters.OptionsAsync(slug, currentId, ct);
    }

    // ---------------------------------------------------------------- what the reader needs to know first
    private static List<Stage> BuildStages(RequisitionDetail d)
    {
        static string Day(DateTime? utc) => utc is { } value ? IndianTimeZone.FromUtc(value).ToString("dd MMM yyyy") : "";
        var stopped = d.Status is RequisitionStatus.Rejected or RequisitionStatus.Cancelled;
        var approved = d.ApprovedOn is not null;
        var closed = d.Status == RequisitionStatus.Closed;
        return
        [
            d.FirstSubmittedOn is not null ? new("Raised", "done", Day(d.FirstSubmittedOn)) : new("Raised", stopped ? "stopped" : "current", stopped ? "Cancelled" : "Draft"),
            approved ? new("Approval", "done", Day(d.ApprovedOn))
                : d.Status switch
                {
                    RequisitionStatus.Pending => new("Approval", "current", "Pending"),
                    RequisitionStatus.Clarification => new("Approval", "current", "Sent back"),
                    RequisitionStatus.Rejected => new("Approval", "stopped", "Rejected"),
                    RequisitionStatus.Cancelled when d.FirstSubmittedOn is not null => new("Approval", "stopped", "Cancelled"),
                    _ => new("Approval", "todo")
                },
            d.JobId is not null ? new("Job", "done", d.JobNo) : new("Job", !approved ? "todo" : stopped || closed ? "stopped" : "current", !approved ? null : stopped || closed ? "Not created" : "To be created"),
            new("Hiring", closed ? "done" : approved && stopped ? "stopped" : d.JobStatus is "Open" or "OnHold" ? "current" : "todo",
                approved && stopped ? "Cancelled" : d.Counts.Approved > 0 ? $"{d.Counts.Filled} of {d.Counts.Approved} joined" : null),
            new("Closed", closed ? "done" : "todo", closed ? "All vacancies settled" : null)
        ];
    }

    private static (string, string) Describe(RequisitionDetail d)
    {
        if (d.LiveAmendment is { } a)
            return a.Status == "Pending" ? ("Amendment waiting for approval", $"Next to decide: {a.Rounds.FirstOrDefault()?.PendingWith}. Hiring continues with the approved values.")
                : ("Amendment sent back", "Read the comments below, then edit and resubmit it, or withdraw it.");
        return d.Status switch
        {
            RequisitionStatus.Draft => d.Missing.Count > 0 ? ("Complete these details, then submit", "Nobody else has been asked to do anything yet.") : ("Ready to submit", "Submitting gives it a number and tells the first approver."),
            RequisitionStatus.Pending => ("Waiting for approval", $"Next to decide: {d.Rounds.FirstOrDefault()?.PendingWith}."),
            RequisitionStatus.Clarification => ("Sent back for clarification", $"{d.RequesterName} or HR answers the comments and resubmits it. Approval then starts again from the first step."),
            RequisitionStatus.Rejected => ("Rejected", "This request has ended. Raise a new requisition if the need changes."),
            RequisitionStatus.Cancelled => ("Cancelled", "This request has ended."),
            RequisitionStatus.Closed => ("Closed", "Every vacancy is filled or closed."),
            _ when d.JobId is null => ("Create the job", "HR creates the job and assigns recruiters. Hiring starts when the job is opened."),
            _ => d.JobStatus switch
            {
                "Draft" => ("Open the job", $"HR completes and opens {d.JobNo}."),
                "OnHold" => ("Hiring is on hold", $"HR resumes {d.JobNo} when hiring can continue."),
                "Closed" => ("The job is closed", $"{d.Counts.Open} vacancies are still open. HR reopens {d.JobNo}, or closes what is no longer needed."),
                _ => ("Hiring", $"Recruiters are working on {d.JobNo}. {d.Counts.Open} of {d.Counts.Approved} vacancies are open.")
            }
        };
    }
}
