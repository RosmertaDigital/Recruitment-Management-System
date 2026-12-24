using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Login;

namespace RMS.Pages;

public sealed class LogoutModel(LoginService login) : RmsPageModel
{
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync()
    {
        await login.SignOutAsync();
        await HttpContext.SignOutAsync();
        return RedirectToPage("/Account/Login");
    }
}
