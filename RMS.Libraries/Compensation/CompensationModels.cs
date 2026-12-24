using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Compensation;

/// <summary>Salary proposals and hiring approvals share these.</summary>
public static class ProposalStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string SentBack = "SentBack";
    public const string Superseded = "Superseded";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyDictionary<string, (string Text, string Kind)> Display = new Dictionary<string, (string, string)>
    {
        [Pending] = ("Pending approval", "warning"), [Approved] = ("Approved", "success"), [Rejected] = ("Rejected", "danger"), [SentBack] = ("Sent back", "warning"),
        [Superseded] = ("Replaced", "neutral"), [Cancelled] = ("Cancelled", "neutral")
    };
}

public sealed class SalaryComponent
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Calculation { get; set; } = "";
    public decimal? Rate { get; set; }
}

/// <summary>Pure rules, so every one is tested without a database.</summary>
public static class SalaryRules
{
    /// <summary>
    /// Confirmed (P-09): any increase of the CTC or of the notice period buyout needs approval again. The same or less
    /// does not. The first proposal always does.
    /// </summary>
    public static bool NeedsApproval((decimal Ctc, decimal? Buyout)? approved, decimal ctc, decimal? buyout) =>
        approved is not { } last || ctc > last.Ctc || (buyout ?? 0) > (last.Buyout ?? 0);

    /// <summary>
    /// Divides a yearly CTC in whole rupees. Amounts entered by hand are kept; what is left goes to the balancing component,
    /// so rounding never makes the total differ from the CTC.
    /// </summary>
    public static Dictionary<string, decimal> Split(decimal ctc, IReadOnlyList<SalaryComponent> components, IReadOnlyDictionary<string, decimal> byHand)
    {
        static decimal Round(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
        var balancing = components.Where(c => c.Calculation == "Balance").ToList();
        if (balancing.Count > 1) throw new BusinessRuleException($"Only one salary component can take what is left of the CTC. {balancing[0].Name} and {balancing[1].Name} both do. Correct this under Masters, Salary components.");
        var amounts = components.Where(c => c.Calculation == "CtcPercent").ToDictionary(c => c.Code, c => Round(ctc * c.Rate!.Value / 100));
        if (components.Any(c => c.Calculation == "BasicPercent") && !amounts.ContainsKey("BASIC") && components.FirstOrDefault(c => c.Code == "BASIC")?.Calculation != "Manual")
            throw new BusinessRuleException("A component is a percentage of basic salary, but there is no component with the code BASIC. Correct this under Masters, Salary components.");
        foreach (var c in components.Where(c => c.Calculation == "Manual")) amounts[c.Code] = byHand.GetValueOrDefault(c.Code);
        foreach (var c in components.Where(c => c.Calculation == "BasicPercent")) amounts[c.Code] = Round(amounts["BASIC"] * c.Rate!.Value / 100);
        if (balancing.Count == 1)
        {
            var rest = ctc - amounts.Values.Sum();
            if (rest < 0) throw new BusinessRuleException($"The components add up to {Money.Format(-rest)} more than the CTC. Lower the amounts entered by hand, or correct the percentages.", nameof(SalaryForm.ProposedCtc));
            amounts[balancing[0].Code] = rest;
        }
        return amounts;
    }

    public static decimal? PercentOf(decimal value, decimal? of) => of is null or 0 ? null : Math.Round(value / of.Value * 100, 1);
    public static decimal? IncreasePercent(decimal value, decimal? over) => PercentOf(value, over) is { } percent ? percent - 100 : null;
}

public sealed class SalaryLine
{
    public int ProposalId { get; set; }
    public string ComponentCode { get; set; } = "";
    public string ComponentName { get; set; } = "";
    public string ComponentKind { get; set; } = "";
    public decimal AnnualAmount { get; set; }
}

public sealed class ProposalRow
{
    public int ProposalId { get; set; }
    public int RevisionNo { get; set; }
    public string Status { get; set; } = "";
    public decimal? CurrentCtc { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public decimal? BudgetCtc { get; set; }
    public decimal ProposedCtc { get; set; }
    public int? BuyoutDays { get; set; }
    public decimal? BuyoutAmount { get; set; }
    public DateOnly JoiningDate { get; set; }
    public string Justification { get; set; } = "";
    public bool NeededApproval { get; set; }
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
    public List<SalaryLine> Lines { get; set; } = [];
    public ApprovalRound? Approval { get; set; }
}

public sealed class NegotiationRow
{
    public decimal? AskedCtc { get; set; }
    public string Comments { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
}

public sealed class HiringApprovalRow
{
    public int HiringApprovalId { get; set; }
    public int ProposalId { get; set; }
    public int RevisionNo { get; set; }
    public int SubmissionNo { get; set; }
    public string Status { get; set; } = "";
    public string Project { get; set; } = "";
    public string Justification { get; set; } = "";
    public DateTime CreatedOn { get; set; }
    public string CreatedByName { get; set; } = "";
    public ApprovalRound? Approval { get; set; }
}

/// <summary>What management reads about a hire, together with the interviews.</summary>
public sealed class HireFacts
{
    public string CompanyName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string? GradeName { get; set; }
    public string? LocationName { get; set; }
    public string RequisitionNo { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string? CurrentCompany { get; set; }
    public string? CurrentDesignation { get; set; }
    public decimal? TotalExperience { get; set; }
    public int? NoticeDays { get; set; }
    public decimal? CurrentCtc { get; set; }
    public decimal? ExpectedCtc { get; set; }
    public string? SelectionJustification { get; set; }
    public int? ResumeId { get; set; }
}

public sealed class CompensationPage
{
    public required ApplicationScope Scope { get; init; }
    public required HireFacts Facts { get; init; }
    public required List<ProposalRow> Proposals { get; init; }
    public required List<NegotiationRow> Negotiations { get; init; }
    public required List<HiringApprovalRow> Hirings { get; init; }
    public required List<RoundRow> Rounds { get; init; }
    public int? SalaryTaskId { get; init; }
    public int? HiringTaskId { get; init; }
    /// <summary>Why the salary cannot be revised now, or null.</summary>
    public string? RevisionBlock { get; init; }

