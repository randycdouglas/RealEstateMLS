namespace ListingSearch.Web.Listings;

/// <summary>
/// Runs the first pass 15 seconds after start (so a freshly deployed or freshly woken site fills itself), then checks for due sources every minute.
/// An idle IIS app pool can sleep; <c>POST /internal/run/sync</c> wakes it and triggers the same work.
/// </summary>
public sealed class ListingSyncBackgroundService(SourceCutover cutover, IConfiguration config, ILogger<ListingSyncBackgroundService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Sync:BackgroundEnabled", true)) return;
        var startDelay = TimeSpan.FromSeconds(config.GetValue("Sync:StartDelaySeconds", 15));
        var poll = TimeSpan.FromSeconds(config.GetValue("Sync:PollSeconds", 60));
        try
        {
            await Task.Delay(startDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await cutover.RunCycleAsync(force: false, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Background sync pass failed."); }
                await Task.Delay(poll, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }
}
