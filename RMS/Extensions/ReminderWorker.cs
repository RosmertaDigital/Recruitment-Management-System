using Microsoft.Extensions.Options;
using RMS.Libraries.Approvals;

namespace RMS.Extensions;

/// <summary>
/// Runs the reminder check inside the site at a fixed interval. A failed run is logged and tried again
/// at the next interval; nothing is lost, because what is due is read from the database every time.
/// </summary>
public sealed class ReminderWorker(IServiceScopeFactory scopes, IOptions<ReminderSettings> settings, ILogger<ReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.Value.CheckEveryMinutes <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(settings.Value.CheckEveryMinutes));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); // Let the site start first.
            do await RunOnceAsync(stoppingToken); while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* The site is stopping. */ }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var sent = await scope.ServiceProvider.GetRequiredService<ReminderService>().RunAsync(ct);
            if (sent is not { Reminders: 0, Escalations: 0, UnfilledReviews: 0, FeedbackReminders: 0 })
                logger.LogInformation("Reminders sent: {Reminders}, escalations: {Escalations}, unfilled reviews: {UnfilledReviews}, feedback reminders: {FeedbackReminders}", sent.Reminders, sent.Escalations, sent.UnfilledReviews, sent.FeedbackReminders);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "The reminder check failed"); }
    }
}
