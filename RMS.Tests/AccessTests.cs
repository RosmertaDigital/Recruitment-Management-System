using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.RoleMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.UserMaster;

namespace RMS.Tests;

/// <summary>Who may open what, and that one company never sees or changes another's data.</summary>
public sealed class AccessTests(RmsApp app) : IClassFixture<RmsApp>
{
    [Theory]
    [InlineData("RECRUITER", "/Masters/departments", 200)]
    [InlineData("RECRUITER", "/Employees", 403)]
    [InlineData("RECRUITER", "/Employees/Hierarchy", 403)]
    [InlineData("RECRUITER", "/Masters/cost-centres", 403)]
    [InlineData("RECRUITER", "/Administration/Users", 403)]
    [InlineData("INTERVIEWER", "/Masters/departments", 403)]
    [InlineData("HR_MANAGER", "/Employees/Edit", 200)]
    [InlineData("HR_MANAGER", "/Administration/Audit", 403)]
    [InlineData("HR_MANAGER", "/Administration/Roles", 403)]
    [InlineData("HR_HEAD", "/Administration/Users", 200)]
    [InlineData("HR_HEAD", "/Administration/Users?handler=Form", 403)]
    [InlineData("HR_HEAD", "/Administration/Roles/Edit", 403)]
    [InlineData("HIRING_MANAGER", "/Employees", 200)]
    [InlineData("HIRING_MANAGER", "/Employees/Edit", 403)]
    [InlineData("HIRING_MANAGER", "/Masters/departments?handler=Form&id=0", 403)]
    [InlineData("RECRUITER", "/Jobs", 200)]
    [InlineData("RECRUITER", "/Requisitions", 403)]
    [InlineData("RECRUITER", "/Requisitions/Edit", 403)]
    [InlineData("RECRUITER", "/Approvals", 200)]
    [InlineData("RECRUITER", "/Approvals/Open", 403)]
    [InlineData("RECRUITER", "/Requisitions/Lookup?q=a", 403)]
    [InlineData("INTERVIEWER", "/Jobs", 403)]
    [InlineData("INTERVIEWER", "/Jobs/Internal", 200)]
    [InlineData("HIRING_MANAGER", "/Requisitions/Edit", 200)]
    [InlineData("HIRING_MANAGER", "/Requisitions/Budget", 403)]
    [InlineData("HIRING_MANAGER", "/Jobs/Edit?requisitionId=1", 403)]
    [InlineData("MANAGEMENT", "/Requisitions", 200)]
    [InlineData("MANAGEMENT", "/Requisitions/Edit", 403)]
    [InlineData("MANAGEMENT", "/Approvals/Workflows", 200)]
    [InlineData("HR_MANAGER", "/Approvals/Open", 200)]
    [InlineData("HR_MANAGER", "/Approvals/Open?handler=Form&id=1", 403)]
    [InlineData("HR_MANAGER", "/Approvals/Workflows", 403)]
    [InlineData("HR_HEAD", "/Approvals/Workflows/Requisition", 403)]
    [InlineData("RECRUITER", "/Recruitment", 200)]
    [InlineData("RECRUITER", "/Candidates/Edit", 200)]
    [InlineData("RECRUITER", "/Candidates/Import?handler=Template", 200)]
    [InlineData("RECRUITER", "/Candidates/Duplicates", 403)]
    [InlineData("RECRUITER", "/Interviews/Setup", 200)]
    [InlineData("RECRUITER", "/Interviews/Setup?handler=Form&interviewerId=0", 403)]
    [InlineData("RECRUITER", "/Interviews/TemplateEdit", 403)]
    [InlineData("HIRING_MANAGER", "/Applications", 200)]
    [InlineData("HIRING_MANAGER", "/Applications/Board", 200)]
    [InlineData("HIRING_MANAGER", "/Candidates", 403)]
    [InlineData("HIRING_MANAGER", "/Candidates/Lookup?q=a", 403)]
    [InlineData("INTERVIEWER", "/Applications", 403)]
    [InlineData("INTERVIEWER", "/Applications/Board", 403)]
    [InlineData("INTERVIEWER", "/Recruitment", 403)]
    [InlineData("INTERVIEWER", "/Interviews", 200)]
    [InlineData("INTERVIEWER", "/Referrals", 200)]
    [InlineData("INTERVIEWER", "/Administration/PrivacyNotice", 403)]
    [InlineData("MANAGEMENT", "/Candidates", 200)]
    [InlineData("MANAGEMENT", "/Candidates/Edit", 403)]
    [InlineData("HR_MANAGER", "/Candidates/Duplicates", 200)]
    [InlineData("HR_MANAGER", "/Interviews/TemplateEdit", 200)]
    [InlineData("RECRUITER", "/Documents", 200)]
    [InlineData("RECRUITER", "/Compensation", 403)]
    [InlineData("RECRUITER", "/Offers", 403)]
    [InlineData("RECRUITER", "/Verification", 403)]
    [InlineData("HIRING_MANAGER", "/Documents", 403)]
    [InlineData("HIRING_MANAGER", "/Compensation", 403)]
    [InlineData("MANAGEMENT", "/Compensation", 200)]
    [InlineData("MANAGEMENT", "/Offers", 200)]
    [InlineData("MANAGEMENT", "/Verification", 403)]
    [InlineData("DOC_VERIFIER", "/Documents", 200)]
    [InlineData("DOC_VERIFIER", "/Offers", 403)]
    [InlineData("BGV_EXECUTIVE", "/Verification", 200)]
    [InlineData("BGV_EXECUTIVE", "/Documents", 403)]
    [InlineData("HR_MANAGER", "/Compensation", 200)]
    [InlineData("HR_MANAGER", "/Offers/Templates", 200)]
    [InlineData("HR_HEAD", "/Verification", 200)]
    [InlineData("RECRUITER", "/Joining", 200)]
    [InlineData("RECRUITER", "/Joining/Handover", 403)]
    [InlineData("RECRUITER", "/Reports", 403)]
    [InlineData("RECRUITER", "/Reports/View/vacancies", 403)]
    [InlineData("HIRING_MANAGER", "/Joining", 403)]
    [InlineData("HIRING_MANAGER", "/Reports", 403)]
    [InlineData("MANAGEMENT", "/Joining", 200)]
    [InlineData("MANAGEMENT", "/Joining/Handover", 403)]
    [InlineData("MANAGEMENT", "/Reports", 200)]
    [InlineData("MANAGEMENT", "/Reports/View/ctc", 200)]
    [InlineData("MANAGEMENT", "/Reports/Costs", 200)]
    [InlineData("MANAGEMENT", "/Reports/Costs?handler=Form&id=0", 403)]
    [InlineData("HR_MANAGER", "/Joining/Handover", 200)]
    [InlineData("HR_MANAGER", "/Reports", 200)]
    [InlineData("BGV_EXECUTIVE", "/Reports", 403)]
    public async Task Pages_follow_the_role(string role, string url, int expected) =>
        Assert.Equal(expected, (int)await (await app.SignInAsAsync(role, "RTL")).StatusAsync(url));

