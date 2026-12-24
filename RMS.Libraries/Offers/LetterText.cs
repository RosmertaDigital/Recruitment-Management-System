using System.Globalization;
using System.Text.RegularExpressions;
using RMS.Libraries.Compensation;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Offers;

/// <summary>Everything a letter can say about a candidate.</summary>
public sealed class LetterData
{
    public string CompanyCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string CandidateName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string? LocationName { get; set; }
    public string? EmploymentTypeName { get; set; }
    public string? ManagerName { get; set; }
    public decimal ProposedCtc { get; set; }
    public int? BuyoutDays { get; set; }
    public decimal? BuyoutAmount { get; set; }
    public DateOnly JoiningDate { get; set; }
    public string LetterNo { get; set; } = "";
    public DateOnly LetterDate { get; set; }
    public DateOnly ValidUntil { get; set; }
    public List<SalaryLine> Lines { get; set; } = [];

    /// <summary>Fictional, to see what a template looks like.</summary>
    public static LetterData Sample(string companyCode, string companyName, DateOnly today) => new()
    {
        CompanyCode = companyCode, CompanyName = companyName, CandidateName = "Sample Candidate", DesignationName = "Senior Engineer", DepartmentName = "Engineering", LocationName = "Gurugram", EmploymentTypeName = "Permanent",
        ManagerName = "Sample Manager", ProposedCtc = 1_200_000, BuyoutDays = 15, BuyoutAmount = 40_000, JoiningDate = today.AddDays(45), LetterNo = "SAMPLE", LetterDate = today, ValidUntil = today.AddDays(7),
        Lines =
        [
            new() { ComponentName = "Basic salary", ComponentKind = "Earning", AnnualAmount = 600_000 }, new() { ComponentName = "House rent allowance", ComponentKind = "Earning", AnnualAmount = 240_000 },
            new() { ComponentName = "Special allowance", ComponentKind = "Earning", AnnualAmount = 288_000 }, new() { ComponentName = "Employer provident fund", ComponentKind = "Employer", AnnualAmount = 72_000 }
        ]
    };
}

/// <summary>Fills the placeholders of a template. Pure, so the wording is tested without making a PDF.</summary>
public static partial class LetterText
{
    public const string SalaryTable = "{{SalaryTable}}";

    public static readonly IReadOnlyDictionary<string, string> Placeholders = new Dictionary<string, string>
    {
        ["CandidateName"] = "Name of the candidate", ["Designation"] = "Position offered", ["Department"] = "Department", ["Company"] = "Company", ["Location"] = "Place of work", ["EmploymentType"] = "Employment type",
        ["ReportingManager"] = "Who the person reports to", ["AnnualCtc"] = "CTC a year in figures", ["AnnualCtcInWords"] = "CTC a year in words", ["SalaryTable"] = "Table with the breakdown, on a line of its own",
        ["NoticeBuyout"] = "Sentence about the notice period buyout. Empty when there is none", ["JoiningDate"] = "Joining date", ["ValidUntil"] = "Last day for the answer", ["LetterNo"] = "Number of the letter", ["LetterDate"] = "Date of the letter"
    };

    [GeneratedRegex(@"\{\{\s*([^{}]*?)\s*\}\}")] private static partial Regex Placeholder();

    /// <summary>What is wrong with a template, or null. A typing mistake must not reach a candidate.</summary>
    public static string? Problem(string body, string letterType)
    {
        var used = Placeholder().Matches(body).Select(m => m.Groups[1].Value).ToHashSet();
        if (used.FirstOrDefault(u => !Placeholders.ContainsKey(u)) is { } unknown) return $"{{{{{unknown}}}}} is not a known field.";
        if (Placeholder().Replace(body, "").Contains("{{") || Placeholder().Replace(body, "").Contains("}}")) return "A field is not closed. Write it as {{CandidateName}}.";
        foreach (var needed in letterType == LetterTypes.Offer ? new[] { "CandidateName", "Designation", "AnnualCtc", "JoiningDate", "SalaryTable" } : ["CandidateName", "Designation", "AnnualCtc", "JoiningDate"])
            if (!used.Contains(needed)) return $"The letter has to contain {{{{{needed}}}}}.";
        return body.Split('\n').Any(l => l.Contains(SalaryTable) && l.Trim() != SalaryTable) ? $"Put {SalaryTable} on a line of its own." : null;
    }

    /// <summary>The finished text. The salary table stays as a marker, because only the PDF can draw it.</summary>
    public static string Fill(string body, LetterData d) => TextRules.Multiline(Placeholder().Replace(body, m => m.Groups[1].Value switch
    {
        "CandidateName" => d.CandidateName, "Designation" => d.DesignationName, "Department" => d.DepartmentName, "Company" => d.CompanyName, "Location" => d.LocationName ?? "to be confirmed",
        "EmploymentType" => d.EmploymentTypeName ?? "to be confirmed", "ReportingManager" => d.ManagerName ?? "to be confirmed", "AnnualCtc" => Money.Format(d.ProposedCtc), "AnnualCtcInWords" => InWords(d.ProposedCtc),
        "NoticeBuyout" => d.BuyoutAmount is null ? "" : $"The company will pay {Money.Format(d.BuyoutAmount)} towards the buyout of {d.BuyoutDays} days of your notice period. This is a one-time payment and not part of your annual cost to company.",
        "JoiningDate" => Date(d.JoiningDate), "ValidUntil" => Date(d.ValidUntil), "LetterNo" => d.LetterNo, "LetterDate" => Date(d.LetterDate), _ => m.Value
    })) ?? "";

    public static string Date(DateOnly date) => date.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture);

    private static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    /// <summary>"Rupees twelve lakh fifty thousand only", in crore, lakh and thousand.</summary>
    public static string InWords(decimal amount)
    {
        var (rupees, paise) = ((long)decimal.Truncate(amount), (int)((amount - decimal.Truncate(amount)) * 100));
        return $"Rupees {Words(rupees)}{(paise > 0 ? $" and {Words(paise)} paise" : "")} only";
    }

    private static string Words(long n)
    {
        if (n < 20) return Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? "-" + Small[n % 10] : "");
        foreach (var (size, name) in new[] { (10_000_000L, "crore"), (100_000L, "lakh"), (1_000L, "thousand"), (100L, "hundred") })
            if (n >= size) return $"{Words(n / size)} {name}{(n % size > 0 ? " " + Words(n % size) : "")}";
        return "";
    }
}
