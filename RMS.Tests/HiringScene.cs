using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Approvals;
using RMS.Libraries.Jobs;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared.Time;

namespace RMS.Tests;

/// <summary>
/// One department with the people an approval needs, new for every test so tests do not affect each other.
/// The requester reports to the manager; the head runs the department; management holds the role.
/// </summary>
public sealed class HiringScene
{
    public required RmsApp App { get; init; }
    public required string Company { get; init; }
    public int DepartmentId { get; private set; }
    public required string DepartmentCode { get; init; }
    public (TestUser User, int EmployeeId) Requester { get; private set; }
    public (TestUser User, int EmployeeId) Manager { get; private set; }
    public (TestUser User, int EmployeeId) Head { get; private set; }
    public TestUser Management { get; private set; } = null!;
    public TestUser Hr { get; private set; } = null!;

    public static async Task<HiringScene> CreateAsync(RmsApp app, string company = "RTL")
    {
        var code = RmsApp.Unique("DEP");
        var scene = new HiringScene { App = app, Company = company, DepartmentCode = code };
        scene.DepartmentId = await app.ScalarAsync<int>("INSERT INTO department_master (company_id, department_code, department_name) VALUES (@Id, @code, 'Dept ' || @code) RETURNING department_id",
            new { Id = await app.CompanyIdAsync(company), code });
        scene.Head = await scene.PersonAsync("DEPARTMENT_HEAD");
        scene.Manager = await scene.PersonAsync("REPORTING_MANAGER", scene.Head.EmployeeId);
        scene.Requester = await scene.PersonAsync("HIRING_MANAGER", scene.Manager.EmployeeId);
        scene.Management = await app.CreateUserAsync("MANAGEMENT", company);
        scene.Hr = await app.CreateUserAsync("HR_MANAGER", company);
        await app.ExecuteAsync("UPDATE department_master SET head_employee_id = @Id WHERE department_id = @DepartmentId", new { Id = scene.Head.EmployeeId, scene.DepartmentId });
        return scene;
    }

    /// <summary>An employee of the department with a linked login.</summary>
    public async Task<(TestUser User, int EmployeeId)> PersonAsync(string role, int? managerId = null)
    {
        var employee = await App.CreateEmployeeAsync(Company, DepartmentCode, managerId: managerId);
        var user = await App.CreateUserAsync(role, Company);
        await App.ExecuteAsync("UPDATE user_master SET employee_id = @employee WHERE user_id = @UserId", new { employee, user.UserId });
        return (user, employee);
    }

    public static DateOnly Today => IndianTimeZone.Today;

    /// <summary>A complete form for a new position.</summary>
    public async Task<RequisitionForm> FormAsync(int vacancies = 1, decimal budget = 1_200_000) => new()
    {
        RequesterEmployeeId = Requester.EmployeeId, DepartmentId = DepartmentId, DesignationId = await App.DesignationIdAsync(), LocationId = await LocationAsync("GGN"),
        EmploymentTypeId = await App.ScalarAsync<int>("SELECT min(employment_type_id) FROM employment_type_master"), Vacancies = vacancies, BudgetCtc = budget,
        MinExperience = 2, MaxExperience = 5, Qualification = "B.Tech", Skills = "C#, SQL", JobDescription = "Build things.", Justification = "The team is growing."
    };

    public Task<int> LocationAsync(string code) => App.ScalarAsync<int>("SELECT location_id FROM location_master WHERE location_code = @code", new { code });

    /// <summary>A replacement for somebody whose last working date was this many days ago.</summary>
    public async Task<RequisitionForm> ReplacementAsync(int daysAgo)
    {
        var form = await FormAsync();
        (form.HiringType, form.ReplacedEmployeeId, form.LastWorkingDate) = (HiringTypes.Replacement, await App.CreateEmployeeAsync(Company, DepartmentCode), Today.AddDays(-daysAgo));
        return form;
    }

    public Task<int> SaveAsync(TestUser user, RequisitionForm form, bool submit = true) => App.AsAsync(user, Company, s => s.GetRequiredService<RequisitionService>().SaveAsync(form, null, submit));
    public async Task<int> SubmitAsync(RequisitionForm? form = null) => await SaveAsync(Requester.User, form ?? await FormAsync());

