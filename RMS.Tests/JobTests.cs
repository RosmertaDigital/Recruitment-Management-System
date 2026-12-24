using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Jobs;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;

namespace RMS.Tests;

public sealed class JobTests(RmsApp app) : IClassFixture<RmsApp>
{
    private Task<JobDetail> DetailAsync(TestUser user, int id, string company = "RTL") => app.AsAsync(user, company, s => s.GetRequiredService<JobService>().DetailAsync(id));

    [Fact]
    public async Task A_job_starts_from_its_requisition_and_opens_when_it_is_ready()
    {
        var s = await HiringScene.CreateAsync(app);
        var requisition = await s.ApprovedAsync(3);
        var id = await s.JobAsync(requisition, ready: false);
        var d = await DetailAsync(s.Hr, id);
        Assert.Equal(("Draft", "Build things.", 3, 1_200_000m), (d.Status, d.JobDescription, d.Counts.Approved, d.MaxSalary));
        Assert.Matches(@"^RTL-JOB-\d{4}-\d{4}$", d.JobNo);
        Assert.Equal(2, d.Missing.Count);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.MoveJobAsync(id, "Open"));

        var form = await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<JobService>().GetFormAsync(id, 0));
        var recruiter = await app.CreateUserAsync("RECRUITER", "RTL");
        (form.RecruiterIds, form.SourceIds) = ([recruiter.UserId], [await app.ScalarAsync<int>("SELECT min(recruitment_source_id) FROM recruitment_source_master")]);
        await s.SaveJobAsync(form);
        Assert.Equal(1, await s.NotificationsAsync(recruiter, "Job assigned to you"));
        await s.MoveJobAsync(id, "Open");
        Assert.NotNull((await DetailAsync(recruiter, id)).OpenedOn);

        // An open job may not lose its last recruiter.
        form = await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<JobService>().GetFormAsync(id, 0));
        form.RecruiterIds = [];
        Assert.Equal("RecruiterIds", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SaveJobAsync(form))).Field);
    }

    [Fact]
    public async Task One_requisition_has_one_live_job()
    {
        var s = await HiringScene.CreateAsync(app);
        var requisition = await s.ApprovedAsync();
        var form = await s.JobFormAsync(requisition);
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            try { return await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<JobService>().SaveAsync(new JobForm { RequisitionId = requisition, JobTitle = "J", JobDescription = "D", MinExperience = 1, Qualification = "Q", Skills = "S", MaxSalary = form.MaxSalary })); }
            catch (BusinessRuleException) { return 0; }
        }));
        var id = Assert.Single(results, r => r != 0);
        await s.MoveJobAsync(id, "Cancelled", "Wrong title");
        await s.JobAsync(requisition); // A cancelled job can be replaced.
        var pending = await s.SubmitAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.JobFormAsync(pending));
    }

    [Fact]
    public async Task The_salary_stays_within_the_approved_budget()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.JobFormAsync(await s.ApprovedAsync(budget: 800_000));
        form.MaxSalary = 800_001;
        Assert.Equal("MaxSalary", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SaveJobAsync(form))).Field);
    }

    [Fact]
    public async Task Hold_resume_close_and_reopen_follow_the_vacancies()
    {
        var s = await HiringScene.CreateAsync(app);
        var requisition = await s.ApprovedAsync(2);
        var id = await s.JobAsync(requisition);
        await s.MoveJobAsync(id, "Open");
        Assert.Equal("Reason", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.MoveJobAsync(id, "OnHold"))).Field);
        await s.MoveJobAsync(id, "OnHold", "Budget review");
        await s.MoveJobAsync(id, "Open");
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.MoveJobAsync(id, "Draft", "x"));
        await s.CloseAsync(requisition, 1);
        Assert.Equal("Open", await s.JobStatusAsync(id));
        await s.CloseAsync(requisition, 1); // The last vacancy closes the job.
        Assert.Equal("Closed", await s.JobStatusAsync(id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.MoveJobAsync(id, "Open", "Again"));
        await s.ReopenAsync(requisition, 1);
        Assert.Equal("Closed", await s.JobStatusAsync(id));
        await s.MoveJobAsync(id, "Open", "One more needed");
        Assert.Equal("Open", await s.JobStatusAsync(id));
    }

    [Fact]
    public async Task Recruiters_see_only_their_jobs_and_no_one_sees_another_companys()
    {
        var s = await HiringScene.CreateAsync(app);
        var recruiter = await app.CreateUserAsync("RECRUITER", "RTL");
        var requisition = await s.ApprovedAsync();
        var mine = await s.JobAsync(requisition, recruiter);
        var other = await s.JobAsync(await s.ApprovedAsync());
        await Assert.ThrowsAsync<RecordNotFoundException>(() => DetailAsync(recruiter, other));
        var client = await app.SignInAsync(recruiter);
        var list = await client.TextAsync("/Jobs?PageSize=100");
        Assert.Contains($"/Jobs/Details/{mine}\"", list);
        Assert.DoesNotContain($"/Jobs/Details/{other}\"", list);
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync($"/Jobs/Edit/{mine}"));
        // The requisition itself, with its justification and approvals, is not the recruiter's to read.
        Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync($"/Requisitions/Details/{requisition}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await RmsApp.PostAsync(client, "/Jobs", $"/Jobs/Details/{mine}?handler=Status", ("Form.To", "Open"))).StatusCode);

        var stranger = await app.SignInAsAsync("HR_HEAD", "RAL");
        foreach (var url in new[] { $"/Jobs/Details/{mine}", $"/Jobs/Edit/{mine}", $"/Jobs/Details/{mine}?handler=File", $"/Jobs/Details/{mine}?handler=StatusForm&to=Closed" })
            Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync(url));

        // Someone from another company cannot be assigned.
        var form = await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<JobService>().GetFormAsync(mine, 0));
        form.RecruiterIds = [(await app.CreateUserAsync("RECRUITER", "RAL")).UserId];
        Assert.Equal("RecruiterIds", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SaveJobAsync(form))).Field);
    }

    [Fact]
    public async Task Internal_openings_show_open_jobs_to_everyone_without_the_salary()
    {
        var s = await HiringScene.CreateAsync(app);
        var form = await s.JobFormAsync(await s.ApprovedAsync(budget: 987_654));
        var title = form.JobTitle = RmsApp.Unique("Navigator ");
        (form.IsInternal, form.RecruiterIds, form.SourceIds) = (true, [s.Hr.UserId], [await app.ScalarAsync<int>("SELECT min(recruitment_source_id) FROM recruitment_source_master")]);
        var id = await s.SaveJobAsync(form);
        var employee = await app.SignInAsAsync("INTERVIEWER", "RTL");
        Assert.DoesNotContain(title, await employee.TextAsync("/Jobs/Internal"));
        await s.MoveJobAsync(id, "Open");
        var html = await employee.TextAsync("/Jobs/Internal");
        Assert.Contains(title, html);
        Assert.DoesNotContain("987654", html);
        Assert.DoesNotContain("9,87,654", html);
        Assert.DoesNotContain(title, await (await app.SignInAsAsync("INTERVIEWER", "RAL")).TextAsync("/Jobs/Internal"));
    }

    [Fact]
    public async Task A_source_in_use_stays_on_old_jobs_but_not_on_new_ones()
    {
        var s = await HiringScene.CreateAsync(app);
        var source = await app.ScalarAsync<int>("INSERT INTO recruitment_source_master (recruitment_source_code, recruitment_source_name) VALUES (@n, @n) RETURNING recruitment_source_id", new { n = RmsApp.Unique("SRC") });
        var form = await s.JobFormAsync(await s.ApprovedAsync());
        (form.RecruiterIds, form.SourceIds) = ([s.Hr.UserId], [source]);
        var id = await s.SaveJobAsync(form);
        await app.ExecuteAsync("UPDATE recruitment_source_master SET is_active = false WHERE recruitment_source_id = @source", new { source });
        var edit = await app.AsAsync(s.Hr, "RTL", x => x.GetRequiredService<JobService>().GetFormAsync(id, 0));
        edit.JobTitle = "Renamed";
        await s.SaveJobAsync(edit);
        var second = await s.JobFormAsync(await s.ApprovedAsync());
        second.SourceIds = [source];
        Assert.Equal("SourceIds", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.SaveJobAsync(second))).Field);
    }
}
