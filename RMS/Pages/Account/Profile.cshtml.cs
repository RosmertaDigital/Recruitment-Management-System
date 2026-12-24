using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Login;

namespace RMS.Pages;

public sealed class ProfileModel(LoginService login) : RmsPageModel
{
    public List<SessionRow> Sessions { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => Sessions = await login.SessionsAsync(ct);

    public Task<IActionResult> OnPostSignOutOthersAsync() => ActAsync(login.SignOutOtherSessionsAsync, "Other devices have been signed out.");

    public static string Device(string? userAgent)
    {
        var agent = userAgent ?? "";
        var browser = agent.Contains("Edg/") ? "Edge" : agent.Contains("Firefox/") ? "Firefox" : agent.Contains("Chrome/") ? "Chrome" : agent.Contains("Safari/") ? "Safari" : "Browser";
        var system = agent.Contains("Windows") ? "Windows" : agent.Contains("Android") ? "Android" : agent.Contains("iPhone") || agent.Contains("iPad") ? "iOS" : agent.Contains("Mac OS") ? "macOS" : "unknown device";
        return $"{browser} on {system}";
    }
}
