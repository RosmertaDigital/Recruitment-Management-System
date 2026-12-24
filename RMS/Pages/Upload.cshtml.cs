using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using RMS.Extensions;
using RMS.Libraries.CandidateDocuments;

namespace RMS.Pages;

/// <summary>
/// The only page for people without a login. The address is the key: it expires, can be ended, and only lets
/// somebody add files. Nothing that was uploaded can be opened here.
/// </summary>
[AllowAnonymous, EnableRateLimiting(ServiceExtensions.UploadRateLimit)]
public sealed class UploadModel(DocumentService documents) : RmsPageModel
{
    // Shared with the error page, which candidates see too.
    public const string PanelTitle = "Upload your documents from your phone or computer.";
    public const string PanelText = "Your personal link works for a limited time. Your recruiter can send you a new one.";
    public const string Foot = "This page is only for the person who received the link. Do not pass it on.";

    public UploadPortal? Portal { get; private set; }

    public async Task OnGetAsync(string? token, CancellationToken ct)
    {
        Portal = token is null ? null : await documents.PortalAsync(token, ct); // Null when the request cannot be read.
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (Portal is null) Response.StatusCode = StatusCodes.Status404NotFound;
    }

    public Task<IActionResult> OnPostAsync(string? token, int documentId, List<IFormFile>? files) => ActAsync(async () =>
    {
        // An ended link needs no message: the page it returns to explains it.
        if (token is null || !await documents.PortalUploadAsync(token, documentId, ToUploads(files))) throw new Libraries.Shared.BusinessRuleException("This link does not work any more. Nothing was uploaded.");
    }, "Thank you. Your document was received.", new { token });
}
