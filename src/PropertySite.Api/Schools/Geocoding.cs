using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Options;

namespace PropertySite.Api.Schools;

public record GeocodeQuery(string? Street, string Suburb, string State, string Postcode);

public interface IGeocoder
{
    string Name { get; }
    /// <summary>Returns null when the address cannot be located with at least street-level accuracy.</summary>
    Task<(double Lat, double Lng)?> GeocodeAsync(GeocodeQuery query, CancellationToken ct);
}

/// <summary>OpenStreetMap Nominatim. Public-instance policy: identify yourself with a User-Agent, max 1 request/second, cache results.</summary>
public class NominatimGeocoder(IHttpClientFactory http, IOptions<GeocodingOptions> options) : IGeocoder
{
    public string Name => "Nominatim";
    private static readonly HashSet<string> CoarseTypes = ["suburb", "city", "town", "village", "state", "postcode", "county", "municipality", "region", "country", "city_district", "neighbourhood", "quarter", "district"];

    public async Task<(double Lat, double Lng)?> GeocodeAsync(GeocodeQuery q, CancellationToken ct)
    {
        var o = options.Value;
        var client = http.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(o.UserAgent);
        var qs = new List<string> { "format=jsonv2", "limit=1", "countrycodes=au" };
        if (!string.IsNullOrWhiteSpace(q.Street)) qs.Add("street=" + Uri.EscapeDataString(q.Street));
        qs.Add("city=" + Uri.EscapeDataString(q.Suburb));
        if (!string.IsNullOrWhiteSpace(q.State)) qs.Add("state=" + Uri.EscapeDataString(q.State));
        if (!string.IsNullOrWhiteSpace(q.Postcode)) qs.Add("postalcode=" + Uri.EscapeDataString(q.Postcode));
        using var resp = await client.GetAsync($"{o.BaseUrl.TrimEnd('/')}/search?{string.Join('&', qs)}", ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            var addressType = r.TryGetProperty("addresstype", out var at) ? at.GetString() : null;
            var cls = r.TryGetProperty("category", out var c) ? c.GetString() : null;
            if (cls == "boundary" || (addressType != null && CoarseTypes.Contains(addressType))) continue; // never accept a suburb centroid as the property location
            return (double.Parse(r.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture),
                    double.Parse(r.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture));
        }
        return null;
    }
}

/// <summary>
/// Looks up coordinates once for listings whose feed carries none and stores the result (hits and misses) in GeocodeResults.
/// Runs in the background at the provider's rate limit; page views never trigger geocoding.
/// </summary>
public class GeocodingBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<GeocodingOptions> options, ILogger<GeocodingBackgroundService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (options.CurrentValue.Enabled) await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "Geocoding pass failed"); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(10, options.CurrentValue.PollSeconds)), stoppingToken);
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var schools = scope.ServiceProvider.GetRequiredService<SchoolDbContext>();
        var geocoder = scope.ServiceProvider.GetRequiredService<IGeocoder>();
        var o = options.CurrentValue;

        var pending = await db.Properties.AsNoTracking()
            .Where(p => p.Latitude == null || p.Longitude == null).ToListAsync(ct);
        var done = 0;
        foreach (var p in pending)
        {
            if (string.IsNullOrWhiteSpace(p.StreetName) && !p.DisplayAddress) { }
            var key = SchoolService.GeocodeKey(p);
            var cached = await schools.GeocodeResults.FirstOrDefaultAsync(g => g.Key == key, ct);
            if (cached != null && (cached.Latitude != null || cached.AttemptedUtc > DateTime.UtcNow.AddDays(-o.RetryFailedAfterDays))) continue;

            var street = string.Join(' ', new[] { p.StreetNo, p.StreetName, p.StreetType }.Where(s => !string.IsNullOrWhiteSpace(s)));
            (double Lat, double Lng)? point = null;
            try
            {
                // a listing with no street at all (very hidden) is not geocoded: a suburb centroid would be misleading
                if (!string.IsNullOrWhiteSpace(p.StreetName))
                    point = await geocoder.GeocodeAsync(new GeocodeQuery(street, p.Suburb, p.State, p.Postcode), ct);
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning("Geocoding failed for listing {Id}: {Msg}", p.Id, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(o.MinIntervalSeconds), ct);
                continue; // transient: not cached, retried on the next pass
            }

            if (cached == null) { cached = new GeocodeResult { Key = key }; schools.GeocodeResults.Add(cached); }
            cached.Provider = geocoder.Name;
            cached.AttemptedUtc = DateTime.UtcNow;
            cached.Latitude = point?.Lat; cached.Longitude = point?.Lng;
            await schools.SaveChangesAsync(ct);
            done++;
            await Task.Delay(TimeSpan.FromSeconds(o.MinIntervalSeconds), ct); // provider rate limit
        }
        if (done > 0) log.LogInformation("Geocoded {N} listing address(es)", done);
        return done;
    }
}
