namespace RMS.Libraries.Shared.Time;

/// <summary>Timestamps are stored in UTC and shown in India time, as in HRMS.</summary>
public static class IndianTimeZone
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public static DateTime FromUtc(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public static DateTime ToUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Zone);

    public static DateTime ToUtc(DateOnly day, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time), Zone);

    public static DateOnly Today => DateOnly.FromDateTime(FromUtc(DateTime.UtcNow));

    public static string Format(DateTime? utc) => utc is null ? "Never" : FromUtc(utc.Value).ToString("dd MMM yyyy, hh:mm tt");

    public static string Relative(DateTime utc)
    {
        var age = DateTime.UtcNow - DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return age.TotalMinutes < 1 ? "Just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} hr ago"
            : age.TotalDays < 7 ? $"{(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")} ago"
            : FromUtc(utc).ToString("dd MMM yyyy");
    }
}