    public Task<RequisitionDetail> DetailAsync(TestUser user, int id) => App.AsAsync(user, Company, s => s.GetRequiredService<RequisitionService>().DetailAsync(id));
    public Task<RequisitionDetail> DetailAsync(int id) => DetailAsync(Hr, id);

    /// <summary>Decides whatever step of the requisition, or of its amendment, waits for this user.</summary>
    public Task DecideAsync(TestUser user, int id, ApprovalDecision decision = ApprovalDecision.Approve, string? comments = null) => App.AsAsync(user, Company, async s =>
    {
        var task = (await s.GetRequiredService<RequisitionService>().DetailAsync(id)).MyTaskId;
        Assert.NotNull(task);
        await s.GetRequiredService<ApprovalService>().DecideAsync(task.Value, decision, comments);
    });

    public async Task ApproveAllAsync(int id)
    {
        await DecideAsync(Manager.User, id);
        await DecideAsync(Head.User, id);
        await DecideAsync(Management, id);
    }

    public async Task<int> ApprovedAsync(int vacancies = 1, decimal budget = 1_200_000)
    {
        var id = await SubmitAsync(await FormAsync(vacancies, budget));
        await ApproveAllAsync(id);
        return id;
    }

    public async Task<AmendmentForm> AmendmentAsync(int id)
    {
        var form = await App.AsAsync(Hr, Company, s => s.GetRequiredService<RequisitionAmendmentService>().GetFormAsync(id));
        form.Reason ??= "The need changed.";
        return form;
    }

    public Task AmendAsync(AmendmentForm form, TestUser? user = null) => App.AsAsync(user ?? Hr, Company, s => s.GetRequiredService<RequisitionAmendmentService>().SubmitAsync(form));
    public Task CloseAsync(int id, int count) => App.AsAsync(Hr, Company, s => s.GetRequiredService<RequisitionService>().CloseAsync(new VacancyChangeForm { RequisitionId = id, Vacancies = count, Reason = "Not needed" }));
    public Task ReopenAsync(int id, int count) => App.AsAsync(Hr, Company, s => s.GetRequiredService<RequisitionService>().ReopenAsync(new VacancyChangeForm { RequisitionId = id, Vacancies = count, Reason = "Needed again" }));

    // ---------------------------------------------------------------- jobs
    public Task<JobForm> JobFormAsync(int requisitionId) => App.AsAsync(Hr, Company, s => s.GetRequiredService<JobService>().GetFormAsync(0, requisitionId));

    /// <summary>A draft job; with a recruiter and a source unless told otherwise.</summary>
    public async Task<int> JobAsync(int requisitionId, TestUser? recruiter = null, bool ready = true)
    {
        var form = await JobFormAsync(requisitionId);
        if (ready)
        {
            form.RecruiterIds = [(recruiter ?? Hr).UserId];
            form.SourceIds = [await App.ScalarAsync<int>("SELECT min(recruitment_source_id) FROM recruitment_source_master")];
        }
        return await SaveJobAsync(form);
    }

    public Task<int> SaveJobAsync(JobForm form) => App.AsAsync(Hr, Company, s => s.GetRequiredService<JobService>().SaveAsync(form));
    public Task MoveJobAsync(int jobId, string to, string? reason = null) => App.AsAsync(Hr, Company, s => s.GetRequiredService<JobService>().ChangeStatusAsync(new JobStatusForm { JobId = jobId, To = to, Reason = reason }));
    public Task<string> JobStatusAsync(int jobId) => App.ScalarAsync<string>("SELECT status FROM job WHERE job_id = @jobId", new { jobId });
    public Task<string> StatusAsync(int id) => App.ScalarAsync<string>("SELECT status FROM requisition WHERE requisition_id = @id", new { id });
    public Task<int> NotificationsAsync(TestUser user, string title) => App.ScalarAsync<int>("SELECT count(*) FROM notification WHERE user_id = @UserId AND title = @title", new { user.UserId, title });
}
