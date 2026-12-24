using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.UserMaster;

namespace RMS.Tests;

public sealed class LoginTests(RmsApp app) : IClassFixture<RmsApp>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/Employees")]
    [InlineData("/Employees/Edit")]
    [InlineData("/Employees/Lookup?q=a")]
    [InlineData("/Employees/Hierarchy")]
    [InlineData("/Masters/Companies")]
    [InlineData("/Masters/departments")]
    [InlineData("/Administration/Users")]
    [InlineData("/Administration/Users/Details/1")]
    [InlineData("/Administration/Roles")]
    [InlineData("/Administration/Roles/Edit/1")]
    [InlineData("/Administration/Audit")]
    [InlineData("/Notifications")]
    [InlineData("/Search?q=ab")]
    [InlineData("/Account/Profile")]
    [InlineData("/Documents/Details/1")]
    [InlineData("/Compensation/Details/1")]
    [InlineData("/Compensation/Edit/1")]
    [InlineData("/Offers/Details/1?handler=File")]
    [InlineData("/Offers/Templates")]
    [InlineData("/Verification/Details/1")]
    [InlineData("/Joining/Details/1")]
    [InlineData("/Joining/Handover?handler=File")]
    [InlineData("/Reports/View/ctc?handler=Excel")]
    [InlineData("/Reports/Costs")]
    public async Task Every_page_needs_a_sign_in(string url)
    {
        var response = await app.Browser().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());

        var background = new HttpRequestMessage(HttpMethod.Get, url);
        background.Headers.Add("X-Requested-With", "XMLHttpRequest");
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Browser().SendAsync(background)).StatusCode);
    }

    [Fact]
    public async Task Signing_in_opens_the_dashboard_with_a_protected_cookie()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var client = app.Browser();
        var response = await RmsApp.SignInAsync(client, user.UserName.ToUpperInvariant(), RmsApp.Password);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("RMS.Session"));
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("Rosmerta Technologies Limited", await client.TextAsync("/"));
    }

    [Fact]
    public async Task Failures_do_not_reveal_whether_the_user_exists()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var wrong = await RmsApp.SignInAsync(app.Browser(), user.UserName, "not the password");
        var unknown = await RmsApp.SignInAsync(app.Browser(), "nobody", "not the password");
        const string message = "The user name or password is not correct.";
        Assert.Contains(message, await wrong.Content.ReadAsStringAsync());
        Assert.Contains(message, await unknown.Content.ReadAsStringAsync());
        Assert.Equal(wrong.StatusCode, unknown.StatusCode);
    }

    [Fact]
    public async Task An_empty_sign_in_marks_both_fields_for_screen_readers()
    {
        var response = await RmsApp.SignInAsync(app.Browser(), "", "");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Enter your user name.", html);
        Assert.Contains("Enter your password.", html);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "aria-invalid=\"true\"").Count);
    }

    [Fact]
    public async Task Five_failures_lock_the_account_and_a_reset_unlocks_it()
    {
        var user = await app.CreateUserAsync("HR_MANAGER", "RTL");
        for (var i = 0; i < 5; i++) await RmsApp.SignInAsync(app.Browser(), user.UserName, "wrong");
        Assert.Equal(HttpStatusCode.OK, (await RmsApp.SignInAsync(app.Browser(), user.UserName, RmsApp.Password)).StatusCode);
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT count(*) FROM audit_log WHERE action = 'Account locked' AND user_id = @UserId", new { user.UserId }));

        var admin = await app.CreateUserAsync("SUPER_ADMIN", null);
        var password = await app.AsAsync(admin, "RTL", s => s.GetRequiredService<UserMasterService>().ResetPasswordAsync(user.UserId));
        Assert.Equal(HttpStatusCode.Redirect, (await RmsApp.SignInAsync(app.Browser(), user.UserName, password.Password)).StatusCode);
    }

    [Fact]
    public async Task Parallel_guesses_cannot_exceed_the_limit()
    {
        var user = await app.CreateUserAsync("HR_MANAGER", "RTL");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RmsApp.SignInAsync(app.Browser(), user.UserName, "wrong")));
        Assert.True(await app.ScalarAsync<bool>("SELECT locked_until > now() FROM user_master WHERE user_id = @UserId", new { user.UserId }));
    }

    [Fact]
    public async Task A_post_without_the_anti_forgery_token_is_refused()
    {
        var client = await app.SignInAsAsync("HR_HEAD", "RTL");
        var response = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/"));
    }

    [Fact]
    public async Task A_temporary_password_only_opens_the_change_password_page()
    {
        var client = await app.SignInAsync(await app.CreateUserAsync("SUPER_ADMIN", null, mustChangePassword: true));
        var response = await client.GetAsync("/Employees");
        Assert.Equal("/Account/ChangePassword", response.Headers.Location!.ToString());

        const string page = "/Account/ChangePassword";
        await RmsApp.PostAsync(client, page, page, ("Form.CurrentPassword", RmsApp.Password), ("Form.NewPassword", "a brand new phrase"), ("Form.ConfirmPassword", "a brand new phrase"));
        Assert.Equal(HttpStatusCode.OK, await client.StatusAsync("/Employees"));
    }

    [Fact]
    public async Task Changing_the_password_signs_out_other_devices()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var (here, elsewhere) = (await app.SignInAsync(user), await app.SignInAsync(user));
        const string page = "/Account/ChangePassword";
        await RmsApp.PostAsync(here, page, page, ("Form.CurrentPassword", RmsApp.Password), ("Form.NewPassword", "a brand new phrase"), ("Form.ConfirmPassword", "a brand new phrase"));
        Assert.Equal(HttpStatusCode.OK, await here.StatusAsync("/"));
        Assert.Equal(HttpStatusCode.Redirect, await elsewhere.StatusAsync("/"));
    }

    [Fact]
    public async Task Signing_out_ends_the_session_on_the_server()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var client = app.Browser();
        var signIn = await RmsApp.SignInAsync(client, user.UserName, RmsApp.Password);
        var stolen = signIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("RMS.Session")).Split(';')[0];
        await RmsApp.PostAsync(client, "/", "/Account/Logout");

        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", stolen);
        var replay = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Redirect, (await replay.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Idle_sessions_end_and_background_polling_does_not_extend_them()
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var client = await app.SignInAsync(user);
        const string idle = "UPDATE user_session SET last_seen_on = now() - make_interval(mins => @minutes) WHERE user_id = @UserId";
        const string seenMinutesAgo = "SELECT extract(epoch FROM now() - last_seen_on)::int / 60 FROM user_session WHERE user_id = @UserId";

        await app.ExecuteAsync(idle, new { minutes = 29, user.UserId });
        var poll = new HttpRequestMessage(HttpMethod.Get, "/Notifications?handler=Count");
        poll.Headers.Add("X-RMS-Background", "1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(poll)).StatusCode);
        Assert.Equal(29, await app.ScalarAsync<int>(seenMinutesAgo, new { user.UserId }));

        await client.GetAsync("/");
        Assert.Equal(0, await app.ScalarAsync<int>(seenMinutesAgo, new { user.UserId }));

        await app.ExecuteAsync(idle, new { minutes = 31, user.UserId });
        Assert.Equal(HttpStatusCode.Redirect, await client.StatusAsync("/"));
    }

    [Theory]
    [InlineData("https://evil.example", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/Employees", "/Employees")]
    public async Task Sign_in_only_returns_to_this_site(string returnUrl, string expected)
    {
        var user = await app.CreateUserAsync("HR_HEAD", "RTL");
        var page = "/Account/Login?returnUrl=" + Uri.EscapeDataString(returnUrl);
        var response = await RmsApp.SignInAsync(app.Browser(), user.UserName, RmsApp.Password, page);
        Assert.Equal(expected, response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Many_attempts_from_one_address_are_slowed_down()
    {
        using var limited = app.WithWebHostBuilder(b => b.UseSetting("Security:LoginAttemptsPerMinute", "3"));
        var client = limited.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++) statuses.Add((await RmsApp.SignInAsync(client, "nobody" + i, "wrong")).StatusCode);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Responses_carry_security_headers_and_are_not_cached()
    {
        var response = await app.Browser().GetAsync("/Account/Login");
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Plain_http_is_redirected_to_https()
    {
        using var secure = app.WithWebHostBuilder(b => b.UseSetting("https_port", "443"));
        var client = secure.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost") });
        var response = await client.GetAsync("/Account/Login");
        Assert.Equal("https", response.Headers.Location!.Scheme);
    }

    [Fact] public async Task Health_answers_without_a_sign_in() => Assert.Equal("Healthy", await app.Browser().TextAsync("/health"));
}
