namespace RMS.Libraries.OrganizationMaster;

public enum MasterFieldType { Text, LongText, Number, Percent, Choice, BusinessUnit, Employee }

/// <summary>A column a master has besides code, name and status.</summary>
public sealed record MasterField(string Column, string Label, MasterFieldType Type, int MaxLength = 0, string? Hint = null,
    IReadOnlyDictionary<string, string>? Choices = null, bool Required = false)
{
    /// <summary>Joins that turn a stored id into the name shown in lists and the audit trail.</summary>
    public string DisplaySql => Type switch
    {
        MasterFieldType.BusinessUnit => $"(SELECT b.business_unit_name FROM business_unit_master b WHERE b.business_unit_id = m.{Column})",
        MasterFieldType.Employee => $"(SELECT e.employee_name || ' (' || e.employee_code || ')' FROM employee_master e WHERE e.employee_id = m.{Column})",
        _ => $"m.{Column}::text"
    };
}

/// <summary>
/// Describes one simple master. They behave identically apart from these values, so they
/// share one service and one page. All SQL identifiers come from the constants below, never from a request.
/// </summary>
public sealed record MasterDefinition(string Slug, string Prefix, string Singular, string Plural, string Icon, string Summary, bool AllowsShared)
{
    public MasterField[] Fields { get; init; } = [];

    /// <summary>Records that stop deactivation: a count query using @Id, and what it counts.</summary>
    public (string Sql, string Label)[] UsedBy { get; init; } = [];

    /// <summary>A rule across fields: gets code and values, returns the field and message when it is broken.</summary>
    public Func<string, IReadOnlyDictionary<string, string?>, (string Column, string Message)?>? Check { get; init; }

    /// <summary>The "how much is it used" column of the list. The count query sees the master as m.</summary>
    public string UsageLabel { get; init; } = "Employees";
    public string UsageSql { get; init; } = $"SELECT count(*) FROM employee_master e WHERE e.{Prefix}_id = m.{Prefix}_id AND e.company_id = @CompanyId AND e.is_active";

    public string Table =>$"{Prefix}_master";
    public string IdColumn => $"{Prefix}_id";
    public string CodeColumn => $"{Prefix}_code";
    public string NameColumn => $"{Prefix}_name";
    public string ViewPermission => $"{Slug}.view";
    public string ManagePermission => $"{Slug}.manage";
}

/// <summary>The category of a document decides who may open it.</summary>
public static class DocumentCategories
{
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["Photo"] = "Photograph", ["Identity"] = "Identity and address", ["Education"] = "Education", ["Employment"] = "Employment", ["Salary"] = "Salary", ["Bank"] = "Bank", ["Other"] = "Other"
    };

    public static bool IsConfidential(string category) => category is not ("Photo" or "Education" or "Employment" or "Other");
}

public static class SalaryComponentNames
{
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string> { ["Earning"] = "Paid every month", ["Employer"] = "Employer contribution", ["Variable"] = "Variable pay" };
    public static readonly IReadOnlyDictionary<string, string> Calculations = new Dictionary<string, string>
    {
        ["CtcPercent"] = "Percent of CTC", ["BasicPercent"] = "Percent of basic salary", ["Balance"] = "What is left of the CTC", ["Manual"] = "Entered by hand"
    };

    public static (string, string)? Check(string code, IReadOnlyDictionary<string, string?> values)
    {
        var (calculation, hasRate) = (values.GetValueOrDefault("calculation"), !string.IsNullOrWhiteSpace(values.GetValueOrDefault("rate")));
        var needsRate = calculation is "CtcPercent" or "BasicPercent";
        if (needsRate && !hasRate) return ("rate", "Enter the percentage.");
        if (!needsRate && hasRate) return ("rate", "Leave this empty unless the component is a percentage.");
        if (code == "BASIC" && calculation == "BasicPercent") return ("calculation", "Basic salary cannot be a percentage of itself.");
        return null;
    }
}

public static class MasterDefinitions
{
    private static (string, string)[] Employees(string column) =>
    [
        ($"SELECT count(*) FROM employee_master WHERE {column} = @Id AND is_active", "active employee(s)"),
        ($"SELECT count(*) FROM requisition WHERE {column} = @Id AND status IN ('Pending', 'Clarification', 'Approved', 'PartlyClosed')", "requisition(s) in progress")
    ];

