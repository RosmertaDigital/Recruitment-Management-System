using System.IO.Compression;
using System.Text;
using RMS.Libraries.Approvals;
using RMS.Libraries.Files;
using RMS.Libraries.Jobs;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;

namespace RMS.Tests;

/// <summary>The rules of Phase 2 that need no database.</summary>
public sealed class HiringRuleTests
{
    // ---------------------------------------------------------------- who approves
    private static WorkflowStep Step(bool all, params (string Fact, string Op, string Value)[] conditions) =>
        new() { MatchAll = all, Conditions = conditions.Select(c => new WorkflowCondition { FactCode = c.Fact, Operator = c.Op, ComparedValue = c.Value }).ToList() };

    private static readonly WorkflowStep Management = Step(false, ("hiring_type", "=", "New"), ("days_after_lwd", ">", "30"));

    [Theory]
    [InlineData("New", null, true)]
    [InlineData("Replacement", -10, false)] // Raised before the person leaves.
    [InlineData("Replacement", 0, false)]
    [InlineData("Replacement", 30, false)] // Day 30 still counts as within 30 days.
    [InlineData("Replacement", 31, true)]
    public void Management_joins_for_new_positions_and_after_30_days(string type, int? daysAfter, bool expected)
    {
        var raised = new DateOnly(2026, 12, 23);
        DateOnly? last = daysAfter is { } days ? raised.AddDays(-days) : null;
        var facts = new Dictionary<string, object?> { ["hiring_type"] = type, ["days_after_lwd"] = RequisitionRules.DaysAfterLastWorkingDate(type, last, raised) };
        Assert.Equal(expected, ApprovalRules.Applies(Management, facts));
    }

    [Theory]
    [InlineData("=", "5", true)]
    [InlineData("<>", "5", false)]
    [InlineData(">", "4.5", true)]
    [InlineData(">=", "5", true)]
    [InlineData("<", "5", false)]
    [InlineData("<=", "5", true)]
    public void Numbers_are_compared_as_numbers(string op, string value, bool expected) =>
        Assert.Equal(expected, ApprovalRules.Applies(Step(false, ("vacancies", op, value)), new Dictionary<string, object?> { ["vacancies"] = 5 }));

    [Fact]
    public void Conditions_combine_with_any_or_all()
    {
        var facts = new Dictionary<string, object?> { ["hiring_type"] = "New", ["vacancies"] = 2 };
        (string, string, string)[] conditions = [("hiring_type", "=", "New"), ("vacancies", ">", "10")];
        Assert.True(ApprovalRules.Applies(Step(false, conditions), facts));
        Assert.False(ApprovalRules.Applies(Step(true, conditions), facts));
        Assert.True(ApprovalRules.Applies(Step(true), facts));
        Assert.False(ApprovalRules.Applies(Step(false, ("unknown", "<>", "1")), facts));
    }

    // ---------------------------------------------------------------- defining a workflow
    private static readonly ApprovalWorkflowType Type = ApprovalWorkflowTypes.Find(ApprovalWorkflowTypes.Requisition);
    private static WorkflowStepForm StepForm(int no, string name, params WorkflowConditionForm[] conditions) => new() { StepNo = no, StepName = name, ApproverType = ApproverTypes.DepartmentHead, Conditions = [.. conditions] };

    [Fact]
    public void Steps_are_renumbered_and_equal_numbers_stay_parallel()
    {
        var steps = WorkflowService.Validate(Type, new WorkflowForm { Steps = [StepForm(10, "A"), StepForm(20, "B"), StepForm(20, "C"), StepForm(5, "D")] });
        Assert.Equal([2, 3, 3, 1], steps.Select(s => s.StepNo));
    }

    [Theory]
    [InlineData("hiring_type", "=", "new position", null)]
    [InlineData("hiring_type", ">", "New", "is\" or")]
    [InlineData("hiring_type", "=", "Internship", "must be one of")]
    [InlineData("vacancies", ">", "ten", "Enter a number")]
    [InlineData("vacancies", ">", "", "Enter the value")]
    [InlineData("salary", ">", "1", "listed conditions")]
    [InlineData("vacancies", "LIKE", "1", "how to compare")]
    public void Conditions_are_checked(string fact, string op, string value, string? error)
    {
        var form = new WorkflowForm { Steps = [StepForm(1, "Always"), StepForm(2, "Sometimes", new WorkflowConditionForm { FactCode = fact, Operator = op, ComparedValue = value })] };
        if (error is null) Assert.Equal("New", WorkflowService.Validate(Type, form)[1].Conditions[0].ComparedValue);
        else Assert.Contains(error, Assert.Throws<BusinessRuleException>(() => WorkflowService.Validate(Type, form)).Message);
    }

