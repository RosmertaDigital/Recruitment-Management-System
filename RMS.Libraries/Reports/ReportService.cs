using ClosedXML.Excel;
using Microsoft.Extensions.Options;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Reports;

/// <summary>Runs the reports for the selected company or for all companies of the reader, within their departments, and writes them to Excel.</summary>
public sealed class ReportService(DapperRepository database, AuditService audit, IOptions<RecruitmentSettings> settings, CurrentUser current)
{
    private const int MaxRows = 5000;

    public int[] AgeingDays => settings.Value.AgeingDays is { Length: > 0 } limits ? [.. limits.Order()] : [30, 60, 90];

    // ---------------------------------------------------------------- access
    public bool CanRun(ReportDefinition report) => current.Can(Permissions.ReportsView) && (report.Permission is null || current.Can(report.Permission));
    public IEnumerable<ReportDefinition> Available => ReportDefinitions.All.Where(r => CanRun(r) && (r.Slug != ReportDefinitions.Companies || CompaniesFor().Count > 1));

    /// <summary>Companies in which the reader may see this report.</summary>
    public IReadOnlyList<CompanyOption> CompaniesFor(ReportDefinition? report = null) =>
        current.Companies.Where(c => current.Access.Has(Permissions.ReportsView, c.CompanyId) && (report?.Permission is not { } extra || current.Access.Has(extra, c.CompanyId))).ToList();

    public string CompanyNames(ReportQuery query, ReportDefinition? report = null) => query.All ? string.Join(", ", CompaniesFor(report).Select(c => c.CompanyCode)) : current.Company!.CompanyName;

    /// <summary>Departments the reader may see: null means all. A report with amounts is limited by both permissions.</summary>
    public int[]? Scope(ReportDefinition? report = null) => Scope(report, current.CompanyId);

    private int[]? Scope(ReportDefinition? report, int companyId)
    {
        current.Demand(Permissions.ReportsView, companyId);
        var scope = current.Access.DepartmentScope(Permissions.ReportsView, companyId);
        if (report?.Permission is not { } extra) return scope;
        current.Demand(extra, companyId);
        var other = current.Access.DepartmentScope(extra, companyId);
        return scope is null ? other : other is null ? scope : scope.Intersect(other).ToArray();
    }

    private object Args(ReportQuery query, ReportDefinition? report = null)
    {
        var selected = Scope(report);
        if (query.IsBackwards) throw new BusinessRuleException("The period ends before it starts.", nameof(query.To));
        // Department numbers are unique in the group, so one list serves all companies.
        int[] companies = query.All ? [.. CompaniesFor(report).Select(c => c.CompanyId)] : [current.CompanyId], whole, departments;
        if (!query.All && query.DepartmentId is { } chosen) (whole, departments) = ([], selected is null || selected.Contains(chosen) ? [chosen] : []);
        else
        {
            var scopes = companies.Select(c => (Company: c, Departments: Scope(report, c))).ToList();
            whole = [.. scopes.Where(s => s.Departments is null).Select(s => s.Company)];
            departments = [.. scopes.SelectMany(s => s.Departments ?? [])];
        }
        return new
        {
            Companies = companies, WholeCompanies = whole, Departments = departments, From = query.Start, To = query.End, Since = IndianTimeZone.ToUtc(query.Start), Until = IndianTimeZone.ToUtc(query.End.AddDays(1)),
            IndianTimeZone.Today, Stages = ApplicationStatus.Pipeline.ToArray(), OldLimit = AgeingDays[^1]
        };
    }

