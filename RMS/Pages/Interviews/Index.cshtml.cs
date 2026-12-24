using System.Text;
using Microsoft.AspNetCore.Mvc;
using RMS.Libraries.Interviews;
using RMS.Libraries.Joining;
using RMS.Libraries.Shared.Time;

namespace RMS.Pages;

/// <summary>Everybody has this page, because any employee can be on a panel. The service shows only what a person may see.</summary>
public sealed class InterviewsModel(InterviewService interviews, JoiningService joinings) : RmsPageModel
{
    public DateOnly Monday { get; private set; }
    public bool Mine { get; private set; }
    public ILookup<DateOnly, CalendarEntry> Days { get; private set; } = null!;
    public ILookup<DateOnly, JoiningEntry> Joiners { get; private set; } = Array.Empty<JoiningEntry>().ToLookup(j => j.Day);
    public List<CalendarEntry> Due { get; private set; } = [];
    public List<BusyTime>? MyBusy { get; private set; }
    public BusyForm Busy { get; private set; } = new();

    public async Task OnGetAsync(DateOnly? week, bool mine, CancellationToken ct)
    {
        // Far away dates would leave the range the database and the calendar can hold.
        var day = week is { Year: >= 2000 and <= 2100 } chosen ? chosen : IndianTimeZone.Today;
        (Monday, Mine) = (day.AddDays(-(((int)day.DayOfWeek + 6) % 7)), mine);
        List<CalendarEntry> entries = [];
        if (Current.Company is not null)
        {
            entries = await interviews.CalendarAsync(Monday, Monday.AddDays(6), mine, ct);
            if (!mine) Joiners = (await joinings.CalendarAsync(Monday, Monday.AddDays(6), ct)).ToLookup(j => j.Day);
            Due = await interviews.MyOpenFeedbackAsync(ct);
            MyBusy = await interviews.MyBusyAsync(ct);
        }
        Days = entries.ToLookup(e => DateOnly.FromDateTime(e.LocalStart));
    }

    public async Task<IActionResult> OnGetFileAsync(int interviewId, CancellationToken ct)
    {
        var (name, content) = await interviews.CalendarFileAsync(interviewId, ct);
        return File(Encoding.UTF8.GetBytes(content), "text/calendar", name);
    }

    public IActionResult OnGetBusyForm()
    {
        Busy = new BusyForm { FromDate = IndianTimeZone.Today.AddDays(1), FromTime = new(9, 0), ToDate = IndianTimeZone.Today.AddDays(1), ToTime = new(18, 0) };
        return PagePartial("_BusyForm");
    }

    public Task<IActionResult> OnPostBusyAsync([Bind(Prefix = "Busy")] BusyForm form)
    {
        Busy = form;
        return SaveDrawerAsync("_BusyForm", async () => { await interviews.AddBusyAsync(form); return "Saved. You cannot be booked in this time."; }, prefix: "Busy");
    }

    public Task<IActionResult> OnPostRemoveBusyAsync(int busyId) => ActAsync(() => interviews.RemoveBusyAsync(busyId), "Removed. You can be booked again.");
}