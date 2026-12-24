using RMS.Libraries.Shared;

namespace RMS.Libraries.Audit;

public sealed record AuditChange(string Field, string? From, string? To);

/// <summary>Collects field-level differences, skipping fields that did not change.</summary>
public sealed class AuditChanges : List<AuditChange>
{
    public AuditChanges Add(string field, object? from, object? to)
    {
        var (before, after) = (Text(from), Text(to));
        if (before != after) Add(new AuditChange(field, before, after));
        return this;
    }

    private static string? Text(object? value) => value switch
    {
        null or "" => null,
        bool b => b ? "Yes" : "No",
        DateOnly d => d.ToString("dd MMM yyyy"),
        _ => value.ToString()
    };
}

public static class AuditActions
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string Activated = "Activated";
    public const string Deactivated = "Deactivated";
    public const string SignedIn = "Signed in";
    public const string SignInFailed = "Sign-in failed";
    public const string AccountLocked = "Account locked";
    public const string SignedOut = "Signed out";
    public const string PasswordChanged = "Password changed";
    public const string PasswordReset = "Password reset";
    public const string AccessGranted = "Access granted";
    public const string AccessRemoved = "Access removed";
    public const string Submitted = "Submitted";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string SentBack = "Sent back";
    public const string Reassigned = "Reassigned";
    public const string Published = "Published";
    public const string Cancelled = "Cancelled";
    public const string Closed = "Closed";
    public const string Reopened = "Reopened";
    public const string StatusChanged = "Status changed";
}

public sealed class AuditRow
{
    public long AuditId { get; set; }
    public DateTime OccurredOn { get; set; }
    public string UserName { get; set; } = "";
    public string? CompanyCode { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string? EntityName { get; set; }
    public string? Changes { get; set; }
    public string? IpAddress { get; set; }

    public IReadOnlyList<AuditChange> ChangeList =>
        Changes is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<AuditChange>>(Changes, AuditService.Json) ?? [];
}

public sealed class AuditQuery : ListQuery
{
    public string? EntityType { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }

    /// <summary>Leaves out sign-ins and password changes.</summary>
    public bool ChangesOnly { get; set; }
}