    [Fact]
    public void A_workflow_that_could_approve_nothing_is_refused()
    {
        Assert.Throws<BusinessRuleException>(() => WorkflowService.Validate(Type, new WorkflowForm()));
        var conditional = StepForm(1, "Only", new WorkflowConditionForm { FactCode = "vacancies", Operator = ">", ComparedValue = "5" });
        Assert.Contains("always apply", Assert.Throws<BusinessRuleException>(() => WorkflowService.Validate(Type, new WorkflowForm { Steps = [conditional] })).Message);
        var halfEscalation = StepForm(1, "Only");
        halfEscalation.EscalationDays = 5;
        Assert.Throws<BusinessRuleException>(() => WorkflowService.Validate(Type, new WorkflowForm { Steps = [halfEscalation] }));
    }

    // ---------------------------------------------------------------- requisition and job state
    [Theory]
    [InlineData(3, 0, 0, 0, "Approved")]
    [InlineData(1, 2, 0, 0, "Approved")]
    [InlineData(2, 0, 1, 0, "PartlyClosed")]
    [InlineData(2, 0, 0, 1, "PartlyClosed")]
    [InlineData(0, 1, 2, 0, "PartlyClosed")] // An accepted offer may still fall through.
    [InlineData(0, 0, 2, 1, "Closed")]
    [InlineData(0, 0, 0, 3, "Closed")]
    public void Requisition_status_follows_its_vacancies(int open, int reserved, int filled, int closed, string expected) =>
        Assert.Equal(expected, RequisitionRules.StatusOf(new VacancyCounts { Open = open, Reserved = reserved, Filled = filled, Closed = closed }));

    [Fact]
    public void Jobs_only_move_along_the_agreed_path()
    {
        var all = JobStatus.Display.Keys;
        var allowed = all.SelectMany(f => all.Where(t => JobStatus.CanMove(f, t)).Select(t => $"{f}>{t}")).ToHashSet();
        Assert.Equal(["Closed>Open", "Draft>Cancelled", "Draft>Open", "OnHold>Cancelled", "OnHold>Closed", "OnHold>Open", "Open>Cancelled", "Open>Closed", "Open>OnHold"], allowed.Order(StringComparer.Ordinal));
        Assert.False(JobStatus.NeedsReason("Draft", "Open"));
        Assert.True(JobStatus.NeedsReason("Closed", "Open"));
        Assert.True(JobStatus.NeedsReason("Open", "OnHold"));
    }

    [Fact]
    public void An_empty_draft_lists_what_is_missing()
    {
        var fields = RequisitionRules.Missing(new RequisitionForm { HiringType = "Replacement" }, hasFile: false).Select(m => m.Field).ToList();
        Assert.Equal(["ReplacedEmployeeId", "LocationId", "EmploymentTypeId", "BudgetCtc", "MinExperience", "Qualification", "Skills", "JobDescription", "Justification"], fields);
        Assert.DoesNotContain("JobDescription", RequisitionRules.Missing(new RequisitionForm(), hasFile: true).Select(m => m.Field));
    }

    [Fact]
    public void Money_is_grouped_the_indian_way()
    {
        Assert.Equal("₹12,50,000", Money.Format(1_250_000m));
        Assert.Equal("Not set", Money.Format(null));
        Assert.Equal("1200000", Money.Plain(1200000.00m)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---------------------------------------------------------------- files
    public static byte[] Docx(params string[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create)) foreach (var entry in entries) zip.CreateEntry(entry);
        return stream.ToArray();
    }

    [Fact]
    public void File_content_must_match_the_extension()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7 ...");
        Assert.True(FileStore.IsGenuine(".pdf", pdf));
        Assert.False(FileStore.IsGenuine(".pdf", "MZ program"u8.ToArray()));
        Assert.False(FileStore.IsGenuine(".docx", pdf));
        Assert.True(FileStore.IsGenuine(".docx", Docx("word/document.xml")));
        Assert.False(FileStore.IsGenuine(".docx", Docx("xl/workbook.xml")));
        Assert.False(FileStore.IsGenuine(".docx", Docx("word/document.xml", "word/vbaProject.bin"))); // Macros.
    }
}
