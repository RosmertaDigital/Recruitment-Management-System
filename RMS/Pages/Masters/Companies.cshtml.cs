using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.CompanyMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Security;

namespace RMS.Pages;

[RequirePermission(Permissions.CompaniesView)]
public sealed class CompaniesModel(CompanyMasterService companies) : RmsPageModel
{
    public ListQuery Query { get; private set; } = new();
    public List<CompanyRow> Items { get; private set; } = [];
    [BindProperty] public CompanyForm Form { get; set; } = new();
    public bool CanAdd => Current.Access.HasGroupWide(Permissions.CompaniesManage);

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct) => Items = await companies.ListAsync(Query = query, ct);

    public async Task<IActionResult> OnGetFormAsync(int id, CancellationToken ct)
    {
        if (id != 0) Form = await companies.GetAsync(id, ct);
        return PagePartial("_CompanyForm");
    }

    public Task<IActionResult> OnPostSaveAsync() => SaveDrawerAsync("_CompanyForm", async () =>
    {
        await companies.SaveAsync(Form);
        return $"{Form.Name} saved.";
    });
}
