namespace RMS.Libraries.Login;

/// <summary>Bound to the "Security" section of appsettings.</summary>
public sealed class SecuritySettings
{
    public int MaxFailedLogins { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int IdleTimeoutMinutes { get; set; } = 30;
    public int SessionHours { get; set; } = 12;
}

public sealed class LoginAccount
{
    public int UserId { get; set; }
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsActive { get; set; }
    public bool IsLocked { get; set; }
    public int FailedLoginCount { get; set; }
}

public sealed record LoginResult(bool Success, int UserId = 0, Guid SessionId = default);

public sealed class SessionRow
{
    public Guid SessionId { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime LastSeenOn { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}