    public static readonly MasterDefinition[] All =
    [
        new("business-units", "business_unit", "Business unit", "Business units", "briefcase-business",
            "Divisions of the company that own cost centres and positions.", AllowsShared: false)
        {
            UsedBy = [.. Employees("business_unit_id"), ("SELECT count(*) FROM cost_centre_master WHERE business_unit_id = @Id AND is_active", "active cost centre(s)")]
        },
        new("cost-centres", "cost_centre", "Cost centre", "Cost centres", "wallet",
            "Where the cost of a position is booked.", AllowsShared: false)
        {
            Fields = [new("business_unit_id", "Business unit", MasterFieldType.BusinessUnit)],
            UsedBy = Employees("cost_centre_id")
        },
        new("departments", "department", "Department", "Departments", "network",
            "Teams that raise requisitions, and the head who approves them.", AllowsShared: false)
        {
            Fields = [new("head_employee_id", "Department head", MasterFieldType.Employee, Hint: "Approves requisitions raised for this department.")],
            UsedBy = Employees("department_id")
        },
        new("designations", "designation", "Designation", "Designations", "badge-check",
            "Job titles used for employees and open positions.", AllowsShared: true)
        {
            UsedBy = Employees("designation_id")
        },
        new("grades", "grade", "Employee grade", "Employee grades", "layers",
            "Seniority levels. The band drives E and M reporting.", AllowsShared: true)
        {
            Fields =
            [
                new("grade_band", "Band", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["E"] = "E band", ["M"] = "M band" },
                    Hint: "Used for closure reporting by band."),
                new("grade_rank", "Rank", MasterFieldType.Number, Hint: "1 is the most junior.")
            ],
            UsedBy = Employees("grade_id")
        },
        new("locations", "location", "Location", "Locations", "map-pin",
            "Offices and sites where people work.", AllowsShared: true)
        {
            Fields =
            [
                new("city", "City", MasterFieldType.Text, 100),
                new("state", "State", MasterFieldType.Text, 100),
                new("address", "Address", MasterFieldType.LongText, 500)
            ],
            UsedBy = Employees("location_id")
        },
        new("employment-types", "employment_type", "Employment type", "Employment types", "file-badge",
            "How people are engaged, such as permanent or contract.", AllowsShared: true)
        {
            UsedBy = Employees("employment_type_id")
        },
        new("job-descriptions", "job_description", "Job description", "Job descriptions", "file-text",
            "Standard text to start a requisition from. Changing it never changes existing requisitions.", AllowsShared: true)
        {
            Fields =
            [
                new("description", "Description", MasterFieldType.LongText, 8000, Required: true),
                new("qualification", "Qualification", MasterFieldType.Text, 300),
                new("skills", "Skills", MasterFieldType.Text, 500, Hint: "Separate with commas.")
            ],
            UsageLabel = "Requisitions", UsageSql = "SELECT count(*) FROM requisition r WHERE r.job_description_id = m.job_description_id AND r.company_id = @CompanyId"
        },
        new("recruitment-sources", "recruitment_source", "Recruitment source", "Recruitment sources", "megaphone",
            "Where candidates come from, such as Naukri or a referral.", AllowsShared: true)
        {
            UsageLabel = "Jobs", UsageSql = "SELECT count(*) FROM job_source s JOIN job j USING (job_id) WHERE s.recruitment_source_id = m.recruitment_source_id AND j.company_id = @CompanyId",
            UsedBy = [("SELECT count(*) FROM job_source JOIN job USING (job_id) WHERE recruitment_source_id = @Id AND status IN ('Draft', 'Open', 'OnHold')", "job(s) in progress")]
        },
        new("skills", "skill", "Skill", "Skills", "tag",
            "Skills of candidates. New ones are added while recruiters type.", AllowsShared: true)
        {
            UsageLabel = "Candidates", UsageSql = "SELECT count(*) FROM candidate_skill s WHERE s.skill_id = m.skill_id AND s.company_id = @CompanyId"
        },
        new("closing-reasons", "closing_reason", "Closing reason", "Closing reasons", "list-checks",
            "Why applications are rejected or withdrawn.", AllowsShared: true)
        {
            Fields =
            [
                new("used_for", "Used for", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["Rejected"] = "Rejection by us", ["Withdrawn"] = "Withdrawal by the candidate" }, Required: true)
            ],
            UsageLabel = "Applications", UsageSql = "SELECT count(*) FROM application a WHERE a.closing_reason_id = m.closing_reason_id AND a.company_id = @CompanyId"
        },
        new("evaluation-criteria", "evaluation_criterion", "Scorecard criterion", "Scorecard criteria", "clipboard-check",
            "What interviewers rate from 1 to 5. Submitted scorecards never change.", AllowsShared: true)
        {
            Fields =
            [
                new("round_type", "Asked in", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["Technical"] = "Technical rounds", ["Managerial"] = "Managerial rounds", ["HR"] = "HR rounds" },
                    Hint: "Leave empty to ask in every round.")
            ],
            UsageLabel = "Ratings", UsageSql = "SELECT count(*) FROM interview_feedback_score s JOIN interview_feedback f USING (feedback_id) JOIN interview i USING (interview_id) WHERE s.evaluation_criterion_id = m.evaluation_criterion_id AND i.company_id = @CompanyId"
        },
        new("document-types", "document_type", "Document type", "Document types", "file-text",
            "What selected candidates have to upload. Changes apply to candidates selected from now on.", AllowsShared: true)
        {
            Fields =
            [
                new("category", "Category", MasterFieldType.Choice, Choices: DocumentCategories.Names, Required: true, Hint: "Identity, salary and bank documents can be opened only with access to confidential documents."),
                new("asked_at", "Asked for", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["Selection"] = "After selection", ["PreJoining"] = "Before joining" }, Required: true),
                new("requirement", "Requirement", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["Required"] = "Required", ["Optional"] = "Optional" }, Required: true),
                new("instructions", "Instructions for the candidate", MasterFieldType.LongText, 300)
            ],
            UsageLabel = "Applications", UsageSql = "SELECT count(*) FROM application_document x WHERE x.document_type_id = m.document_type_id AND x.company_id = @CompanyId"
        },
        new("salary-components", "salary_component", "Salary component", "Salary components", "indian-rupee",
            "How a yearly CTC is divided. Existing salary proposals never change.", AllowsShared: true)
        {
            Fields =
            [
                new("component_kind", "Kind", MasterFieldType.Choice, Choices: SalaryComponentNames.Kinds, Required: true),
                new("calculation", "Calculated as", MasterFieldType.Choice, Choices: SalaryComponentNames.Calculations, Required: true, Hint: "Percentages of basic salary use the component with the code BASIC."),
                new("rate", "Percent", MasterFieldType.Percent, Hint: "Only for percentages, for example 4.81."),
                new("display_order", "Position in the list", MasterFieldType.Number, Required: true)
            ],
            Check = SalaryComponentNames.Check,
            UsageLabel = "Proposals", UsageSql = "SELECT count(DISTINCT p.proposal_id) FROM salary_proposal_line l JOIN salary_proposal p USING (proposal_id) WHERE upper(l.component_code) = upper(m.salary_component_code) AND p.company_id = @CompanyId"
        },
        new("verification-checks", "verification_check", "Verification check", "Verification checks", "shield-check",
            "What background verification looks at.", AllowsShared: true)
        {
            Fields = [new("applies", "Used", MasterFieldType.Choice, Choices: new Dictionary<string, string> { ["Always"] = "For every candidate", ["OnRequest"] = "Only when added" }, Required: true)],
            UsageLabel = "Candidates", UsageSql = "SELECT count(*) FROM background_check_item x WHERE x.verification_check_id = m.verification_check_id AND x.company_id = @CompanyId"
        },
        new("joining-tasks", "joining_task", "Checklist item", "Joining checklist", "list-checks",
            "What is prepared before a new colleague arrives. Changes apply to offers accepted from now on.", AllowsShared: true)
        {
            Fields = [new("responsible", "Done by", MasterFieldType.Text, 100, Hint: "For example IT or Administration.")],
            UsageLabel = "Joiners", UsageSql = "SELECT count(*) FROM joining_item x JOIN joining g USING (joining_id) WHERE x.item_name = m.joining_task_name AND g.company_id = @CompanyId"
        },
        new("cost-types", "cost_type", "Cost type", "Cost types", "wallet",
            "Kinds of recruitment cost, such as agency fees.", AllowsShared: true)
        {
            UsageLabel = "Costs", UsageSql = "SELECT count(*) FROM recruitment_cost x WHERE x.cost_type_id = m.cost_type_id AND x.company_id = @CompanyId AND x.removed_on IS NULL"
        }
    ];

    public static MasterDefinition? Find(string? slug) => All.FirstOrDefault(d => d.Slug == slug);
}
