using System.Text;
using System.Text.RegularExpressions;

namespace RMS.Libraries.Shared;

public static partial class TextRules
{
    /// <summary>
    /// Same normalization as the HRMS masters (compatibility form, single spaces, trimmed), but the
    /// user's capitalization is kept. Uniqueness is case-insensitive in the database.
    /// </summary>
    public static string? Clean(string? value)
    {
        var text = Spaces().Replace((value ?? "").Normalize(NormalizationForm.FormKC), " ").Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>For long text: line breaks are kept, trailing spaces and repeated blank lines are not.</summary>
    public static string? Multiline(string? value)
    {
        var lines = (value ?? "").Normalize(NormalizationForm.FormKC).ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd());
        var text = BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"\n{3,}")] private static partial Regex BlankLines();

    public static string? Code(string? value) => Clean(value)?.ToUpperInvariant();

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public const string CodePattern = @"^[A-Za-z0-9][A-Za-z0-9 _./\-]*$";
    public const string CodeMessage = "Use letters, numbers, spaces and . _ / - only.";
}
