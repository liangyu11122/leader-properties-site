using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Schools;

namespace PropertySite.Api.Nearby;

public record NearbyItemDto(string Id, string Category, string Subcategory, string Label, string Name, int? DistanceM, int? WalkMinutes,
    double? Lat, double? Lng, bool InCatchment, string? Sector, string? Level, string? YearRange, string? Gender, string Source, string? Detail);

public record NearbyGroupDto(string Category, string Label, IReadOnlyList<NearbyItemDto> Items);

public record NearbyMapDto(string TileUrl, string Attribution);

/// <summary>status: ready | pending (enrichment still running) | hidden-address | hidden-by-agent | no-coordinates</summary>
public record NearbyDto(bool Available, bool AddressHidden, bool HiddenByAgent, string Status, double? Lat, double? Lng,
    IReadOnlyList<NearbyGroupDto> Groups, NearbyMapDto Map, IReadOnlyList<string> Attributions, string Disclaimer);

public static class NearbyText
{
    public const string Disclaimer = "Distances are straight-line and walking times are approximate (distance x 1.3 at 80 m per minute). Places come from open data and may be incomplete or out of date. School catchments change: always confirm enrolment eligibility with the school or the NSW Department of Education.";
    public const string Osm = "Map data and places: © OpenStreetMap contributors (ODbL), openstreetmap.org/copyright";
    public const string Nsw = "NSW public schools and intake zones: NSW Department of Education (CC BY 4.0)";
}

/// <summary>
/// Reads the "What's around" data for one listing from the local cache only. It never calls an external service.
/// A hidden address (or Agentbox "hide what's around") never yields coordinates or distances: only the area-level intake-zone schools remain.
/// </summary>
public class NearbyService(AppDbContext db, SchoolDbContext schools, SchoolService schoolService, IOptions<NearbyOptions> options)
{
    public async Task<NearbyDto?> GetForPropertyAsync(int id, string? category, CancellationToken ct)
    {
        var p = await db.Properties.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p == null || p.Status == ListingStatus.Withdrawn) return null;
        var o = options.Value;
        var map = new NearbyMapDto(o.TileUrl, o.TileAttribution);
        var hidden = !p.DisplayAddress;

        if (p.HideNearby)
            return new NearbyDto(false, hidden, true, "hidden-by-agent", null, null, [], map, [], NearbyText.Disclaimer);

        var coords = await schoolService.ResolveCoordinatesAsync(p, ct);
        if (coords == null)
            return new NearbyDto(false, hidden, false, "no-coordinates", null, null, [], map, [], NearbyText.Disclaimer);
        var (lat, lng) = coords.Value;

        var groups = new Dictionary<string, List<NearbyItemDto>>();
        void Add(NearbyItemDto i) { if (!groups.TryGetValue(i.Category, out var l)) groups[i.Category] = l = []; l.Add(i); }

        var n = 0;
        foreach (var s in await schoolService.BuildAsync(lat, lng, hidden, ct))
        {
            var isChild = s.Category == "childcare";
            Add(new NearbyItemDto($"s{n++}", isChild ? Cat.Childcare : Cat.Schools, s.Category, isChild ? "Childcare" : s.Category switch
                {
                    "primary" => "Primary school", "secondary" => "Secondary school", _ => "Private school"
                },
                s.Name, s.DistanceKm is { } km ? (int)Math.Round(km * 100) * 10 : null, s.DistanceKm is { } k2 ? NearbyCatalog.WalkMinutes(k2 * 1000) : null,
                s.Lat, s.Lng, s.InCatchment, s.Sector, s.Level, s.YearRange, s.Gender,
                s.Sector == SchoolMapping.Government ? "NSW Department of Education" : "OpenStreetMap", null));
        }

        var enrichment = await schools.Enrichments.AsNoTracking().FirstOrDefaultAsync(e => e.PropertyId == id, ct);
        if (!hidden)
        {
            foreach (var hit in await PlacesAsync(lat, lng, o, ct))
            {
                var pl = hit.Place;
                Add(new NearbyItemDto($"p{pl.Id}", hit.Sub.Category, hit.Sub.Key, hit.Sub.Label, pl.Name, (int)Math.Round(hit.DistanceM / 10) * 10,
                    NearbyCatalog.WalkMinutes(hit.DistanceM), pl.Latitude, pl.Longitude, false, null, null, null, null, pl.Source, Detail(pl)));
            }
        }

        var list = Cat.All.Where(c => groups.ContainsKey(c.Key) && (category == null || category.Equals(c.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(c => new NearbyGroupDto(c.Key, c.Label, groups[c.Key])).ToList();

        var attributions = new List<string>();
        if (groups.TryGetValue(Cat.Schools, out var sc) && sc.Any(i => i.Sector == SchoolMapping.Government)) attributions.Add(NearbyText.Nsw);
        attributions.Add(NearbyText.Osm);

        // "pending" only while a background pass will really pick the listing up; with enrichment switched off the cached data is all there will be.
        var status = hidden ? "hidden-address" : enrichment?.Status == EnrichmentStatus.Enriched || !o.Enabled ? "ready" : "pending";
        return new NearbyDto(list.Count > 0 || !hidden, hidden, false, status, hidden ? null : lat, hidden ? null : lng, list, map, attributions, NearbyText.Disclaimer);
    }

    /// <summary>Nearest places of every kind within its radius, deduplicated, with the per-type cap applied.</summary>
    public async Task<List<PlaceHit>> PlacesAsync(double lat, double lng, NearbyOptions o, CancellationToken ct)
    {
        var result = new List<PlaceHit>();
        foreach (var sub in NearbyCatalog.Subs)
        {
            var radiusKm = NearbyCatalog.RadiusKm(sub, o);
            var dLat = radiusKm / 111.0;
            var dLng = radiusKm / (111.0 * Math.Max(0.2, Math.Cos(lat * Math.PI / 180)));
            var key = sub.Key;
            var rows = await schools.NearbyPlaces.AsNoTracking()
                .Where(x => x.Subcategory == key && x.Latitude >= lat - dLat && x.Latitude <= lat + dLat && x.Longitude >= lng - dLng && x.Longitude <= lng + dLng)
                .ToListAsync(ct);
            var hits = rows.Select(r => new PlaceHit(r, sub, Geo.HaversineKm(lat, lng, r.Latitude, r.Longitude) * 1000))
                .Where(h => h.DistanceM <= radiusKm * 1000);
            result.AddRange(NearbyRank.Dedupe(hits).Take(Math.Max(1, o.MaxPerSubcategory)));
        }
        return result.OrderBy(h => h.Sub.Category).ThenBy(h => h.Sub.Priority).ThenBy(h => h.DistanceM).ToList();
    }

    private static string? Detail(NearbyPlace p)
    {
        if (p.Attributes == null) return null;
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(p.Attributes);
            return d == null ? null : d.GetValueOrDefault("operator") ?? d.GetValueOrDefault("brand") ?? d.GetValueOrDefault("network");
        }
        catch (JsonException) { return null; }
    }
}
