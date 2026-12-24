using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using RMS.Extensions;
using RMS.Libraries.Login;
using RMS.Security;

namespace RMS.Pages;

[AllowAnonymous, EnableRateLimiting(ServiceExtensions.LoginRateLimit)]
public sealed class LoginModel(LoginService login, IOptions<SecuritySettings> settings) : RmsPageModel
{
    public sealed class LoginInput
    {
        [Display(Name = "User name"), Required(ErrorMessage = "Enter your user name."), StringLength(100)]
        public string? UserName { get; set; }

        [Display(Name = "Password"), Required(ErrorMessage = "Enter your password."), StringLength(200)]
        public string? Password { get; set; }
    }

    [BindProperty] public LoginInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Failed { get; private set; }
    public int MaxAttempts => settings.Value.MaxFailedLogins;
    public int LockoutMinutes => settings.Value.LockoutMinutes;

    public IActionResult OnGet() => Current.IsAuthenticated ? RedirectToPage("/Index") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        Current.IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        Current.CorrelationId = HttpContext.TraceIdentifier;
        var result = await login.SignInAsync(Input.UserName!, Input.Password!, Request.Headers.UserAgent);
        if (!result.Success)
        {
            Failed = true;
            return Page();
        }
        await SessionCookieEvents.SignInAsync(HttpContext, result);
        return Url.IsLocalUrl(ReturnUrl) ? LocalRedirect(ReturnUrl) : RedirectToPage("/Index");
    }
}
