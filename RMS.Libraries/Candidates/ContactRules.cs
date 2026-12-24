using RMS.Libraries.Shared;

namespace RMS.Libraries.Candidates;

/// <summary>Brings emails and phone numbers into one form, so the same person is recognized however it was typed.</summary>
public static class ContactRules
{
    public static string? EmailKey(string? email) => TextRules.Clean(email)?.ToLowerInvariant();

    /// <summary>
    /// "98765 43210", "09876543210" and "+91-98765-43210" all become 919876543210. A number of ten digits
    /// is taken as Indian. Returns null for something that is not a phone number.
    /// </summary>
    public static string? MobileKey(string? mobile)
    {
        var text = TextRules.Clean(mobile);
        if (text is null || text.Any(c => !char.IsAsciiDigit(c) && !" +-().".Contains(c))) return null;
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var isInternational = text.StartsWith('+') || digits.StartsWith("00", StringComparison.Ordinal);
        digits = digits.TrimStart('0');
        if (!isInternational && digits.Length == 10) digits = "91" + digits;
        return digits.Length is >= 8 and <= 15 ? digits : null;
    }

    public static string? CleanMobile(string? mobile) => TextRules.Clean(mobile);

    /// <summary>Both values as stored, or a message on the field that is wrong.</summary>
    public static (string? Email, string? EmailKey, string? Mobile, string? MobileKey) Check(string? email, string? mobile)
    {
        var (cleanEmail, cleanMobile) = (TextRules.Clean(email), CleanMobile(mobile));
        if (cleanEmail is null && cleanMobile is null) throw new BusinessRuleException("Enter an email address or a mobile number.", "Email");
        var mobileKey = MobileKey(cleanMobile);
        if (cleanMobile is not null && mobileKey is null) throw new BusinessRuleException("Enter a valid mobile number, for example 98765 43210 or +44 20 7946 0958.", "Mobile");
        return (cleanEmail, EmailKey(cleanEmail), cleanMobile, mobileKey);
    }
}