    // ---------------------------------------------------------------- running
    public async Task<ReportOverview> OverviewAsync(ReportQuery query, CancellationToken ct = default)
    {
        const string scope = ReportDefinitions.Requisitions;
        var result = (await database.QuerySingleOrDefaultAsync<ReportOverview>($"""
            WITH offered AS (
                SELECT a.application_id, a.status = 'Joined' AS joined, bool_or(v.response = 'Accepted') IS TRUE AS accepted FROM offer_letter l JOIN offer_letter_version v USING (letter_id) JOIN application a ON a.application_id = l.application_id JOIN job j ON j.job_id = a.job_id JOIN requisition r ON r.requisition_id = j.requisition_id
                WHERE {scope} AND l.letter_type = 'Offer' AND v.released_on IS NOT NULL GROUP BY a.application_id HAVING min(v.released_on) >= @Since AND min(v.released_on) < @Until),
            arrived AS (
                SELECT g.joined_on - (r.approved_on AT TIME ZONE 'Asia/Kolkata')::date AS days FROM joining g JOIN application a USING (application_id) JOIN job j ON j.job_id = a.job_id JOIN requisition r ON r.requisition_id = j.requisition_id
                WHERE {scope} AND g.status = 'Joined' AND g.joined_on BETWEEN @From AND @To),
            waiting AS (
                SELECT r.approved_on FROM vacancy v JOIN requisition r ON r.requisition_id = v.requisition_id WHERE {scope} AND r.status IN ('Approved', 'PartlyClosed') AND v.status = 'Open')
            SELECT (SELECT count(*) FROM waiting)::int AS open_vacancies, (SELECT count(*) FROM waiting WHERE @Today - (approved_on AT TIME ZONE 'Asia/Kolkata')::date > @OldLimit)::int AS old_vacancies,
                   (SELECT count(*) FROM arrived)::int AS joiners, (SELECT avg(days) FROM arrived) AS days_to_fill, count(*)::int AS offers_released, count(*) FILTER (WHERE accepted)::int AS offers_accepted, count(*) FILTER (WHERE joined)::int AS offers_joined
            FROM offered
            """, Args(query), ct))!;
        result.OldLimit = AgeingDays[^1];
        return result;
    }

    public async Task<ReportResult> RunAsync(string? slug, ReportQuery query, CancellationToken ct = default)
    {
        var report = ReportDefinitions.Find(slug) ?? throw new RecordNotFoundException();
        var args = Args(query, report);
        // Two columns of a query may have the same name or none, so the values are read by position.
        var raw = await database.QueryValuesAsync($"{report.Sql} LIMIT {MaxRows + 1}", args, ct);
        var rows = raw.Take(MaxRows).Select(r => Complete(report.Columns, r)).ToList();
        return new ReportResult
        {
            Report = report, Query = query, Rows = rows, Totals = Total(report.Columns, rows), IsCut = raw.Count > MaxRows,
            Chart = rows.Count == 0 ? null : report.Chart?.Invoke(new ReportRows(report.Columns, rows, AgeingDays))
        };
    }

    private static object?[] Complete(ReportColumn[] columns, object?[] values)
    {
        var row = new object?[columns.Length];
        var next = 0;
        for (var i = 0; i < columns.Length; i++)
        {
            if (columns[i].Of is not null) continue;
            var value = values[next++];
            row[i] = value switch
            {
                string text when columns[i].Names is { } names => names.GetValueOrDefault(text, text),
                DateTime day when columns[i].Kind == ColumnKind.Date => DateOnly.FromDateTime(day),
                double number => (decimal)number,
                _ => value
            };
        }
        Divide(columns, row);
        return row;
    }

    private static void Divide(ReportColumn[] columns, object?[] row)
    {
        decimal Value(string name) => row[Array.FindIndex(columns, c => c.Name == name)] is { } value ? Convert.ToDecimal(value) : 0;
        for (var i = 0; i < columns.Length; i++)
            if (columns[i].Of is { } of) row[i] = Value(of.Whole) is var whole && whole == 0 ? null : Value(of.Part) / whole;
    }

    private static object?[]? Total(ReportColumn[] columns, List<object?[]> rows)
    {
        if (rows.Count < 2 || !columns.Any(c => c.HasTotal)) return null;
        var total = new object?[columns.Length];
        total[0] = "Total";
        for (var i = 1; i < columns.Length; i++) if (columns[i].HasTotal) total[i] = rows.Sum(r => r[i] is { } value ? Convert.ToDecimal(value) : 0);
        Divide(columns, total);
        return total;
    }

