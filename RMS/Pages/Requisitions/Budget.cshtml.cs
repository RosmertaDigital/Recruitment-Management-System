using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.BudgetsView)]
public sealed class BudgetModel(RequisitionService requisitions) : RmsPageModel
{
    public string Period { get; private set; } = "this";
    public List<BudgetRow> Rows { get; private set; } = [];

    /// <summary>First year of the current financial year, which starts in April.</summary>
    private static int StartYear => IndianTimeZone.Today is var today && today.Month >= 4 ? today.Year : today.Year - 1;
    public Dictionary<string, string> Periods { get; } = new()
    {
        ["this"] = $"this financial year ({StartYear}-{(StartYear + 1) % 100:00})", ["last"] = $"last financial year ({StartYear - 1}-{StartYear % 100:00})", ["all"] = "at any time"
    };

    public async Task OnGetAsync(string? period, CancellationToken ct)
    {
        if (period is not null && Periods.ContainsKey(period)) Period = period;
        DateOnly? from = Period == "all" ? null : new DateOnly(Period == "this" ? StartYear : StartYear - 1, 4, 1);
        Rows = await requisitions.BudgetAsync(from, from?.AddYears(1).AddDays(-1), ct);
    }
}