    [Fact]
    public async Task The_menu_only_shows_what_the_role_can_open()
    {
        var html = await (await app.SignInAsAsync("RECRUITER", "RTL")).TextAsync("/");
        Assert.Contains("/Masters/departments", html);
        Assert.DoesNotContain("/Administration/Users", html);
        Assert.DoesNotContain("href=\"/Employees\"", html);
    }

    [Fact]
    public async Task A_user_without_any_role_sees_no_data()
    {
        var client = await app.SignInAsync(await app.CreateUserAsync(null, null));
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/"));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Employees"));
        Assert.Equal("[]", await client.TextAsync("/Employees/Lookup?q=e"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Employees")]
    [InlineData("/Employees/Edit")]
    [InlineData("/Employees/Hierarchy")]
    [InlineData("/Masters/Companies")]
    [InlineData("/Masters/grades")]
    [InlineData("/Administration/Users")]
    [InlineData("/Administration/Roles")]
    [InlineData("/Administration/Roles/Edit/1")]
    [InlineData("/Administration/Audit")]
    [InlineData("/Notifications")]
    [InlineData("/Search?q=it")]
    [InlineData("/Approvals")]
    [InlineData("/Approvals/Open")]
    [InlineData("/Approvals/Workflows")]
    [InlineData("/Approvals/Workflows/Requisition")]
    [InlineData("/Requisitions")]
    [InlineData("/Requisitions/Edit")]
    [InlineData("/Requisitions/Budget")]
    [InlineData("/Jobs")]
    [InlineData("/Jobs/Internal")]
    [InlineData("/Masters/job-descriptions")]
    [InlineData("/Masters/recruitment-sources")]
    [InlineData("/Masters/skills")]
    [InlineData("/Masters/closing-reasons")]
    [InlineData("/Masters/evaluation-criteria")]
    [InlineData("/Recruitment")]
    [InlineData("/Candidates")]
    [InlineData("/Candidates/Edit")]
    [InlineData("/Candidates/Import")]
    [InlineData("/Candidates/Duplicates")]
    [InlineData("/Applications")]
    [InlineData("/Applications/Board")]
    [InlineData("/Interviews")]
    [InlineData("/Interviews/Setup")]
    [InlineData("/Interviews/TemplateEdit")]
    [InlineData("/Referrals")]
    [InlineData("/Documents")]
    [InlineData("/Compensation")]
    [InlineData("/Offers")]
    [InlineData("/Offers/Templates")]
    [InlineData("/Offers/TemplateEdit")]
    [InlineData("/Offers/TemplateEdit/1")]
    [InlineData("/Verification")]
    [InlineData("/Joining")]
    [InlineData("/Joining/Handover")]
    [InlineData("/Reports")]
    [InlineData("/Reports/View/vacancies")]
    [InlineData("/Reports/Costs")]
    [InlineData("/Masters/joining-tasks")]
    [InlineData("/Masters/cost-types")]
    [InlineData("/Masters/document-types")]
    [InlineData("/Masters/salary-components")]
    [InlineData("/Masters/verification-checks")]
    [InlineData("/Approvals/Workflows/Salary")]
    [InlineData("/Administration/PrivacyNotice")]
    [InlineData("/Account/Profile")]
    [InlineData("/Account/ChangePassword")]
    public async Task Pages_have_one_heading_and_nothing_inline(string url)
    {
        var html = await (await app.SignInAsAsync("SUPER_ADMIN", null)).TextAsync(url);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1"));
        // The Content-Security-Policy would block these in the browser.
        Assert.DoesNotMatch("<script(?![^>]*src=)| style=\"| on(click|change|submit|load)=\"", html);
    }

    // ---------------------------------------------------------------- company isolation
    [Fact]
    public async Task Employees_of_another_company_cannot_be_seen_or_edited()
    {
        var secret = RmsApp.Unique("Zephyr");
        var foreign = await app.CreateEmployeeAsync("RAL", name: secret);
        var client = await app.SignInAsAsync("HR_MANAGER", "RTL");

        Assert.DoesNotContain(secret, await client.TextAsync("/Employees?Search=" + secret + "&Status=all").ContinueWith(t => t.Result.Replace($"value=\"{secret}\"", "")));
        Assert.DoesNotContain(secret, await client.TextAsync("/Employees/Hierarchy"));
        Assert.Equal("[]", await client.TextAsync("/Employees/Lookup?q=" + secret));
        Assert.Contains("No results", await client.TextAsync("/Search?q=" + secret));
        Assert.Equal(HttpStatusCode.NotFound, await client.StatusAsync("/Employees/Edit/" + foreign));

        var post = await RmsApp.PostAsync(client, "/Employees/Edit", "/Employees/Edit/" + foreign, ("Form.EmployeeId", foreign), ("Form.RowVersion", 1), ("Form.Code", "HACK"), ("Form.Name", "Changed"),
            ("Form.DepartmentId", await app.DepartmentIdAsync("RTL", "IT")), ("Form.DesignationId", await app.DesignationIdAsync()), ("Form.IsActive", "true"));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(secret, await app.ScalarAsync<string>("SELECT employee_name FROM employee_master WHERE employee_id = @foreign", new { foreign }));
    }

    [Fact]
    public async Task Switching_to_a_company_without_access_is_refused()
    {
        var client = await app.SignInAsAsync("HR_HEAD", "RTL");
        var response = await RmsApp.PostAsync(client, "/Account/ChangePassword", "/Account/SwitchCompany", ("companyId", await app.CompanyIdAsync("RAL")));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("RAL", await client.TextAsync("/"));
    }

    [Fact]
    public async Task Permissions_change_with_the_selected_company()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        await app.AssignAsync(user.UserId, "RECRUITER", "RAL");
        var client = await app.SignInAsync(user);
        await RmsApp.PostAsync(client, "/", "/Account/SwitchCompany", ("companyId", await app.CompanyIdAsync("RTL")));
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/Employees"));
        await RmsApp.PostAsync(client, "/", "/Account/SwitchCompany", ("companyId", await app.CompanyIdAsync("RAL")));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Employees"));
    }

    [Fact]
    public async Task A_form_opened_in_another_company_is_not_saved()
    {
        var client = await app.SignInAsync(await app.CreateUserAsync("SUPER_ADMIN", null));
        await RmsApp.PostAsync(client, "/", "/Account/SwitchCompany", ("companyId", await app.CompanyIdAsync("RTL")));
        var code = RmsApp.Unique("X");
        // The later value wins nothing: the form says RTL while the session has moved to RAL.
        var page = await client.TextAsync("/Masters/departments?handler=Form&id=0");
        await RmsApp.PostAsync(client, "/", "/Account/SwitchCompany", ("companyId", await app.CompanyIdAsync("RAL")));
        var fields = System.Text.RegularExpressions.Regex.Matches(page, "name=\"(__[^\"]+)\"[^>]*value=\"([^\"]*)\"").Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, m.Groups[2].Value)).ToList();
        fields.AddRange([new("Form.Code", code), new("Form.Name", code)]);
        var request = new HttpRequestMessage(HttpMethod.Post, "/Masters/departments?handler=Save") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(request)).StatusCode);
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM department_master WHERE department_code = @code", new { code }));
    }

    [Fact]
    public async Task Audit_entries_stay_within_the_company()
    {
        var marker = RmsApp.Unique("AuditMarker");
        await app.ExecuteAsync("INSERT INTO audit_log (user_name, company_id, action, entity_type, entity_name) VALUES ('x', @Id, 'Created', 'Department', @marker)", new { Id = await app.CompanyIdAsync("RAL"), marker });
        Assert.Contains("No entries found", await (await app.SignInAsAsync("HR_HEAD", "RTL")).TextAsync("/Administration/Audit?Search=" + marker));
        Assert.DoesNotContain("No entries found", await (await app.SignInAsAsync("HR_HEAD", "RAL")).TextAsync("/Administration/Audit?Search=" + marker));
    }

    // ---------------------------------------------------------------- department scope
    [Fact]
    public async Task A_department_limited_role_only_reaches_its_departments()
    {
        var (mine, other) = (RmsApp.Unique("Quill"), RmsApp.Unique("Quill"));
        await app.CreateEmployeeAsync("RTL", "IT", mine);
        var otherId = await app.CreateEmployeeAsync("RTL", "HR", other);
        var user = await app.CreateUserAsync("HR_MANAGER", "RTL", "IT");
        var client = await app.SignInAsync(user);
        var list = await client.TextAsync("/Employees?Search=Quill");
        Assert.Contains(mine, list);
        Assert.DoesNotContain(other, list);
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Employees/Edit/" + otherId));

        await app.AsAsync(user, "RTL", async s => await Assert.ThrowsAsync<ForbiddenException>(async () => await s.GetRequiredService<EmployeeMasterService>().SaveAsync(
            new EmployeeForm { Code = "Z1", Name = "Z", DepartmentId = await app.DepartmentIdAsync("RTL", "HR"), DesignationId = await app.DesignationIdAsync() })));
    }

    // ---------------------------------------------------------------- privilege escalation
    private async Task<int> RoleIdAsync(string code) => await app.ScalarAsync<int>("SELECT role_id FROM role_master WHERE role_code = @code", new { code });

    private Task GrantAsync(TestUser actor, int userId, int companyId, string role) => app.AsAsync(actor, "RTL", async s =>
        await s.GetRequiredService<UserMasterService>().AddAccessAsync(new AssignmentForm { UserId = userId, CompanyId = companyId, RoleId = await RoleIdAsync(role) }));

    [Fact]
    public async Task A_company_administrator_cannot_reach_beyond_the_company()
    {
        var actor = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        var colleague = await app.CreateUserAsync("RECRUITER", "RTL");
        var (rtl, ral) = (await app.CompanyIdAsync("RTL"), await app.CompanyIdAsync("RAL"));

        await GrantAsync(actor, colleague.UserId, rtl, "HR_HEAD");
        await Assert.ThrowsAsync<ForbiddenException>(() => GrantAsync(actor, colleague.UserId, 0, "RECRUITER"));
        await Assert.ThrowsAsync<ForbiddenException>(() => GrantAsync(actor, colleague.UserId, ral, "RECRUITER"));

        var stranger = await app.CreateUserAsync("RECRUITER", "RAL");
        await Assert.ThrowsAsync<RecordNotFoundException>(() => GrantAsync(actor, stranger.UserId, rtl, "RECRUITER"));
        Assert.Equal(HttpStatusCode.NotFound, await (await app.SignInAsync(actor)).StatusAsync("/Administration/Users/Details/" + stranger.UserId));
    }

    [Fact]
    public async Task Nobody_can_hand_out_permissions_they_do_not_hold()
    {
        var code = RmsApp.Unique("LIMITED");
        await app.ExecuteAsync("""
            INSERT INTO role_master (role_code, role_name) VALUES (@code, @code);
            INSERT INTO role_permission SELECT role_id, p FROM role_master, unnest(ARRAY['users.view', 'users.manage']) p WHERE role_code = @code
            """, new { code });
        var actor = await app.CreateUserAsync(code, "RTL");
        var colleague = await app.CreateUserAsync(code, "RTL");
        var error = await Assert.ThrowsAsync<BusinessRuleException>(async () => await GrantAsync(actor, colleague.UserId, await app.CompanyIdAsync("RTL"), "HR_HEAD"));
        Assert.Equal("RoleId", error.Field);
    }

    [Fact]
    public async Task A_company_administrator_cannot_take_over_a_group_administrator()
    {
        var actor = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        var super = await app.CreateUserAsync("SUPER_ADMIN", null);
        var assignment = await app.ScalarAsync<int>("SELECT assignment_id FROM user_role_assignment WHERE user_id = @UserId", new { super.UserId });
        await app.AsAsync(actor, "RTL", async s =>
        {
            var users = s.GetRequiredService<UserMasterService>();
            await Assert.ThrowsAsync<ForbiddenException>(() => users.ResetPasswordAsync(super.UserId));
            await Assert.ThrowsAsync<ForbiddenException>(() => users.SetActiveAsync(super.UserId, false));
            await Assert.ThrowsAsync<ForbiddenException>(() => users.GetFormAsync(super.UserId));
            await Assert.ThrowsAsync<ForbiddenException>(() => users.RemoveAccessAsync(super.UserId, assignment));
        });
    }

    [Fact]
    public async Task Nobody_changes_their_own_access()
    {
        var actor = await app.CreateUserAsync("SUPER_ADMIN", null);
        await Assert.ThrowsAsync<BusinessRuleException>(async () => await GrantAsync(actor, actor.UserId, await app.CompanyIdAsync("RTL"), "RECRUITER"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.AsAsync(actor, "RTL", s => s.GetRequiredService<UserMasterService>().SetActiveAsync(actor.UserId, false)));
    }

    [Fact]
    public async Task Only_group_administrators_change_roles()
    {
        var actor = await app.CreateUserAsync("COMPANY_ADMIN", "RTL");
        await Assert.ThrowsAsync<ForbiddenException>(() => app.AsAsync(actor, "RTL", s => s.GetRequiredService<RoleMasterService>().SaveAsync(new RoleForm { Name = "Sneaky" })));
    }

    [Fact]
    public async Task Removing_a_role_takes_effect_on_the_next_request()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var client = await app.SignInAsync(user);
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/Employees"));
        var admin = await app.CreateUserAsync("SUPER_ADMIN", null);
        var assignment = await app.ScalarAsync<int>("SELECT assignment_id FROM user_role_assignment WHERE user_id = @UserId", new { user.UserId });
        await app.AsAsync(admin, "RTL", s => s.GetRequiredService<UserMasterService>().RemoveAccessAsync(user.UserId, assignment));
        Assert.Equal(HttpStatusCode.Forbidden, await client.StatusAsync("/Employees"));
    }

    [Fact]
    public async Task Deactivating_a_user_signs_them_out()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var client = await app.SignInAsync(user);
        await app.AsAsync(await app.CreateUserAsync("SUPER_ADMIN", null), "RTL", s => s.GetRequiredService<UserMasterService>().SetActiveAsync(user.UserId, false));
        Assert.Equal(HttpStatusCode.Redirect, await client.StatusAsync("/"));
        Assert.Equal(HttpStatusCode.OK, (await RmsApp.SignInAsync(app.Browser(), user.UserName, RmsApp.Password)).StatusCode);
    }

    [Fact]
    public async Task An_administrator_adds_a_user_who_then_signs_in()
    {
        var client = await app.SignInAsync(await app.CreateUserAsync("COMPANY_ADMIN", "RTL"));
        var name = RmsApp.Unique("new.user");
        var response = await RmsApp.PostAsync(client, "/Administration/Users?handler=Form", "/Administration/Users?handler=Save",
            ("Form.FullName", "New User"), ("Form.UserName", name), ("Form.Email", name + "@example.com"), ("Form.RoleId", await RoleIdAsync("RECRUITER")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var id = await app.ScalarAsync<int>("SELECT user_id FROM user_master WHERE user_name = @name", new { name });
        var details = await client.TextAsync("/Administration/Users/Details/" + id);
        var password = System.Text.RegularExpressions.Regex.Match(details, "<code id=\"temporaryPassword\">([^<]+)</code>").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.SignInAsync(app.Browser(), name, password)).StatusCode);
        // Shown once, never stored.
        Assert.DoesNotContain(password, await client.TextAsync("/Administration/Users/Details/" + id));
        Assert.Equal(0, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE changes::text LIKE '%' || @password || '%'", new { password }));
    }
}