    // ---------------------------------------------------------------- Excel
    /// <summary>The whole report as a workbook. Data leaves the system here, so the audit trail says who took which report.</summary>
    public async Task<(string Name, byte[] Content)> ExportAsync(string? slug, ReportQuery query, string? departmentName)
    {
        var result = await RunAsync(slug, query);
        var (report, period) = (result.Report, result.Report.Period is null ? $"As of {IndianTimeZone.Today:dd MMM yyyy}" : $"{result.Report.Period} {query.Start:dd MMM yyyy} to {query.End:dd MMM yyyy}");
        await database.InTransactionAsync(tx => audit.WriteAsync(tx, "Exported", "Report", null, report.Title, current.CompanyId,
            new AuditChanges().Add("Period", null, period).Add("Companies", null, query.All ? CompanyNames(query, report) : null).Add("Department", null, departmentName).Add("Rows", null, result.Rows.Count)));

        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Report");
        sheet.Cell(1, 1).Value = $"{report.Title}, {CompanyNames(query, report)}";
        sheet.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        sheet.Cell(2, 1).Value = $"{period}. {departmentName ?? "All departments"}. Created {IndianTimeZone.Format(DateTime.UtcNow)} by {current.FullName}.";
        sheet.Cell(3, 1).Value = result.IsCut ? $"Only the first {MaxRows} rows. Choose a shorter period. {report.Note}" : report.Note;
        const int head = 5;
        for (var c = 0; c < report.Columns.Length; c++)
        {
            var column = report.Columns[c];
            sheet.Cell(head, c + 1).Value = column.Name;
            sheet.Column(c + 1).Style.NumberFormat.Format = column.Kind switch { ColumnKind.Money => "#,##0", ColumnKind.Percent => "0.0%", ColumnKind.Days => "0.0", ColumnKind.Date => "dd mmm yyyy", ColumnKind.Number => "#,##0", _ => "@" };
        }
        sheet.Row(head).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#EDF1FA")).Alignment.SetWrapText();
        var line = head;
        foreach (var row in result.Totals is null ? result.Rows : [.. result.Rows, result.Totals])
        {
            line++;
            for (var c = 0; c < row.Length; c++) sheet.Cell(line, c + 1).Value = ToCell(row[c]);
        }
        if (result.Totals is not null) sheet.Row(line).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
        for (var c = 0; c < report.Columns.Length; c++) sheet.Column(c + 1).Width = report.Columns[c].Kind == ColumnKind.Text ? 28 : 16;
        sheet.SheetView.FreezeRows(head);
        if (result.Rows.Count > 0) sheet.Range(head, 1, head + result.Rows.Count, report.Columns.Length).SetAutoFilter();
        return ($"{report.Slug}-{(query.All ? "group" : current.Company!.CompanyCode)}-{IndianTimeZone.Today:yyyy-MM-dd}.xlsx", Save(book));
    }

    /// <summary>A text stays a text, so a name that starts with = is never run as a formula.</summary>
    internal static XLCellValue ToCell(object? value) => value switch
    {
        null => Blank.Value, string text => text, DateOnly day => day.ToDateTime(TimeOnly.MinValue), _ => Convert.ToDecimal(value)
    };

    internal static byte[] Save(XLWorkbook book)
    {
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>A plain table as a workbook.</summary>
    public static byte[] Sheet(string name, string[] headings, IEnumerable<object?[]> rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet(name);
        for (var c = 0; c < headings.Length; c++) sheet.Cell(1, c + 1).Value = headings[c];
        sheet.Row(1).Style.Font.SetBold();
        var line = 1;
        foreach (var row in rows)
        {
            line++;
            for (var c = 0; c < row.Length; c++)
            {
                var cell = sheet.Cell(line, c + 1);
                cell.Value = ToCell(row[c]);
                cell.Style.NumberFormat.Format = row[c] is DateOnly ? "yyyy-mm-dd" : "@";
            }
        }
        sheet.Columns(1, headings.Length).Width = 20;
        sheet.SheetView.FreezeRows(1);
        return Save(book);
    }
}
