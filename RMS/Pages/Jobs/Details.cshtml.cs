using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Jobs;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Pages.Shared;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.JobsView, Permissions.JobsRecruit)]
public sealed class JobDetailsModel(JobService jobs) : RmsPageModel
{
    public JobDetail Detail { get; private set; } = new();
    public List<Stage> Stages { get; private set; } = [];
    public string NoteTitle { get; private set; } = "";
    public List<string> Notes { get; private set; } = [];

    public async Task OnGetAsync(int id, CancellationToken ct)
    {
        var d = Detail = await jobs.DetailAsync(id, ct);
        Stages = BuildStages(d);
        if (d.Status == JobStatus.Draft && d.CanManage)
            (NoteTitle, Notes) = d.Missing.Count > 0 ? ("Before this job can be opened", d.Missing) : ("Ready to open", ["Recruiters can start as soon as the job is open."]);
        else if (d.Status is JobStatus.OnHold or JobStatus.Closed && d.CanManage && d.Missing.Count > 0)
            (NoteTitle, Notes) = ("Before this job can be opened again", d.Missing);
        else if (d.Status == JobStatus.Open && d.Counts.Open == 0) (NoteTitle, Notes) = ("No vacancy is open", ["Offers have been accepted for every remaining vacancy."]);
        if (d.SalaryAboveBudget && d.CanManage) { if (Notes.Count == 0) NoteTitle = "Needs attention"; Notes = [.. Notes, "The salary range is above the approved budget. Edit the job to correct it."]; }
    }

    public async Task<IActionResult> OnGetFileAsync(int id, CancellationToken ct)
    {
        var (content, file) = await jobs.OpenFileAsync(id, ct);
        return File(content, file.ContentType, file.FileName);
    }

    private static ReasonDrawerModel Drawer(string to, string? reason = null) => to switch
    {
        JobStatus.OnHold => new("Status", "Hiring stops until you resume the job. Vacancies stay as they are.", "Put on hold", To: to, Reason: reason),
        JobStatus.Closed => new("Status", "Hiring for this job ends. Open vacancies stay on the requisition, and the job can be reopened.", "Close job", "danger", To: to, Reason: reason),
        JobStatus.Cancelled => new("Status", "The job ends for good. You can create a new one from the same requisition.", "Cancel job", "danger", To: to, Reason: reason),
        JobStatus.Open => new("Status", "Recruiters can work on this job again.", "Reopen job", To: to, Reason: reason),
        _ => throw new RecordNotFoundException()
    };

    public async Task<IActionResult> OnGetStatusFormAsync(int id, string to, CancellationToken ct)
    {
        if (!(await jobs.DetailAsync(id, ct)).CanManage) throw new ForbiddenException();
        return Partial("_ReasonForm", Drawer(to));
    }

    public async Task<IActionResult> OnPostStatusAsync(int id, [Bind(Prefix = "Form")] JobStatusForm form)
    {
        form.JobId = id;
        var done = $"The job is now {(JobStatus.Display.TryGetValue(form.To, out var display) ? display.Text.ToLowerInvariant() : "changed")}.";
        if (!Request.IsAjax()) return await ActAsync(() => jobs.ChangeStatusAsync(form), done, new { id });
        if (ModelState.IsValid)
        {
            try { await jobs.ChangeStatusAsync(form); Toast(done); return new JsonResult(new { redirect = (string?)null }); }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        var result = Partial("_ReasonForm", Drawer(form.To, form.Reason));
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    private static List<Stage> BuildStages(JobDetail d)
    {
        static string Day(DateTime? utc) => utc is { } value ? IndianTimeZone.FromUtc(value).ToString("dd MMM yyyy") : "";
        var ended = d.Status is JobStatus.Closed or JobStatus.Cancelled;
        return
        [
            new("Created", "done", Day(d.CreatedOn)),
            d.OpenedOn is not null ? new("Opened", "done", Day(d.OpenedOn)) : new("Opened", d.Status == JobStatus.Cancelled ? "stopped" : "current", d.Status == JobStatus.Cancelled ? "Never opened" : "Draft"),
            new("Hiring", d.Status switch { JobStatus.Open or JobStatus.OnHold => "current", JobStatus.Closed => "done", JobStatus.Cancelled => "stopped", _ => "todo" },
                d.Status == JobStatus.OnHold ? "On hold" : d.OpenedOn is null ? null : $"{d.Counts.Filled} of {d.Counts.Approved} joined"),
            new(d.Status == JobStatus.Cancelled ? "Cancelled" : "Closed", !ended ? "todo" : d.Status == JobStatus.Closed ? "done" : "stopped", ended ? Day(d.ClosedOn) : null)
        ];
    }
}
