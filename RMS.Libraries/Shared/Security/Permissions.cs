namespace RMS.Libraries.Shared.Security;

/// <summary>Codes in permission_master. Add new ones here and in a migration together.</summary>
public static class Permissions
{
    public const string CompaniesView = "companies.view";
    public const string CompaniesManage = "companies.manage";
    public const string DepartmentsView = "departments.view";
    public const string EmployeesView = "employees.view";
    public const string EmployeesManage = "employees.manage";
    public const string UsersView = "users.view";
    public const string UsersManage = "users.manage";
    public const string RolesView = "roles.view";
    public const string RolesManage = "roles.manage";
    public const string AuditView = "audit.view";
    public const string RequisitionsRaise = "requisitions.raise";
    public const string RequisitionsView = "requisitions.view";
    public const string RequisitionsManage = "requisitions.manage";
    public const string BudgetsView = "budgets.view";
    public const string ApprovalsView = "approvals.view";
    public const string ApprovalsManage = "approvals.manage";
    public const string WorkflowsView = "workflows.view";
    public const string WorkflowsManage = "workflows.manage";
    public const string JobsView = "jobs.view";
    public const string JobsManage = "jobs.manage";
    public const string JobsRecruit = "jobs.recruit";
    public const string CandidatesView = "candidates.view";
    public const string CandidatesManage = "candidates.manage";
    public const string CandidatesCtc = "candidates.ctc";
    public const string CandidatesResolve = "candidates.resolve";
    public const string ApplicationsView = "applications.view";
    public const string ApplicationsManage = "applications.manage";
    public const string ApplicationsSelect = "applications.select";
    public const string ApplicationsOverride = "applications.override";
    public const string InterviewsView = "interviews.view";
    public const string InterviewSetupView = "interview-setup.view";
    public const string InterviewSetupManage = "interview-setup.manage";
    public const string PrivacyView = "privacy.view";
    public const string PrivacyManage = "privacy.manage";
    public const string DocumentsView = "documents.view";
    public const string DocumentsManage = "documents.manage";
    public const string DocumentsVerify = "documents.verify";
    public const string DocumentsConfidential = "documents.confidential";
    public const string CompensationView = "compensation.view";
    public const string CompensationManage = "compensation.manage";
    public const string OffersView = "offers.view";
    public const string OffersManage = "offers.manage";
    public const string LetterTemplatesView = "letter-templates.view";
    public const string LetterTemplatesManage = "letter-templates.manage";
    public const string BgvView = "bgv.view";
    public const string BgvManage = "bgv.manage";
    public const string BgvException = "bgv.exception";
    public const string JoiningView = "joining.view";
    public const string JoiningManage = "joining.manage";
    public const string JoiningOverride = "joining.override";
    public const string ReportsView = "reports.view";
    public const string CostsView = "costs.view";
    public const string CostsManage = "costs.manage";
}
