using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Schools;

namespace PropertySite.Api.Nearby;

public record EnrichmentPass(DateTime StartedUtc, DateTime? FinishedUtc, int Listings, int CellsFetched, int CellsFailed, string? Message);

public record EnrichmentCounts(int Enriched, int Pending, int Failed, int NoCoordinates, int CellsOk, int CellsFailed, int Places, bool Running, EnrichmentPass? LastPass);

/// <summary>
/// Throttled, idempotent background step that makes sure the nearby places around every current listing are cached locally.
/// The unit of work is a grid cell (see <see cref="NearbyCatalog.CellsFor"/>): a cell is fetched once and refreshed monthly, however many listings share it.
/// Failures (rate limits, timeouts) are recorded with an exponential back-off and never block sync or page views.
/// </summary>
public class NearbyEnrichmentService(AppDbContext db, SchoolDbContext schools, SchoolService schoolService,
    IEnumerable<INearbyPlaceProvider> providers, IOptionsMonitor<NearbyOptions> options, ILogger<NearbyEnrichmentService> log)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static bool IsRunning => Gate.CurrentCount == 0;
    public static EnrichmentPass? Last { get; private set; }

    public async Task<EnrichmentPass> RunPassAsync(bool force, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) return new EnrichmentPass(DateTime.UtcNow, null, 0, 0, 0, "An enrichment pass is already running.");
        var started = DateTime.UtcNow;
        var fetched = 0; var failed = 0; var listings = 0;
        string? message = null;
        try
        {
            var o = options.CurrentValue;
            var now = DateTime.UtcNow;
            var props = await db.Properties.AsNoTracking().Where(p => p.Status != ListingStatus.Withdrawn && !p.HideNearby).ToListAsync(ct);
            listings = props.Count;
            var rows = (await schools.Enrichments.ToListAsync(ct)).ToDictionary(r => r.PropertyId);
            var cells = (await schools.NearbyCells.ToListAsync(ct)).ToDictionary(c => c.Key);

            var plansByProperty = new Dictionary<int, IReadOnlyList<CellPlan>>();
            var needed = new Dictionary<string, CellPlan>();
            foreach (var p in props)
            {
                if (!rows.TryGetValue(p.Id, out var row)) { row = new PropertyEnrichment { PropertyId = p.Id }; schools.Enrichments.Add(row); rows[p.Id] = row; }
                var coords = await schoolService.ResolveCoordinatesAsync(p, ct);
                if (coords == null) { row.Status = EnrichmentStatus.NoCoordinates; continue; }
                row.Latitude = coords.Value.Lat; row.Longitude = coords.Value.Lng;
                var plans = NearbyCatalog.CellsFor(coords.Value.Lat, coords.Value.Lng, o);
                plansByProperty[p.Id] = plans;
                foreach (var plan in plans)
                {
                    cells.TryGetValue(plan.Key, out var cell);
                    var due = force || cell == null ||
                              (cell.Status == "ok" && cell.FetchedUtc < now.AddDays(-o.RefreshDays)) ||
                              (cell.Status == "failed" && (cell.NextAttemptUtc ?? DateTime.MinValue) <= now);
                    if (due) needed.TryAdd(plan.Key, plan);
                }
            }

            foreach (var plan in needed.Values.Take(Math.Max(1, o.MaxCellsPerPass)))
            {
                ct.ThrowIfCancellationRequested();
                if (await FetchCellAsync(plan, cells, o, ct)) fetched++; else failed++;
            }
            if (needed.Count > o.MaxCellsPerPass) message = $"{needed.Count - o.MaxCellsPerPass} cell(s) left for the next pass.";

            foreach (var p in props)
            {
                var row = rows[p.Id];
                if (!plansByProperty.TryGetValue(p.Id, out var plans)) continue;
                var states = plans.Select(pl => cells.GetValueOrDefault(pl.Key)).ToList();
                var keys = string.Join(',', plans.Select(pl => pl.Key));
                if (states.All(c => c is { Status: "ok" }))
                {
                    if (row.Status != EnrichmentStatus.Enriched || row.CellKeys != keys) row.EnrichedUtc = now;
                    row.Status = EnrichmentStatus.Enriched; row.Attempts = 0; row.Error = null; row.NextAttemptUtc = null; row.CellKeys = keys;
                }
                else if (states.FirstOrDefault(c => c is { Status: "failed" }) is { } bad)
                {
                    row.Status = EnrichmentStatus.Failed; row.Attempts = bad.Attempts; row.Error = bad.Error; row.NextAttemptUtc = bad.NextAttemptUtc;
                }
                else row.Status = EnrichmentStatus.Pending;
            }
            await schools.SaveChangesAsync(ct);
            if (fetched + failed > 0) log.LogInformation("Nearby enrichment: {F} cell(s) fetched, {X} failed, {L} listing(s)", fetched, failed, listings);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Nearby enrichment pass failed");
            message = ex.Message;
        }
        finally { Gate.Release(); }
        return Last = new EnrichmentPass(started, DateTime.UtcNow, listings, fetched, failed, message);
    }

    private async Task<bool> FetchCellAsync(CellPlan plan, Dictionary<string, NearbyCell> cells, NearbyOptions o, CancellationToken ct)
    {
        if (!cells.TryGetValue(plan.Key, out var cell))
        {
            cell = new NearbyCell { Key = plan.Key, Group = plan.Group };
            schools.NearbyCells.Add(cell);
            cells[plan.Key] = cell;
        }
        var now = DateTime.UtcNow;
        try
        {
            var all = new List<FetchedPlace>();
            foreach (var provider in providers) all.AddRange(await provider.FetchAsync(plan, ct));
            await UpsertPlacesAsync(plan.Key, all, now, ct);
            cell.Status = "ok"; cell.FetchedUtc = now; cell.PlaceCount = all.Count; cell.Attempts = 0; cell.Error = null; cell.NextAttemptUtc = null;
            await schools.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            cell.Status = "failed"; cell.Attempts++;
            cell.Error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            cell.NextAttemptUtc = now.AddMinutes(Math.Min(360, o.RetryBaseMinutes * Math.Pow(2, Math.Min(cell.Attempts - 1, 6))));
            await schools.SaveChangesAsync(CancellationToken.None);
            log.LogWarning("Nearby cell {Cell} failed (attempt {N}): {Msg}", plan.Key, cell.Attempts, ex.Message);
            return false;
        }
    }

    /// <summary>Insert or update by (source, id), then remove what this cell owned but no longer returns. Re-running with the same data changes nothing.</summary>
    internal async Task UpsertPlacesAsync(string cellKey, IReadOnlyList<FetchedPlace> fetched, DateTime now, CancellationToken ct)
    {
        var byUid = fetched.GroupBy(f => $"{f.Source}:{f.SourceId}").ToDictionary(g => g.Key, g => g.First());
        var existing = new Dictionary<string, NearbyPlace>();
        foreach (var chunk in byUid.Keys.Chunk(500))
            foreach (var e in await schools.NearbyPlaces.Where(p => chunk.Contains(p.Uid)).ToListAsync(ct)) existing[e.Uid] = e;
        foreach (var (uid, f) in byUid)
        {
            if (!existing.TryGetValue(uid, out var row)) { row = new NearbyPlace { Uid = uid }; schools.NearbyPlaces.Add(row); }
            row.Category = f.Category; row.Subcategory = f.Subcategory; row.Name = f.Name; row.Latitude = f.Lat; row.Longitude = f.Lng;
            row.Source = f.Source; row.SourceId = f.SourceId; row.Attributes = f.Attributes; row.FetchedUtc = now; row.CellKey = cellKey;
        }
        await schools.SaveChangesAsync(ct);
        await schools.NearbyPlaces.Where(p => p.CellKey == cellKey && p.FetchedUtc < now).ExecuteDeleteAsync(ct);
    }

    public async Task<EnrichmentCounts> GetCountsAsync(CancellationToken ct)
    {
        var ids = await db.Properties.AsNoTracking().Where(p => p.Status != ListingStatus.Withdrawn && !p.HideNearby).Select(p => p.Id).ToListAsync(ct);
        var rows = await schools.Enrichments.AsNoTracking().Select(r => new { r.PropertyId, r.Status }).ToListAsync(ct);
        var byId = rows.ToDictionary(r => r.PropertyId, r => r.Status);
        string S(int id) => byId.GetValueOrDefault(id, EnrichmentStatus.Pending);
        return new EnrichmentCounts(
            ids.Count(i => S(i) == EnrichmentStatus.Enriched), ids.Count(i => S(i) == EnrichmentStatus.Pending),
            ids.Count(i => S(i) == EnrichmentStatus.Failed), ids.Count(i => S(i) == EnrichmentStatus.NoCoordinates),
            await schools.NearbyCells.CountAsync(c => c.Status == "ok", ct), await schools.NearbyCells.CountAsync(c => c.Status == "failed", ct),
            await schools.NearbyPlaces.CountAsync(ct), IsRunning, Last);
    }
}

/// <summary>Runs an enrichment pass shortly after start-up and then on a timer, so listings that arrive from the feed are enriched without blocking the sync.</summary>
public class NearbyEnrichmentBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<NearbyOptions> options, ILogger<NearbyEnrichmentBackgroundService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (options.CurrentValue.Enabled)
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<NearbyEnrichmentService>().RunPassAsync(false, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "Nearby enrichment loop error"); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(10, options.CurrentValue.PollSeconds)), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
