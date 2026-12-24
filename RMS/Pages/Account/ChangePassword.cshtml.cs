using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Login;
using RMS.Libraries.Shared;

namespace RMS.Pages;

public sealed class ChangePasswordModel(LoginService login) : RmsPageModel
{
    public sealed class PasswordForm
    {
        [Display(Name = "Current password"), Required(ErrorMessage = "Enter your current password."), StringLength(200)]
        public string? CurrentPassword { get; set; }

        [Display(Name = "New password"), Required(ErrorMessage = "Enter a new password."), StringLength(200)]
        public string? NewPassword { get; set; }

        [Display(Name = "Confirm new password"), Required(ErrorMessage = "Enter the new password again.")]
        [Compare(nameof(NewPassword), ErrorMessage = "The two passwords do not match.")]
        public string? ConfirmPassword { get; set; }
    }

    [BindProperty] public PasswordForm Form { get; set; } = new();

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        try { await login.ChangePasswordAsync(Form.CurrentPassword!, Form.NewPassword!); }
        catch (BusinessRuleException ex) { AddError(ex); return Page(); }
        Toast("Password changed. Other devices have been signed out.");
        return RedirectToPage("/Index");
    }
}
