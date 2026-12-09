using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Sync;

/// <summary>Polls the feed source on an interval (default 5 minutes). Use POST /api/admin/sync for an immediate run.</summary>
public class FeedSyncBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<SyncOptions> options, ILogger<FeedSyncBackgroundService> log, TimeProvider? clock = null, FeedSettingsStore? settings = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, options.CurrentValue.InitialDelaySeconds)), _clock, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            // Saving new feed settings wakes the wait below, so the new source or interval is used straight away.
            var changed = settings?.ChangeToken ?? CancellationToken.None;
            var cfg = options.CurrentValue;
            if (cfg.Enabled)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<FeedSyncService>().RunAsync("schedule", stoppingToken);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { log.LogError(ex, "Scheduled sync crashed"); }
            }

            try
            {
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, changed);
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, cfg.IntervalMinutes)), _clock, wake.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { /* settings changed: sync again now */ }
            catch (OperationCanceledException) { return; }
        }
    }
}
