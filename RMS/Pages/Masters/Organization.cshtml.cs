using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;

namespace RMS.Pages;

/// <summary>
/// One page for all simple masters. The permission depends on the address, so it is checked in
/// the service (every handler calls it) instead of with an attribute.
/// </summary>
public sealed class OrganizationModel(OrganizationMasterService masters) : RmsPageModel
{
    [BindProperty(SupportsGet = true)] public string Slug { get; set; } = "";
    [BindProperty] public MasterForm Form { get; set; } = new();

    public MasterDefinition Master => MasterDefinitions.Find(Slug) ?? throw new RecordNotFoundException();
    public ListQuery Query { get; private set; } = new();
    public PageResult<MasterRow> Items { get; private set; } = null!;
    public List<SelectOption> BusinessUnits { get; private set; } = [];

    public bool CanAdd => masters.CanManage(Master, Current.CompanyId);
    public bool CanShare => Master.AllowsShared && masters.CanManage(Master, null);
    public bool CanEdit(MasterRow row) => masters.CanManage(Master, row.CompanyId);

    public async Task OnGetAsync([FromQuery] ListQuery query, CancellationToken ct) => Items = await masters.ListAsync(Master, Query = query, ct);

    public async Task<IActionResult> OnGetFormAsync(int id, CancellationToken ct)
    {
        if (id != 0) Form = await masters.GetAsync(Master, id, ct);
        else if (!CanAdd) throw new ForbiddenException();
        await LoadOptionsAsync(ct);
        return PagePartial("_OrganizationForm");
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct)
    {
        if (!CanAdd && Form.Id == 0) throw new ForbiddenException();
        await LoadOptionsAsync(ct);
        return await SaveDrawerAsync("_OrganizationForm", async () =>
        {
            await masters.SaveAsync(Master, Form);
            return $"{Form.Name} saved.";
        });
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        var field = Master.Fields.FirstOrDefault(f => f.Type == MasterFieldType.BusinessUnit);
        if (field is null) return;
        int? current = int.TryParse(Form.Values.GetValueOrDefault(field.Column), out var id) ? id : null;
        BusinessUnits = await masters.OptionsAsync("business-units", current, ct);
    }
}
