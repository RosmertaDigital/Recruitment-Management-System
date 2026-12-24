using System.Net;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared;

namespace RMS.Tests;

public sealed class ReportTests(RmsApp app) : IClassFixture<RmsApp>
{
    private static DateOnly Today => OfferScene.Today;

    private Task<ReportResult> RunAsync(TestUser user, string slug, int? department = null, DateOnly? from = null, DateOnly? to = null, string company = "RTL") =>
        app.AsAsync(user, company, s => s.GetRequiredService<ReportService>().RunAsync(slug, new ReportQuery { DepartmentId = department, From = from, To = to }));

    /// <summary>The value of a column in the row whose first column has this text.</summary>
    private static object? Cell(ReportResult r, string row, string column)
    {
        var at = Array.FindIndex(r.Report.Columns, c => c.Name == column);
        Assert.True(at >= 0, column);
        return r.Rows.Single(x => (string?)x[0] == row)[at];
    }
    private static decimal Number(ReportResult r, string row, string column) => Convert.ToDecimal(Cell(r, row, column));

    // ---------------------------------------------------------------- figures
    [Fact]
    public async Task The_figures_follow_one_hire_from_the_requisition_to_the_first_day()
    {
        var s = await OfferScene.CreateAsync(app, vacancies: 4);
        var (joined, waiting, noShow) = (await s.AcceptedAsync(), await s.ApprovedAsync(), await s.AcceptedAsync());
        await s.Ats.ApplyAsync();
        await s.ReleasedAsync(waiting);
        await s.VerifyAllAsync(joined);
        await s.JoinAsync(joined);
        await s.DueAsync(noShow);
        await s.NoShowAsync(noShow);
        var (department, name) = (s.Ats.Hiring.DepartmentId, "Dept " + s.Ats.Hiring.DepartmentCode);
        Task<ReportResult> Run(string slug) => RunAsync(s.HrHead, slug, department);

        var vacancies = await Run("vacancies");
        Assert.Equal((4m, 1m, 0m, 3m), (Number(vacancies, name, "Approved"), Number(vacancies, name, "Joined"), Number(vacancies, name, "Offer accepted"), Number(vacancies, name, "Open")));
        Assert.Equal(0.25m, Cell(vacancies, name, "Filled"));
        Assert.Null(vacancies.Totals); // One row needs no total.
        Assert.Equal(["Joined", "Offer accepted", "Open", "Closed"], vacancies.Chart!.Series.Select(x => x.Name));

        var ageing = await Run("ageing");
        Assert.Equal((3m, 0m, 2m), (Convert.ToDecimal(ageing.Rows.Single()[6]), Convert.ToDecimal(ageing.Rows.Single()[5]), Convert.ToDecimal(ageing.Rows.Single()[8])));
        Assert.Equal(["0 to 30 days", "31 to 60 days", "61 to 90 days", "Over 90 days"], ageing.Chart!.Labels);
        Assert.Equal([3, 0, 0, 0], ageing.Chart.Series[0].Values);

        var funnel = await Run("funnel");
        Assert.Equal([4, 3, 3, 3, 3, 3, 2, 1], funnel.Rows.Select(r => Convert.ToInt32(r[1])));
        Assert.Equal(0.5m, Cell(funnel, "Joined", "Of the stage before"));
        Assert.Equal(0.25m, Cell(funnel, "Joined", "Of all applications"));

        var stages = await Run("stages");
        Assert.Equal((1m, 1m, 1m, 1m), (Number(stages, "Applied", "Applications"), Number(stages, "LOI released", "Applications"), Number(stages, "Joined", "Applications"), Number(stages, "Withdrawn", "Applications")));
        Assert.Equal(4m, stages.Totals![1]);

        var sources = await Run("sources");
        Assert.Equal((4m, 3m, 3m, 2m, 1m, 0.25m), (Convert.ToDecimal(sources.Rows.Single()[1]), Convert.ToDecimal(sources.Rows[0][2]), Convert.ToDecimal(sources.Rows[0][3]), Convert.ToDecimal(sources.Rows[0][4]), Convert.ToDecimal(sources.Rows[0][5]), (decimal)sources.Rows[0][7]!));

        var recruiters = await Run("recruiters");
        Assert.Equal([1, 4, 3, 3, 2, 1, 0], recruiters.Rows.Single().Skip(1).Select(Convert.ToInt32));

        var offers = await Run("offers");
        Assert.Equal((2m, 2m, 1m, 1m, 0.5m), (Number(offers, name, "Offers released"), Number(offers, name, "Accepted"), Number(offers, name, "Joined"), (decimal)Cell(offers, name, "Offer acceptance")!, (decimal)Cell(offers, name, "Offer to joining")!));

        var backouts = await Run("backouts");
        Assert.Equal([0, 0, 0, 1, 1], backouts.Rows.Single().Skip(1).Select(Convert.ToInt32));

        var ctc = await Run("ctc");
        Assert.Equal(2, ctc.Rows.Count);
        Assert.Equal((2_400_000m, 2_000_000m, -400_000m), ((decimal)ctc.Totals![5]!, (decimal)ctc.Totals[6]!, (decimal)ctc.Totals[7]!));
        Assert.Equal("83.3%", ReportResult.Format(ctc.Report.Columns[8], ctc.Totals[8]));

        var grades = await Run("grades");
        Assert.Equal(("No band", "No grade"), (grades.Rows.Single()[0], grades.Rows[0][1]));
        Assert.Single((await Run("joiners")).Rows);

        var steps = (await Run("turnaround")).Rows.Select(r => (string)r[0]!).ToList();
        foreach (var step in new[] { "Requisition approval", "Waiting for screening", "Resume screening", "HR screening", "Interviews", "Final selection", "Salary approval", "Approval of the hire", "Answer to the LOI", "Answer to the offer letter", "Offer accepted to first working day", "Application to first working day", "Requisition approved to first working day" })
            Assert.Contains(step, steps);

        var overview = await app.AsAsync(s.HrHead, "RTL", x => x.GetRequiredService<ReportService>().OverviewAsync(new ReportQuery { DepartmentId = department }));
        Assert.Equal((3, 0, 1, 2, 2, 1), (overview.OpenVacancies, overview.OldVacancies, overview.Joiners, overview.OffersReleased, overview.OffersAccepted, overview.OffersJoined));
        // Recruitment overview counts the same people.
        Assert.Equal(1, (await app.AsAsync(s.Ats.Recruiter, "RTL", x => x.GetRequiredService<RecruitmentDashboardService>().FunnelAsync())).Single(f => f.Name == "Joined").Count);
    }

