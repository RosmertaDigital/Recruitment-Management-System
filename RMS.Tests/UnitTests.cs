using RMS.Libraries.Login;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Tests;

public sealed class UserAccessTests
{
    private const string View = Permissions.EmployeesView, Manage = Permissions.EmployeesManage;
    private static AccessGrant Grant(int? company, int[]? departments = null, params string[] permissions) =>
        new() { CompanyId = company, AllDepartments = departments is null, DepartmentIds = departments ?? [], Permissions = permissions };

    [Fact]
    public void A_role_in_one_company_gives_nothing_in_another()
    {
        var access = new UserAccess([Grant(1, null, View)]);
        Assert.True(access.Has(View, 1));
        Assert.False(access.Has(View, 2));
        Assert.False(access.Has(View, null));
        Assert.False(access.HasGroupWide(View));
    }

    [Fact]
    public void Permissions_are_not_combined_across_companies()
    {
        var access = new UserAccess([Grant(1, null, View, Manage), Grant(2, null, View)]);
        Assert.True(access.Has(Manage, 1));
        Assert.False(access.Has(Manage, 2));
    }

    [Fact]
    public void Department_scope_is_per_permission()
    {
        var access = new UserAccess([Grant(1, [10, 11], View, Manage), Grant(1, null, View)]);
        Assert.Null(access.DepartmentScope(View, 1));
        Assert.Equal([10, 11], access.DepartmentScope(Manage, 1)!);
        Assert.Empty(access.DepartmentScope(View, 2)!);
    }

    [Fact]
    public void A_department_limited_administrator_does_not_hold_the_whole_company()
    {
        Assert.False(new UserAccess([Grant(1, [10], Manage)]).HoldsAll([Manage], 1));
        Assert.True(new UserAccess([Grant(1, null, Manage)]).HoldsAll([Manage], 1));
        Assert.False(new UserAccess([Grant(1, null, Manage)]).HoldsAll([Manage], null));
        Assert.True(new UserAccess([Grant(null, null, Manage)]).HoldsAll([Manage], 7));
    }
}

public sealed class PasswordTests
{
    [Fact]
    public void Hashes_are_salted_and_verify()
    {
        var service = new PasswordService();
        var (first, second) = (service.Hash("a long pass phrase"), service.Hash("a long pass phrase"));
        Assert.NotEqual(first, second);
        Assert.True(service.Verify(first, "a long pass phrase"));
        Assert.False(service.Verify(first, "A long pass phrase"));
        // A stored value that is not a hash never matches.
        Assert.False(TryVerify(service, "a long pass phrase"));
    }

    private static bool TryVerify(PasswordService service, string plain)
    {
        try { return service.Verify(plain, plain); } catch (FormatException) { return false; }
    }

    [Theory]
    [InlineData("short")]
    [InlineData("aaaaaaaaaaaaaaaa")]
    [InlineData("Password12345")]
    [InlineData("my name is asha.k ok")]
    public void Weak_passwords_are_refused(string password) =>
        Assert.Throws<BusinessRuleException>(() => PasswordService.Validate(password, "asha.k"));

    [Fact] public void A_phrase_is_accepted() => PasswordService.Validate("green tea at half past four", "asha.k");

    [Fact]
    public void Temporary_passwords_pass_the_rules_and_differ()
    {
        var all = Enumerable.Range(0, 200).Select(_ => PasswordService.CreateTemporary()).ToList();
        Assert.Equal(200, all.Distinct().Count());
        all.ForEach(p => PasswordService.Validate(p, "asha.k"));
    }
}

public sealed class SharedRuleTests
{
    [Theory]
    [InlineData("  Human   Resources ", "Human Resources")]
    [InlineData("\t", null)]
    [InlineData(null, null)]
    public void Clean_normalizes_spaces(string? input, string? expected) => Assert.Equal(expected, TextRules.Clean(input));

    [Fact]
    public void Search_wildcards_are_literal() => Assert.Equal(@"%50\%\_a\\%", ListQuery.ToPattern(@"50%_a\"));

    [Fact]
    public void Sort_only_accepts_known_columns()
    {
        var columns = new Dictionary<string, string> { ["name"] = "e.name" };
        Assert.Equal("e.name DESC NULLS LAST", new ListQuery { Sort = "1; DROP TABLE x", Desc = true }.OrderBy(columns, "name"));
    }

    [Theory]
    [InlineData(-5, 0, 0, 10)]
    [InlineData(3, 1_000_000, 200, 100)]
    public void Paging_is_bounded(int page, int size, int offset, int limit)
    {
        var query = new ListQuery { PageNumber = page, PageSize = size };
        Assert.Equal((offset, limit), (query.Offset, query.Limit));
    }
}
