using System.Globalization;

namespace RMS.Libraries.Shared;

public static class Money
{
    private static readonly CultureInfo India = CultureInfo.GetCultureInfo("en-IN");

    /// <summary>₹12,00,000. Paise are shown only when there are any.</summary>
    public static string Format(decimal? amount) => amount is not { } value ? "Not set"
        : "₹" + value.ToString(value == decimal.Truncate(value) ? "N0" : "N2", India);

    /// <summary>The database returns 1200000.00; a form should show 1200000.</summary>
    public static decimal? Plain(decimal? amount) => amount / 1.0000000000000000000000000000m;
}