    public bool IsOpen => Scope.Status == ApplicationStatus.Selected;
    public ProposalRow? Pending => Proposals.FirstOrDefault(p => p.Status == ProposalStatus.Pending);
    public ProposalRow? Approved => Proposals.FirstOrDefault(p => p.Status == ProposalStatus.Approved);
    public HiringApprovalRow? LiveHiring => Hirings.FirstOrDefault(h => h.Status is ProposalStatus.Pending or ProposalStatus.Approved);
    public bool CanPropose => Scope.CanManageSalary && IsOpen && Pending is null && RevisionBlock is null;
    public bool CanSendHiring => Scope.CanManageSalary && IsOpen && Pending is null && Approved is not null && LiveHiring is null;
}

public sealed class SalaryForm
{
    public int ApplicationId { get; set; }
    /// <summary>The newest revision when the form was opened, so two people never overwrite each other's proposal.</summary>
    public int BasedOnRevision { get; set; }

    [Display(Name = "Proposed CTC a year (₹)"), Required(ErrorMessage = "Enter the CTC."), Range(1, 999_999_999, ErrorMessage = "Enter an amount above 0.")] public decimal? ProposedCtc { get; set; }
    [Display(Name = "Notice period buyout (days)"), Range(1, 365, ErrorMessage = "Enter 1 to 365 days.")] public int? BuyoutDays { get; set; }
    [Display(Name = "Buyout amount (₹)"), Range(1, 99_999_999, ErrorMessage = "Enter an amount above 0.")] public decimal? BuyoutAmount { get; set; }
    [Display(Name = "Joining date"), Required(ErrorMessage = "Enter the expected joining date.")] public DateOnly? JoiningDate { get; set; }
    [Display(Name = "Reason for this salary"), Required(ErrorMessage = "Explain the proposed salary."), StringLength(2000)] public string? Justification { get; set; }
    public List<SalaryLineForm> Lines { get; set; } = [];
}

public sealed class SalaryLineForm
{
    public string Code { get; set; } = "";
    /// <summary>Shown only. The service takes name and kind from the master.</summary>
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? Rule { get; set; }
    [Range(0, 999_999_999, ErrorMessage = "Enter 0 or more.")] public decimal? Amount { get; set; }
}

public sealed class NegotiationForm
{
    public int ApplicationId { get; set; }
    [Display(Name = "Candidate asks for, a year (₹)"), Range(1, 999_999_999, ErrorMessage = "Enter an amount above 0.")] public decimal? AskedCtc { get; set; }
    [Display(Name = "What was discussed"), Required(ErrorMessage = "Write what was discussed."), StringLength(2000)] public string? Comments { get; set; }
}

public sealed class HiringForm
{
    public int ApplicationId { get; set; }
    [Display(Name = "Project"), Required(ErrorMessage = "Enter the project."), StringLength(150)] public string? Project { get; set; }
    [Display(Name = "Why this candidate"), Required(ErrorMessage = "Explain why this candidate is selected."), StringLength(2000)] public string? Justification { get; set; }
}