/// <summary>Needs a database with a known number of administrators, so it has its own.</summary>
public sealed class LastAdministratorTests(RmsApp app) : IClassFixture<RmsApp>
{
    [Fact]
    public async Task The_last_group_administrator_cannot_be_removed()
    {
        var first = await app.CreateUserAsync("SUPER_ADMIN", null);
        var second = await app.CreateUserAsync("SUPER_ADMIN", null);
        // Two administrators remove each other at the same moment: one must fail.
        var bothSignedIn = new Barrier(2);
        var results = await Task.WhenAll(Task.Run(() => Try(first, second, bothSignedIn)), Task.Run(() => Try(second, first, bothSignedIn)));
        Assert.Single(results, r => r);
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM user_role_assignment WHERE company_id IS NULL"));
    }

    private async Task<bool> Try(TestUser actor, TestUser target, Barrier bothSignedIn)
    {
        try
        {
            await app.AsAsync(actor, "RTL", async s =>
            {
                var assignment = await app.ScalarAsync<int>("SELECT assignment_id FROM user_role_assignment WHERE user_id = @UserId", new { target.UserId });
                bothSignedIn.SignalAndWait(TimeSpan.FromSeconds(60)); // Otherwise the first may be done before the second has signed in.
                await s.GetRequiredService<UserMasterService>().RemoveAccessAsync(target.UserId, assignment);
            });
            return true;
        }
        catch (BusinessRuleException) { return false; }
    }
}
