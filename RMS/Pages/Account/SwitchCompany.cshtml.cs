using Microsoft.AspNetCore.Mvc;
using RMS.Extensions;
using RMS.Libraries.Login;

namespace RMS.Pages;

public sealed class SwitchCompanyModel(LoginService login) : RmsPageModel
{
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync(int companyId, string? returnUrl)
    {
        await login.SelectCompanyAsync(companyId);
        // Stay on a list the new company also allows. A single record belongs to the old company, so leave it.
        Current.Company = Current.Companies.First(c => c.CompanyId == companyId);
        var target = NavigationMenu.For(Current).SelectMany(g => g.Items).FirstOrDefault(i => string.Equals(i.Url, returnUrl, StringComparison.OrdinalIgnoreCase));
        Toast($"You are now working in {Current.Company.CompanyName}.");
        return LocalRedirect("~" + (target?.Url ?? "/"));
    }
}
