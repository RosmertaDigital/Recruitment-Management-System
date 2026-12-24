using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using RMS.Libraries.Shared.Security;
using RMS.Pages;

namespace RMS.Security;

/// <summary>Rules that apply to every page.</summary>
public sealed class PageGuardFilter(CurrentUser current) : IAsyncPageFilter
{
    public const string CompanyField = "__company";

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var path = context.ActionDescriptor.ViewEnginePath;
        // A temporary password opens nothing except the page that replaces it.
        if (current.IsAuthenticated && current.MustChangePassword && path is not ("/Account/ChangePassword" or "/Account/Logout" or "/Error"))
        {
            context.Result = new RedirectToPageResult("/Account/ChangePassword");
            return;
        }

        // Forms carry the company they were opened in. If another tab switched company meanwhile, saving
        // would put the record in the wrong one.
        var request = context.HttpContext.Request;
        if (HttpMethods.IsPost(request.Method) && request.HasFormContentType && current.Company is { } company
            && int.TryParse(request.Form[CompanyField], out var formCompany) && formCompany != company.CompanyId)
        {
            var message = $"You switched to {company.CompanyName} in another tab, so nothing was saved. Reload this page before you continue.";
            if (request.IsAjax())
                context.Result = new JsonResult(new { message }) { StatusCode = StatusCodes.Status409Conflict };
            else
            {
                ((RmsPageModel)context.HandlerInstance).Toast(message, "error");
                context.Result = new RedirectToPageResult("/Index");
            }
            return;
        }
        await next();
    }
}
