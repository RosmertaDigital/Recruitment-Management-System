using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using RMS.ExceptionHandling;

namespace RMS.Pages;

[AllowAnonymous, IgnoreAntiforgeryToken]
public sealed class ErrorModel : RmsPageModel
{
    [BindProperty(SupportsGet = true)] public int Code { get; set; }
    public string Title { get; private set; } = "";
    public string Text { get; private set; } = "";

    /// <summary>The error happened on the upload page. Candidates have no login, so they are not sent to one.</summary>
    public bool ForCandidate => !Current.IsAuthenticated && new PathString(HttpContext.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath).StartsWithSegments("/Upload");

    // Reached by re-execution, which keeps the original method, so every method renders the same page.
    public void OnGet() => Describe();
    public void OnPost() => Describe();

    private void Describe()
    {
        var detail = HttpContext.Items[RmsExceptionHandler.MessageKey] as string;
        (Title, Text) = Code switch
        {
            400 => ("This form has expired", "Go back, reload the page and try again."),
            403 => ("You don't have access", detail ?? "Your role in this company does not include this page. Your administrator can change that."),
            404 => ("Page not found", detail ?? "The address may be wrong, or the record may belong to another company."),
            409 or 422 => ("This could not be done", detail ?? "Go back and try again."),
            429 => ("Too many attempts", "Wait a minute, then try again."),
            _ => ("Something went wrong", detail ?? "Try again. If it keeps happening, tell your administrator what you were doing.")
        };
    }
}
