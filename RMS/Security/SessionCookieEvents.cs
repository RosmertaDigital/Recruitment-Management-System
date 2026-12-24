using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using RMS.Libraries.Login;
using RMS.Libraries.Shared.Security;

namespace RMS.Security;

/// <summary>Turns the session id in the cookie into the CurrentUser of this request.</summary>
public sealed class SessionCookieEvents(LoginService login, CurrentUser current) : CookieAuthenticationEvents
{
    public const string SessionClaim = "rms_session";
    public const string BackgroundHeader = "X-RMS-Background";

    public static Task SignInAsync(HttpContext context, LoginResult result)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, result.UserId.ToString()), new Claim(SessionClaim, result.SessionId.ToString())],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return context.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = false });
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var isActivity = !context.Request.Headers.ContainsKey(BackgroundHeader);
        if (Guid.TryParse(context.Principal?.FindFirstValue(SessionClaim), out var sessionId)
            && await login.LoadAsync(sessionId, isActivity, context.HttpContext.RequestAborted))
        {
            current.IpAddress = context.HttpContext.Connection.RemoteIpAddress?.ToString();
            current.CorrelationId = context.HttpContext.TraceIdentifier;
            return;
        }
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync();
    }

    // Show "no access" in place rather than sending a signed-in user back to the sign-in page.
    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