    [Fact]
    public async Task Ageing_and_period_look_at_the_right_days()
    {
        var s = await HiringScene.CreateAsync(app);
        var id = await s.ApprovedAsync(2);
        await app.ExecuteAsync("UPDATE requisition SET approved_on = now() - interval '70 days' WHERE requisition_id = @id", new { id });
        var hr = await app.CreateUserAsync("HR_HEAD", "RTL");
        Assert.Equal([0, 0, 2, 0], (await RunAsync(hr, "ageing", s.DepartmentId)).Chart!.Series[0].Values);
        Assert.Empty((await RunAsync(hr, "vacancies", s.DepartmentId, Today.AddDays(-30))).Rows);
        Assert.Single((await RunAsync(hr, "vacancies", s.DepartmentId, Today.AddDays(-70), Today.AddDays(-70))).Rows);
        Assert.Empty((await RunAsync(hr, "vacancies", s.DepartmentId, Today.AddDays(-80), Today.AddDays(-71))).Rows);
        Assert.Equal("To", (await Assert.ThrowsAsync<BusinessRuleException>(() => RunAsync(hr, "vacancies", null, Today, Today.AddDays(-1)))).Field);
    }

    // ---------------------------------------------------------------- access
    [Fact]
    public async Task Reports_stay_within_the_company_and_the_departments_of_the_reader()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.VerifyAllAsync(id);
        await s.JoinAsync(id);
        await s.CostAsync(5000, s.Ats.JobId);
        var name = "Dept " + s.Ats.Hiring.DepartmentCode;
        // RDSL is never used in this class, so anything found there comes from another company.
        var (other, limited) = (await app.CreateUserAsync("HR_HEAD", "RDSL"), await app.CreateUserAsync("HR_HEAD", "RTL", "IT"));
        foreach (var report in ReportDefinitions.All)
        {
            Assert.DoesNotContain((await RunAsync(other, report.Slug, company: "RDSL")).Rows, _ => report.Slug != "funnel");
            Assert.DoesNotContain((await RunAsync(other, report.Slug, s.Ats.Hiring.DepartmentId, company: "RDSL")).Rows, _ => report.Slug != "funnel");
            Assert.DoesNotContain((await RunAsync(limited, report.Slug)).Rows, _ => report.Slug != "funnel");
            Assert.DoesNotContain((await RunAsync(limited, report.Slug, s.Ats.Hiring.DepartmentId)).Rows, _ => report.Slug != "funnel");
            // The same filter does find the data for somebody who may see it. Nothing is open or backed out here.
            if (report.Slug is not ("ageing" or "backouts")) Assert.NotEmpty((await RunAsync(s.HrHead, report.Slug, s.Ats.Hiring.DepartmentId)).Rows);
        }
        Assert.All((await RunAsync(other, "funnel", company: "RDSL")).Rows, r => Assert.Equal(0, Convert.ToInt32(r[1])));
        Assert.Contains((await RunAsync(s.HrHead, "vacancies")).Rows, r => (string?)r[0] == name);
    }

    [Fact]
    public async Task Group_reports_add_up_the_companies_the_reader_may_see_and_no_others()
    {
        var (first, second) = (await OfferScene.CreateAsync(app), await OfferScene.CreateAsync(app, company: "RAL"));
        foreach (var s in new[] { first, second })
        {
            var id = await s.AcceptedAsync();
            await s.VerifyAllAsync(id);
            await s.JoinAsync(id);
            await s.CostAsync(7000, s.Ats.JobId);
        }
        var (a, b) = ("RTL, Dept " + first.Ats.Hiring.DepartmentCode, "RAL, Dept " + second.Ats.Hiring.DepartmentCode);
        Task<ReportResult> Run(TestUser user, string slug, string company = "RTL") =>
            app.AsAsync(user, company, x => x.GetRequiredService<ReportService>().RunAsync(slug, new ReportQuery { All = true, DepartmentId = 1 }));
        static List<string?> Names(ReportResult r) => r.Rows.Select(x => (string?)x[0]).ToList();

        // One company only: asking for all companies gives no more than that one.
        Assert.Single(Names(await Run(first.HrHead, "companies")));
        Assert.DoesNotContain(Names(await Run(first.HrHead, "vacancies")), n => n!.EndsWith(second.Ats.Hiring.DepartmentCode));

        // Two companies, the second without amounts and for one department only.
        await app.ExecuteAsync("INSERT INTO role_master (role_code, role_name) VALUES ('GROUPVIEW', 'Group view') ON CONFLICT DO NOTHING; INSERT INTO role_permission SELECT role_id, 'reports.view' FROM role_master WHERE role_code = 'GROUPVIEW' ON CONFLICT DO NOTHING");
        var reader = await app.CreateUserAsync("HR_HEAD", "RTL");
        await app.AssignAsync(reader.UserId, "GROUPVIEW", "RAL");
        var both = Names(await Run(reader, "vacancies"));
        Assert.Contains(a, both);
        Assert.Contains(b, both);
        Assert.Equal(2, (await Run(reader, "companies")).Rows.Count);
        Assert.Contains(a, Names(await Run(reader, "cost-per-joiner")).Select(n => "RTL, " + n).Concat(Names(await Run(reader, "cost-per-joiner"))));
        Assert.DoesNotContain(Names(await Run(reader, "cost-per-joiner")), n => n!.EndsWith(second.Ats.Hiring.DepartmentCode));
        foreach (var report in ReportDefinitions.All) Assert.NotNull(await Run(reader, report.Slug));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(reader, "costs", "RAL")); // In that company the amounts stay closed.

        await app.ExecuteAsync("""
            UPDATE user_role_assignment SET all_departments = false WHERE user_id = @UserId AND company_id = (SELECT company_id FROM department_master WHERE department_id = @used);
            INSERT INTO user_role_department (assignment_id, company_id, department_id) SELECT a.assignment_id, a.company_id, (SELECT min(d.department_id) FROM department_master d WHERE d.company_id = a.company_id AND d.department_id <> @used)
            FROM user_role_assignment a WHERE a.user_id = @UserId AND NOT a.all_departments
            """, new { reader.UserId, used = second.Ats.Hiring.DepartmentId });
        both = Names(await Run(reader, "vacancies"));
        Assert.Contains(a, both);
        Assert.DoesNotContain(b, both);

        var client = await app.SignInAsync(reader);
        var html = await client.TextAsync("/Reports?All=true");
        Assert.Contains("All my companies", html);
        Assert.Contains("RAL, RTL", html);
        Assert.Contains("/Reports/View/vacancies?All=true", html);
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/Reports/View/companies?handler=Excel&All=true"));
        Assert.DoesNotContain("All my companies", await (await app.SignInAsync(first.HrHead)).TextAsync("/Reports"));
    }

    [Fact]
    public async Task Amounts_need_their_own_permission()
    {
        var s = await HiringScene.CreateAsync(app);
        await app.ExecuteAsync("INSERT INTO role_master (role_code, role_name) VALUES ('ANALYST', 'Analyst') ON CONFLICT DO NOTHING; INSERT INTO role_permission SELECT role_id, 'reports.view' FROM role_master WHERE role_code = 'ANALYST' ON CONFLICT DO NOTHING");
        var analyst = await app.CreateUserAsync("ANALYST", "RTL");
        foreach (var slug in new[] { "ctc", "costs", "cost-per-joiner", "cost-jobs" }) await Assert.ThrowsAsync<ForbiddenException>(() => RunAsync(analyst, slug));
        await RunAsync(analyst, "vacancies");
        var client = await app.SignInAsync(analyst);
        var html = await client.TextAsync("/Reports");
        Assert.Contains("/Reports/View/vacancies", html);
        Assert.DoesNotContain("/Reports/View/ctc", html);
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Reports/View/ctc"));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Reports/View/ctc?handler=Excel"));
        Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync("/Reports/View/unknown"));
        await Assert.ThrowsAsync<ForbiddenException>(() => RunAsync(s.Requester.User, "vacancies"));
    }

    [Fact]
    public async Task Every_report_opens_as_a_page_and_as_a_workbook()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.VerifyAllAsync(id);
        await s.JoinAsync(id);
        await s.CostAsync(12_500.50m, s.Ats.JobId);
        await app.ExecuteAsync("UPDATE candidate SET full_name = '=1+1' WHERE candidate_id = (SELECT candidate_id FROM application WHERE application_id = @id)", new { id });
        var client = await app.SignInAsync(s.HrHead);
        foreach (var report in ReportDefinitions.All)
        {
            Assert.Contains(WebUtility.HtmlEncode(report.Title), await client.TextAsync($"/Reports/View/{report.Slug}"));
            var response = await client.GetAsync($"/Reports/View/{report.Slug}?handler=Excel");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var book = new XLWorkbook(await response.Content.ReadAsStreamAsync());
            Assert.Equal(report.Columns.Select(c => c.Name), book.Worksheet(1).Row(5).CellsUsed().Select(c => c.GetString()));
            Assert.Empty(book.Worksheet(1).CellsUsed(c => c.HasFormula)); // Also not for the candidate called =1+1.
            if (report.Slug == "joiners") Assert.Equal((XLDataType.Text, XLDataType.DateTime), (book.Worksheet(1).Cell(6, 1).DataType, book.Worksheet(1).Cell(6, 8).DataType));
        }
        Assert.Equal(ReportDefinitions.All.Length, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE action = 'Exported' AND entity_type = 'Report' AND user_id = @UserId", new { s.HrHead.UserId }));
        Assert.Contains("The period ends before it starts", await client.TextAsync("/Reports?From=2026-05-01&To=2026-01-01"));
        Assert.Contains("The period ends before it starts", await client.TextAsync("/Reports/View/offers?From=2026-05-01&To=2026-01-01"));
        await client.TextAsync("/Reports/View/offers?From=0001-01-01&To=9999-12-31");
    }

    [Fact]
    public void Report_names_are_unique_and_ratios_use_existing_columns()
    {
        Assert.Equal(ReportDefinitions.All.Length, ReportDefinitions.All.Select(r => r.Slug).Distinct().Count());
        foreach (var report in ReportDefinitions.All)
            foreach (var of in report.Columns.Where(c => c.Of is not null).Select(c => c.Of!.Value))
                Assert.Equal(2, report.Columns.Count(c => c.Name == of.Part || c.Name == of.Whole));
        var money = new ReportColumn("x", ColumnKind.Money);
        Assert.Equal(("-₹1,20,000", ""), (ReportResult.Format(money, -120000m), ReportResult.Format(money, null)));
    }

    // ---------------------------------------------------------------- costs
    [Fact]
    public async Task Costs_lead_to_the_cost_per_joiner()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.AcceptedAsync();
        await s.VerifyAllAsync(id);
        await s.JoinAsync(id);
        await s.CostAsync(30_000, s.Ats.JobId);
        var wrong = await s.CostAsync(99_000, s.Ats.JobId);
        var name = "Dept " + s.Ats.Hiring.DepartmentCode;
        await s.AsAsync<RecruitmentCostService>(s.Hr, x => x.RemoveAsync(wrong, "Entered twice"));

        var report = await RunAsync(s.HrHead, "cost-per-joiner", s.Ats.Hiring.DepartmentId);
        Assert.Equal((30_000m, 1m, 30_000m), (Number(report, name, "Costs"), Number(report, name, "Joiners"), Number(report, name, "Cost per joiner")));
        Assert.Equal(30_000m, (await RunAsync(s.HrHead, "costs", s.Ats.Hiring.DepartmentId)).Rows.Single()[4]);
        Assert.Equal(30_000m, (await RunAsync(s.HrHead, "cost-jobs", s.Ats.Hiring.DepartmentId)).Rows.Single()[3]);
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE entity_type = 'Recruitment cost' AND (changes::text ~ '30000|99000' OR entity_name ~ '30000|99000')"));
        Assert.Equal(3, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE entity_type = 'Recruitment cost' AND user_id = @UserId", new { s.Hr.UserId }));

        var removed = await s.AsAsync<RecruitmentCostService, (PageResult<CostRow> Page, decimal Total)>(s.Hr, x => x.ListAsync(new CostQuery { Removed = true, PageSize = 100 }));
        Assert.Contains(removed.Page.Items, c => c.CostId == wrong && c.RemovedReason == "Entered twice");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.AsAsync<RecruitmentCostService>(s.Hr, x => x.RemoveAsync(wrong, "Again")));
    }

    [Fact]
    public async Task Costs_are_checked_and_stay_in_reach()
    {
        var s = await OfferScene.CreateAsync(app);
        var id = await s.CostAsync(100, s.Ats.JobId);
        var form = await s.AsAsync<RecruitmentCostService, CostForm>(s.Hr, x => x.FormAsync(id));
        Task Save(Action<CostForm> change, TestUser? user = null)
        {
            var copy = new CostForm { CostId = id, RowVersion = form.RowVersion, CostTypeId = form.CostTypeId, CostDate = form.CostDate, Amount = form.Amount, JobId = form.JobId, Description = form.Description };
            change(copy);
            return s.AsAsync<RecruitmentCostService>(user ?? s.Hr, x => x.SaveAsync(copy));
        }
        Assert.Equal("CostDate", (await Assert.ThrowsAsync<BusinessRuleException>(() => Save(f => f.CostDate = Today.AddDays(1)))).Field);
        Assert.Equal("Amount", (await Assert.ThrowsAsync<BusinessRuleException>(() => Save(f => f.Amount = 0))).Field);
        Assert.Equal("Amount", (await Assert.ThrowsAsync<BusinessRuleException>(() => Save(f => f.Amount = 1.005m))).Field);
        Assert.Equal("CostTypeId", (await Assert.ThrowsAsync<BusinessRuleException>(() => Save(f => f.CostTypeId = 9999))).Field);
        var foreign = await AtsScene.CreateAsync(app, "RAL");
        Assert.Equal("JobId", (await Assert.ThrowsAsync<BusinessRuleException>(() => Save(f => f.JobId = foreign.JobId))).Field);
        await Save(f => f.Amount = 250);
        await Assert.ThrowsAsync<StaleRecordException>(() => Save(f => f.Amount = 300));
        Assert.Contains("Changed", await app.ScalarAsync<string>("SELECT changes::text FROM audit_log WHERE entity_type = 'Recruitment cost' AND entity_id = @id::text AND action = 'Updated'", new { id }));

        await Assert.ThrowsAsync<ForbiddenException>(() => Save(f => f.Amount = 1, s.Management)); // Sees, does not change.
        await Assert.ThrowsAsync<ForbiddenException>(() => s.AsAsync<RecruitmentCostService, List<SelectOption>>(s.Management, x => x.JobsAsync("a")));
        var (other, limited) = (await app.CreateUserAsync("HR_HEAD", "RAL"), await app.CreateUserAsync("HR_HEAD", "RTL", "IT"));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(other, "RAL", x => x.GetRequiredService<RecruitmentCostService>().FormAsync(id)));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => app.AsAsync(other, "RAL", x => x.GetRequiredService<RecruitmentCostService>().RemoveAsync(id, "x")));
        await Assert.ThrowsAsync<RecordNotFoundException>(() => s.AsAsync<RecruitmentCostService, CostForm>(limited, x => x.FormAsync(id)));
        Assert.Equal("JobId", (await Assert.ThrowsAsync<BusinessRuleException>(() => s.AsAsync<RecruitmentCostService>(limited, x => x.SaveAsync(new CostForm { CostTypeId = form.CostTypeId, CostDate = Today, Amount = 5, Description = "x" })))).Field);
        await s.CostAsync(77, null); // Of the company as a whole: not for somebody with one department.
        Assert.Empty((await s.AsAsync<RecruitmentCostService, (PageResult<CostRow> Page, decimal Total)>(limited, x => x.ListAsync(new CostQuery()))).Page.Items);
        Assert.Equal(HttpStatusCode.Forbidden, await (await app.SignInAsync(s.Ats.Recruiter)).StatusAsync("/Reports/Costs"));

        var page = await (await app.SignInAsync(s.Hr)).TextAsync($"/Reports/Costs?handler=Form&id={id}");
        Assert.Contains("Save cost", page);
        Assert.Contains(s.Ats.JobId.ToString(), await (await app.SignInAsync(s.Hr)).TextAsync("/Reports/Costs?handler=Jobs&q=" + s.Ats.Hiring.DepartmentCode));
    }
}
