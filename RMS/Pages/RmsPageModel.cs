using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using RMS.Libraries.Approvals;
using RMS.Libraries.Files;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Pages.Shared;

namespace RMS.Pages;

/// <summary>Base of every page. Keeps page models down to reading the request and choosing a response.</summary>
public abstract class RmsPageModel : PageModel
{
    public CurrentUser Current => field ??= HttpContext.RequestServices.GetRequiredService<CurrentUser>();

    /// <summary>Message shown on the next page that renders. Kind: success or error.</summary>
    public void Toast(string message, string kind = "success")
    {
        TempData["ToastMessage"] = message;
        TempData["ToastKind"] = kind;
    }

    /// <summary>Renders a partial with this page as its model, so drawer forms bind like ordinary page forms.</summary>
    protected PartialViewResult PagePartial(string name) => new()
    {
        ViewName = name,
        ViewData = new ViewDataDictionary(MetadataProvider, ModelState) { Model = this }
    };

    /// <summary>
    /// Saves a drawer form. Validation problems return the form again with messages; success tells the
    /// browser to reload, or to go to a page.
    /// </summary>
    protected async Task<IActionResult> SaveDrawerAsync(string partial, Func<Task<string>> save, Func<string?>? redirect = null, string prefix = "Form")
    {
        if (ModelState.IsValid)
        {
            try
            {
                Toast(await save());
                return new JsonResult(new { redirect = redirect?.Invoke() });
            }
            catch (BusinessRuleException ex) { AddError(ex, prefix); }
        }
        var result = PagePartial(partial);
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    protected static UploadedFile? ToUpload(IFormFile? file) => file is null ? null : new UploadedFile(file.FileName, file.Length, file.OpenReadStream);

    /// <summary>
    /// Sends a stored document. Inline is only for a photo, or a PDF shown in a frame on our own pages; every
    /// other response of the site refuses to be framed.
    /// </summary>
    protected FileStreamResult Document(Stream content, StoredFile file, bool inline)
    {
        if (inline && file.ContentType is "image/jpeg" or "image/png") return File(content, file.ContentType);
        if (!inline || file.ContentType != "application/pdf") return File(content, file.ContentType, file.FileName);
        Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'self'";
        return File(content, file.ContentType);
    }

    /// <summary>The preview drawer of a stored file. address makes the link to it, inline or as a download.</summary>
    protected PartialViewResult FilePreview(string fileName, bool isImage, Func<bool, string?> address) => Partial("_FilePreview", new FilePreviewModel(address(true)!, address(false)!, fileName, isImage));

    /// <summary>The buttons of _DecisionPanel. A missing comment is told as a message, because nothing typed is lost with it.</summary>
    protected Task<IActionResult> DecideAsync(ApprovalService approvals, int id, ApprovalDecision decision, DecisionForm form) =>
        ActAsync(() => approvals.DecideAsync(form.TaskId, decision, form.Comments), decision switch { ApprovalDecision.Approve => "Approved.", ApprovalDecision.Reject => "Rejected.", _ => "Sent back." }, new { id });

    protected static List<UploadedFile> ToUploads(IEnumerable<IFormFile>? files) => (files ?? []).Select(f => ToUpload(f)!).ToList();

    protected void AddError(BusinessRuleException ex, string prefix = "Form") =>
        ModelState.AddModelError(ex.Field is null ? "" : $"{prefix}.{ex.Field}", ex.Message);

    /// <summary>Runs a one-click action (a confirmed button) and shows the outcome as a message.</summary>
    protected async Task<IActionResult> ActAsync(Func<Task> action, string success, object? routeValues = null)
    {
        try { await action(); Toast(success); }
        catch (BusinessRuleException ex) { Toast(ex.Message, "error"); }
        return RedirectToPage(routeValues);
    }
}

public static class RequestExtensions
{
    public static bool IsAjax(this HttpRequest request) => request.Headers.XRequestedWith == "XMLHttpRequest";

    /// <summary>The current address with some query values replaced. An empty value removes the key.</summary>
    public static string With(this HttpRequest request, params (string Key, object? Value)[] changes)
    {
        var query = request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        query.Remove("handler");
        foreach (var (key, value) in changes)
        {
            query.Remove(key);
            if (value?.ToString() is { Length: > 0 } text) query[key] = text;
        }
        return request.PathBase + request.Path + QueryString.Create(query!).ToUriComponent();
    }
}
