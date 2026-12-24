using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Shared;

namespace RMS.Pages;

[RequestSizeLimit(FileStore.MaxBytes + 1024 * 1024)]
public sealed class ReferModel(ReferralService referrals) : RmsPageModel
{
    [BindProperty] public ReferralForm Form { get; set; } = new();
    [BindProperty(Name = "File")] public IFormFile? Upload { get; set; }
    public string Opening { get; private set; } = "";

    public async Task OnGetAsync(int id, CancellationToken ct) => Opening = await referrals.OpeningAsync(id, ct);

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
    {
        Form.JobId = id;
        if (ModelState.IsValid)
        {
            try
            {
                await referrals.ReferAsync(Form, ToUpload(Upload));
                // The same words whether or not the person was known: a referral must not reveal who is in RMS.
                Toast("Thank you. Your referral was received and HR will look at it.");
                return RedirectToPage("/Referrals/Index", new { id = (int?)null });
            }
            catch (BusinessRuleException ex) { AddError(ex); }
        }
        Opening = await referrals.OpeningAsync(id, ct);
        return Page();
    }
}