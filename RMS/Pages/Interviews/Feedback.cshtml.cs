using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;
using RMS.Pages.Shared;

namespace RMS.Pages;

/// <summary>For the panel of the interview only; the service answers "not found" to everybody else.</summary>
public sealed class InterviewFeedbackModel(InterviewService interviews) : RmsPageModel
{
    [BindProperty] public FeedbackForm Form { get; set; } = new();
    public FeedbackPage Data { get; private set; } = null!;

    public async Task OnGetAsync(int id, CancellationToken ct) => Data = await interviews.FeedbackPageAsync(id, ct);

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
    {
        Form.InterviewId = id;
        if (ModelState.IsValid)
        {
            try
            {
                await interviews.SubmitAsync(Form);
                Toast("Feedback submitted. It cannot be changed any more.");
                return RedirectToPage(new { id });
            }
            catch (IncompleteException ex) { foreach (var (field, message) in ex.Missing) ModelState.AddModelError("Form." + field, message); }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        Data = await interviews.FeedbackPageAsync(id, ct);
        return Page();
    }

    public async Task<IActionResult> OnGetPreviewAsync(int id, CancellationToken ct)
    {
        var (content, file, text) = await interviews.OpenResumeAsync(id, true, ct);
        await content.DisposeAsync();
        var isPdf = file.ContentType == "application/pdf";
        return Partial("_ResumePreview", new ResumePreviewModel(isPdf ? Url.Page(null, "Resume", new { id, inline = true }) : null, Url.Page(null, "Resume", new { id })!, file.FileName, isPdf ? null : text));
    }

    public async Task<IActionResult> OnGetResumeAsync(int id, bool inline, CancellationToken ct)
    {
        var (content, file, _) = await interviews.OpenResumeAsync(id, false, ct);
        return Document(content, file, inline);
    }
}