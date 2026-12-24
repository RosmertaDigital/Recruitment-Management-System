using RMS.Libraries.Candidates;

namespace RMS.Pages;

/// <summary>For every employee: the people they referred, with the outcome only.</summary>
public sealed class ReferralsModel(ReferralService referrals) : RmsPageModel
{
    public List<ReferralRow> Items { get; private set; } = [];
    public async Task OnGetAsync(CancellationToken ct) => Items = await referrals.MineAsync(ct);
}