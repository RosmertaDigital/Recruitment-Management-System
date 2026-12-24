using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Joining;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Pages;

/// <summary>From the accepted offer to the first working day. The service decides who may open it.</summary>
public sealed class JoiningDetailsModel(JoiningService joinings) : RmsPageModel
{
    public JoiningPage Detail { get; private set; } = null!;
    public DeferForm Defer { get; private set; } = new();
    public ConfirmJoiningForm Confirm { get; private set; } = new();
    public NoShowForm NoShow { get; private set; } = new();
    public List<SelectOption> Reasons { get; private set; } = [];
    public bool CanCreateEmployee => Detail.Joining is { Status: JoiningStatus.Joined, EmployeeId: null } && Current.Can(Permissions.EmployeesManage) && Current.Access.Covers(Permissions.JoiningView, Current.CompanyId, Detail.Scope.DepartmentId);

    public async Task OnGetAsync(int id, CancellationToken ct) => Detail = await joinings.PageAsync(id, ct);

    public Task<IActionResult> OnPostConfirmDateAsync(int id, int joiningId, int rowVersion) => ActAsync(() => joinings.ConfirmDateAsync(id, joiningId, rowVersion), "Joining date confirmed.", new { id });
    public Task<IActionResult> OnPostItemAsync(int id, int joiningId, int lineNo, bool done) => ActAsync(() => joinings.SetItemAsync(id, joiningId, lineNo, done), done ? "Done." : "Open again.", new { id });
    public Task<IActionResult> OnPostNoteAsync(int id, int joiningId, string? note) => ActAsync(() => joinings.AddNoteAsync(id, joiningId, note), "Note added.", new { id });

    public async Task<IActionResult> OnGetDeferFormAsync(int id, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        Defer = new DeferForm { JoiningId = Detail.Joining.JoiningId, RowVersion = Detail.Joining.RowVersion };
        return PagePartial("_DeferForm");
    }

    public async Task<IActionResult> OnPostDeferAsync(int id, [Bind(Prefix = "Defer")] DeferForm form, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        Defer = form;
        return await SaveDrawerAsync("_DeferForm", async () => { await joinings.DeferAsync(id, form); return "Joining date moved."; }, prefix: "Defer");
    }

    public async Task<IActionResult> OnGetConfirmFormAsync(int id, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        var today = IndianTimeZone.Today;
        Confirm = new ConfirmJoiningForm { JoiningId = Detail.Joining.JoiningId, RowVersion = Detail.Joining.RowVersion, JoinedOn = Detail.Joining.JoiningDate < today ? Detail.Joining.JoiningDate : today };
        return PagePartial("_ConfirmForm");
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id, [Bind(Prefix = "Confirm")] ConfirmJoiningForm form, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        Confirm = form;
        return await SaveDrawerAsync("_ConfirmForm", async () => { await joinings.ConfirmAsync(id, form); return $"{Detail.Scope.FullName} has joined. The vacancy is filled."; }, prefix: "Confirm");
    }

    public async Task<IActionResult> OnGetNoShowFormAsync(int id, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        Reasons = await joinings.NoShowReasonsAsync(id, ct);
        NoShow = new NoShowForm { JoiningId = Detail.Joining.JoiningId, RowVersion = Detail.Joining.RowVersion };
        return PagePartial("_NoShowForm");
    }

    public async Task<IActionResult> OnPostNoShowAsync(int id, [Bind(Prefix = "NoShow")] NoShowForm form, CancellationToken ct)
    {
        Detail = await joinings.PageAsync(id, ct);
        Reasons = await joinings.NoShowReasonsAsync(id, ct);
        NoShow = form;
        return await SaveDrawerAsync("_NoShowForm", async () => { await joinings.NoShowAsync(id, form); return "Recorded. The vacancy is open again."; }, prefix: "NoShow");
    }
}
