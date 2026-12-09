using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PropertySite.Api.Sync;

namespace PropertySite.Tests;

public class BackgroundServiceTests : IAsyncLifetime
{
    private readonly MemoryFeedSource _source = new();
    private readonly FakeTimeProvider _clock = new();
    private SyncHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = new SyncHarness(_source);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private readonly ListLogger<FeedSyncBackgroundService> _log = new();

    private FeedSyncBackgroundService NewService(IServiceScopeFactory? scopes = null) =>
        new(scopes ?? _harness.Services.GetRequiredService<IServiceScopeFactory>(), _harness.Sync, _log, _clock);

    private async Task WaitFor(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Timed out waiting for " + what + "\n" + string.Join("\n", _log.Lines));
    }

    /// <summary>Moves the fake clock forward in small steps (yielding to the service between steps) until the condition holds.</summary>
    private async Task AdvanceUntil(Func<bool> condition, TimeSpan step, TimeSpan limit, string what)
    {
        var start = _clock.GetUtcNow();
        while (!condition())
        {
            // the service registers its timer a moment after the previous cycle ends, so allow slack beyond the nominal limit
            Assert.True(_clock.GetUtcNow() - start < limit * 5, "Fake clock passed the limit without " + what);
            _clock.Advance(step);
            await Task.Delay(15);
        }
    }

    [Fact]
    public async Task Syncs_after_the_initial_delay_then_once_per_interval()
    {
        var service = NewService();
        await service.StartAsync(default);

        var startedAt = _clock.GetUtcNow();
        await AdvanceUntil(() => _source.Opens == 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), "first run");
        Assert.True(_clock.GetUtcNow() - startedAt >= TimeSpan.FromSeconds(3), "ran before the initial delay");
        var firstRunAt = _clock.GetUtcNow();
        await WaitFor(() => !FeedSyncService.IsRunning, "first run to finish");

        _clock.Advance(TimeSpan.FromMinutes(4));
        await Task.Delay(100);
        Assert.Equal(1, _source.Opens);

        await AdvanceUntil(() => _source.Opens == 2, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(3), "second run");
        Assert.True(_clock.GetUtcNow() - firstRunAt >= TimeSpan.FromMinutes(5));
        Assert.Equal(["schedule", "schedule"], await WaitForRuns(2));

        await service.StopAsync(default);
    }

    private async Task<List<string>> WaitForRuns(int count)
    {
        List<string> triggers = [];
        for (var i = 0; i < 400; i++)
        {
            triggers = await _harness.QueryAsync(db => db.SyncRuns.OrderBy(r => r.Id).Select(r => r.Trigger).ToListAsync());
            if (triggers.Count >= count) break;
            await Task.Delay(10);
        }
        return triggers;
    }

    [Fact]
    public async Task Interval_is_read_from_configuration_on_every_cycle()
    {
        _harness.Sync.Value.IntervalMinutes = 30;
        var service = NewService();
        await service.StartAsync(default);
        await AdvanceUntil(() => _source.Opens == 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), "first run");
        await WaitFor(() => !FeedSyncService.IsRunning, "first run to finish");

        _clock.Advance(TimeSpan.FromMinutes(29));
        await Task.Delay(100);
        Assert.Equal(1, _source.Opens);
        await AdvanceUntil(() => _source.Opens == 2, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(3), "second run");
        await service.StopAsync(default);
    }

    [Fact]
    public async Task A_failing_source_does_not_stop_the_schedule()
    {
        _source.FailOpen = new IOException("server down");
        var service = NewService();
        await service.StartAsync(default);
        await AdvanceUntil(() => _source.Opens == 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), "first (failing) run");
        await WaitFor(() => !FeedSyncService.IsRunning, "failing run to finish");

        _source.FailOpen = null;
        _source.Put("a.xml", Reaxml.List(Reaxml.Listing("L1")));
        await AdvanceUntil(() => _source.Opens == 2, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(6), "retry at the next interval");
        await WaitFor(() => _harness.QueryAsync(db => db.Properties.CountAsync()).Result == 1, "listing imported by the retry");
        await WaitFor(() => !FeedSyncService.IsRunning, "retry to finish");

        var runs = await _harness.QueryAsync(db => db.SyncRuns.OrderBy(r => r.Id).Select(r => r.Success).ToListAsync());
        Assert.Equal([false, true], runs);
        await service.StopAsync(default);
    }

    [Fact]
    public async Task An_exception_escaping_a_cycle_is_swallowed_and_the_loop_continues()
    {
        var flaky = new FlakyScopeFactory(_harness.Services.GetRequiredService<IServiceScopeFactory>(), failFirst: 1);
        var service = NewService(flaky);
        await service.StartAsync(default);
        await AdvanceUntil(() => flaky.Calls == 1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), "first (crashing) cycle");

        await AdvanceUntil(() => _source.Opens == 1, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(6), "next cycle");
        Assert.Equal(2, flaky.Calls);
        await service.StopAsync(default);
    }

    [Fact]
    public async Task Disabled_sync_never_runs_but_keeps_watching_the_setting()
    {
        _harness.Sync.Value.Enabled = false;
        var service = NewService();
        await service.StartAsync(default);
        _clock.Advance(TimeSpan.FromMinutes(12));
        await Task.Delay(100);
        Assert.Equal(0, _source.Opens);

        _harness.Sync.Value.Enabled = true;
        await AdvanceUntil(() => _source.Opens == 1, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(7), "run after re-enabling");
        await service.StopAsync(default);
    }

    [Fact]
    public async Task Stopping_cancels_a_pending_wait_immediately()
    {
        var service = NewService();
        await service.StartAsync(default);
        var stop = service.StopAsync(default);
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Equal(0, _source.Opens);
    }

    [Fact]
    public async Task Overlapping_syncs_are_refused_not_queued()
    {
        var release = new TaskCompletionSource();
        _source.BlockOpenUntil = release.Task;
        var first = _harness.RunAsync("schedule");
        await WaitFor(() => _source.Opens == 1, "first run to start");

        var second = await _harness.RunAsync("manual");
        Assert.Equal("A sync is already running.", second.Message);
        Assert.Equal(1, _source.Opens);

        release.SetResult();
        Assert.True((await first).Success);
        Assert.Equal(1, await _harness.QueryAsync(db => db.SyncRuns.CountAsync()));
    }

    private sealed class FlakyScopeFactory(IServiceScopeFactory inner, int failFirst) : IServiceScopeFactory
    {
        public int Calls { get; private set; }
        public IServiceScope CreateScope() =>
            ++Calls <= failFirst ? throw new InvalidOperationException("simulated crash") : inner.CreateScope();
    }
}
