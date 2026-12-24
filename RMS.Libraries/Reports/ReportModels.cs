using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Reports;

public enum ColumnKind { Text, Number, Days, Percent, Money, Date }

/// <summary>
/// One column. Its value comes from the query, or is Of[0] divided by Of[1] (two other columns). A ratio is worked out again
/// for the total, because an average of percentages would be wrong.
/// </summary>
public sealed record ReportColumn(string Name, ColumnKind Kind = ColumnKind.Number, bool HasTotal = false, (string Part, string Whole)? Of = null, IReadOnlyDictionary<string, string>? Names = null)
{
    public bool IsNumber => Kind is not (ColumnKind.Text or ColumnKind.Date);
}

public sealed record ChartSeries(string Name, IReadOnlyList<decimal> Values);

/// <summary>Read by charts.js. Every chart stands next to the table with the same figures.</summary>
public sealed record ReportChart(string Title, IReadOnlyList<string> Labels, IReadOnlyList<ChartSeries> Series, bool Stacked = false, bool Upright = false, string Unit = "");

/// <summary>A report. The SQL starts with a WITH or SELECT and returns the columns without a ratio, in their order.</summary>
public sealed record ReportDefinition(string Slug, string Title, string Description, ReportColumn[] Columns, string Sql)
{
    /// <summary>What the period selects, for example "Approved". Null: the report shows the present.</summary>
    public string? Period { get; init; }
    /// <summary>Needed in addition to reports.view, in the same departments.</summary>
    public string? Permission { get; init; }
    public string Note { get; init; } = "";
    public Func<ReportRows, ReportChart>? Chart { get; init; }
}

/// <summary>Values by column name, for charts and tests.</summary>
public sealed class ReportRows(ReportColumn[] columns, List<object?[]> rows, int[] ageingDays)
{
    public List<object?[]> Items { get; } = rows;
    public int[] AgeingDays { get; } = ageingDays;
    private int At(string name) => Array.FindIndex(columns, c => c.Name == name);
    public decimal Number(object?[] row, string name) => row[At(name)] is { } value and not string ? Convert.ToDecimal(value) : 0;
    public string Text(object?[] row, string name) => row[At(name)]?.ToString() ?? "";
    public T? Value<T>(object?[] row, string name) => row[At(name)] is T value ? value : default;
    public IReadOnlyList<string> Labels(string name) => Items.Select(r => Text(r, name)).ToList();
    public ChartSeries Series(string name) => new(name, Items.Select(r => Number(r, name)).ToList());
}

public sealed class ReportResult
{
    public required ReportDefinition Report { get; init; }
    public required ReportQuery Query { get; init; }
    public required List<object?[]> Rows { get; init; }
    /// <summary>Null when no column is added up, or there is only one row.</summary>
    public object?[]? Totals { get; init; }
    public ReportChart? Chart { get; init; }
    public bool IsCut { get; init; }

    public static string Format(ReportColumn column, object? value) => value is null ? "" : column.Kind switch
    {
        ColumnKind.Money => Convert.ToDecimal(value) is var amount && amount < 0 ? $"-{Money.Format(-Math.Round(amount))}" : Money.Format(Math.Round(amount)),
        ColumnKind.Percent => $"{Convert.ToDecimal(value) * 100:0.#}%",
        ColumnKind.Days => Convert.ToDecimal(value) is var days && days > 0 && days < 0.05m ? "<0.1" : $"{days:0.#}",
        ColumnKind.Number => $"{Convert.ToDecimal(value):N0}",
        ColumnKind.Date => ((DateOnly)value).ToString("dd MMM yyyy"),
        _ => value.ToString()!
    };
}

/// <summary>Period, company and department of all reports. The period starts with the last twelve months.</summary>
public sealed class ReportQuery
{
    [Display(Name = "From")] public DateOnly? From { get; set; }
    [Display(Name = "To")] public DateOnly? To { get; set; }
    public int? DepartmentId { get; set; }
    /// <summary>Every company in which the reader may see the report, instead of the selected one. Then the department is ignored.</summary>
    public bool All { get; set; }

    public DateOnly Start => Valid(From) ?? End.AddYears(-1).AddDays(1);
    public DateOnly End => Valid(To) ?? IndianTimeZone.Today;
    private static DateOnly? Valid(DateOnly? day) => day is { Year: >= 2000 and <= 2100 } ? day : null;
    public bool IsBackwards => Start > End;
}

/// <summary>The figures on top of the reports page.</summary>
public sealed class ReportOverview
{
    public int OpenVacancies { get; set; }
    public int OldVacancies { get; set; }
    public int Joiners { get; set; }
    public decimal? DaysToFill { get; set; }
    public int OffersReleased { get; set; }
    public int OffersAccepted { get; set; }
    public int OffersJoined { get; set; }
    public int OldLimit { get; set; }
}

// ---------------------------------------------------------------- recruitment costs
public sealed class CostQuery : ListQuery
{
    public int? CostTypeId { get; set; }
    /// <summary>"company" for costs of the company as a whole, "job" for the others.</summary>
    public string? For { get; set; }
    /// <summary>Costs that were entered by mistake.</summary>
    public bool Removed { get; set; }
}

public sealed class CostRow
{
    public int CostId { get; set; }
    public DateOnly CostDate { get; set; }
    public string CostTypeName { get; set; } = "";
    public decimal Amount { get; set; }
    public string? JobNo { get; set; }
    public string? JobTitle { get; set; }
    public string? RecruitmentSourceName { get; set; }
    public string Description { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTime? RemovedOn { get; set; }
    public string? RemovedReason { get; set; }
    public string? RemovedByName { get; set; }
}

public sealed class CostForm
{
    public int CostId { get; set; }
    public int RowVersion { get; set; }
    [Display(Name = "Type of cost"), Required(ErrorMessage = "Choose the type.")] public int? CostTypeId { get; set; }
    [Display(Name = "Date"), Required(ErrorMessage = "Enter the date.")] public DateOnly? CostDate { get; set; }
    [Display(Name = "Amount in rupees"), Required(ErrorMessage = "Enter the amount."), Range(0.01, 999_999_999, ErrorMessage = "Enter an amount above zero.")] public decimal? Amount { get; set; }
    [Display(Name = "Job")] public int? JobId { get; set; }
    public string? JobLabel { get; set; }
    [Display(Name = "Source")] public int? RecruitmentSourceId { get; set; }
    [Display(Name = "Description"), Required(ErrorMessage = "Describe the cost, for example the invoice number."), StringLength(500)] public string? Description { get; set; }
}
