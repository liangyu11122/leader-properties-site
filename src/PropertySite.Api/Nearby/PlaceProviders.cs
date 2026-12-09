using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;

namespace PropertySite.Api.Nearby;

public record FetchedPlace(string Category, string Subcategory, string Name, double Lat, double Lng, string Source, string SourceId, string? Attributes);

/// <summary>
/// Source of nearby places for one grid cell. OpenStreetMap (Overpass) is built in. Further providers (Transport for NSW GTFS stops, Google Places ratings ...)
/// implement this interface and are registered in Program.cs; every registered provider is asked for each cell and the results are merged.
/// </summary>
public interface INearbyPlaceProvider
{
    string Name { get; }
    Task<IReadOnlyList<FetchedPlace>> FetchAsync(CellPlan cell, CancellationToken ct);
}

public class OverpassException(string message, bool retryable) : Exception(message)
{
    public bool Retryable { get; } = retryable;
}

/// <summary>
/// OpenStreetMap via the Overpass API (ODbL). One request in flight at a time, a pause between requests, exponential backoff with Retry-After,
/// a mirror fallback and an identifying User-Agent, as the public servers' fair-use policy requires.
/// </summary>
public class OverpassPlaceProvider(IHttpClientFactory http, IOptionsMonitor<NearbyOptions> options, ILogger<OverpassPlaceProvider> log) : INearbyPlaceProvider
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;
    private static readonly string[] KeepTags = ["operator", "network", "brand", "opening_hours", "website", "wheelchair", "station", "cuisine"];

    public string Name => NearbyCatalog.OsmSource;

    public async Task<IReadOnlyList<FetchedPlace>> FetchAsync(CellPlan cell, CancellationToken ct)
    {
        var o = options.CurrentValue;
        var query = NearbyCatalog.OverpassQuery(cell);
        var urls = o.OverpassUrls.Length > 0 ? o.OverpassUrls : ["https://overpass-api.de/api/interpreter"];
        Exception? last = null;
        await Gate.WaitAsync(ct);
        try
        {
            for (var attempt = 0; attempt < Math.Max(1, o.RetryMax); attempt++)
            {
                var wait = _lastRequestUtc + TimeSpan.FromSeconds(o.MinIntervalSeconds) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                var url = urls[attempt % urls.Length];
                TimeSpan? retryAfter = null;
                try
                {
                    _lastRequestUtc = DateTime.UtcNow;
                    return await PostAsync(url, query, o, ct);
                }
                catch (OverpassException ex) when (ex.Retryable)
                {
                    last = ex;
                    log.LogWarning("Overpass {Url} failed for {Cell}: {Msg}", url, cell.Key, ex.Message);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    last = ex;
                    log.LogWarning("Overpass {Url} failed for {Cell}: {Msg}", url, cell.Key, ex.Message);
                }
                retryAfter ??= TimeSpan.FromSeconds(Math.Min(120, 10 * Math.Pow(2, attempt)));
                _lastRequestUtc = DateTime.UtcNow + retryAfter.Value - TimeSpan.FromSeconds(o.MinIntervalSeconds);
            }
        }
        finally { Gate.Release(); }
        throw new OverpassException($"Overpass request failed after {o.RetryMax} attempt(s): {last?.Message}", true);
    }

    private async Task<IReadOnlyList<FetchedPlace>> PostAsync(string url, string query, NearbyOptions o, CancellationToken ct)
    {
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(180);
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([new("data", query)]) };
        req.Headers.UserAgent.ParseAdd(o.UserAgent);
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            throw new OverpassException($"HTTP {(int)resp.StatusCode}", true);
        resp.EnsureSuccessStatusCode();
        return ParseResponse(await resp.Content.ReadAsStringAsync(ct));
    }

    public static IReadOnlyList<FetchedPlace> ParseResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var hasElements = root.TryGetProperty("elements", out var elements);
        // Overpass reports a server-side timeout/out-of-memory as a normal 200 with a "remark"
        if (root.TryGetProperty("remark", out var remark) && remark.GetString() is { } r && r.Contains("runtime error", StringComparison.OrdinalIgnoreCase))
            throw new OverpassException("Overpass: " + r, true);
        if (!hasElements) throw new OverpassException("Overpass returned no elements array", true);

        var list = new List<FetchedPlace>();
        foreach (var e in elements.EnumerateArray())
        {
            if (!e.TryGetProperty("tags", out var tagsEl)) continue;
            var tags = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in tagsEl.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) tags[p.Name] = p.Value.GetString()!;
            if (NearbyCatalog.MapOsm(tags) is not { } map) continue;

            double lat, lng;
            if (e.TryGetProperty("lat", out var la) && e.TryGetProperty("lon", out var lo)) { lat = la.GetDouble(); lng = lo.GetDouble(); }
            else if (e.TryGetProperty("center", out var c) && c.TryGetProperty("lat", out var cla) && c.TryGetProperty("lon", out var clo)) { lat = cla.GetDouble(); lng = clo.GetDouble(); }
            else continue;

            var attrs = KeepTags.Where(tags.ContainsKey).ToDictionary(k => k, k => tags[k]);
            var id = $"{e.GetProperty("type").GetString()}/{e.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture)}";
            list.Add(new FetchedPlace(map.Category, map.Sub, tags["name"].Trim(), lat, lng, NearbyCatalog.OsmSource, id,
                attrs.Count > 0 ? JsonSerializer.Serialize(attrs) : null));
        }
        return list;
    }
}
