using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Schools;

public record SchoolItemDto(string Name, string Category, string? Sector, string? Level, string? YearRange, string? Gender,
    double? DistanceKm, bool InCatchment, double? Lat = null, double? Lng = null);

public record SchoolsDto(bool Available, bool AddressHidden, IReadOnlyList<SchoolItemDto> Items, string Attribution, string Disclaimer);

public static class SchoolText
{
    public const string Attribution = "School zones and NSW public schools: NSW Department of Education (CC BY 4.0). Private schools and childcare centres: © OpenStreetMap contributors (ODbL).";
    public const string Disclaimer = "Distances are approximate straight-line distances. Catchment boundaries change; always confirm enrolment eligibility with the school or the NSW Department of Education.";
}

public class SchoolService(AppDbContext db, SchoolDbContext schools, IOptions<SchoolDataOptions> options)
{
    private const int MaxPerNearbyGroup = 8;

    public static string GeocodeKey(Property p) =>
        string.Join('|', new[] { p.StreetNo, p.StreetName, p.StreetType, p.Suburb, p.State, p.Postcode }
            .Select(s => (s ?? "").Trim().ToLowerInvariant()));

    public async Task<(double Lat, double Lng)?> ResolveCoordinatesAsync(Property p, CancellationToken ct)
    {
        if (p.Latitude is { } la && p.Longitude is { } lo) return (la, lo);
        var g = await schools.GeocodeResults.AsNoTracking().FirstOrDefaultAsync(x => x.Key == GeocodeKey(p), ct);
        return g is { Latitude: { } gla, Longitude: { } glo } ? (gla, glo) : null;
    }

    public async Task<SchoolsDto?> GetForPropertyAsync(int id, CancellationToken ct)
    {
        var p = await db.Properties.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p == null) return null;
        var coords = await ResolveCoordinatesAsync(p, ct);
        if (coords == null) return Empty(!p.DisplayAddress);
        var items = await BuildAsync(coords.Value.Lat, coords.Value.Lng, !p.DisplayAddress, ct);
        return new SchoolsDto(items.Count > 0, !p.DisplayAddress, items, SchoolText.Attribution, SchoolText.Disclaimer);
    }

    private static SchoolsDto Empty(bool hidden) => new(false, hidden, [], SchoolText.Attribution, SchoolText.Disclaimer);

    /// <summary>
    /// When the address is hidden only the (public, area-level) intake zones are returned and no distances, so the response cannot be used to triangulate the property.
    /// </summary>
    public async Task<List<SchoolItemDto>> BuildAsync(double lat, double lng, bool addressHidden, CancellationToken ct)
    {
        var opt = options.Value;
        var items = new List<SchoolItemDto>();

        var candidates = await schools.Catchments.AsNoTracking()
            .Where(c => c.MinLat <= lat && c.MaxLat >= lat && c.MinLng <= lng && c.MaxLng >= lng)
            .ToListAsync(ct);
        var zoneCodes = new HashSet<string>();
        foreach (var c in candidates)
            if (Geo.PointInRings(lat, lng, Geo.UnpackRings(c.Geometry))) zoneCodes.Add(c.SchoolCode);

        if (zoneCodes.Count > 0)
        {
            var zoned = await schools.Schools.AsNoTracking()
                .Where(s => s.Sector == SchoolMapping.Government && s.Code != null && zoneCodes.Contains(s.Code)).ToListAsync(ct);
            items.AddRange(zoned.Select(s => ToItem(s, lat, lng, addressHidden, true)).Where(i => i != null)!);
        }

        if (!addressHidden)
        {
            // nearby government schools outside the zone, then private/Catholic/independent schools and childcare, all by distance
            items.AddRange(await NearbyAsync(lat, lng, opt.GovernmentSchoolRadiusKm,
                s => s.Sector == SchoolMapping.Government && s.Kind == SchoolKinds.School && (s.Code == null || !zoneCodes.Contains(s.Code)), ct, includeOutOfZone: true, perLevel: true));
            items.AddRange(await NearbyAsync(lat, lng, opt.PrivateSchoolRadiusKm, s => s.Sector == SchoolMapping.Private, ct));
            items.AddRange(await NearbyAsync(lat, lng, opt.ChildcareRadiusKm, s => s.Kind == SchoolKinds.Childcare, ct));
        }

        return Sort(items);
    }

    public static List<SchoolItemDto> Sort(IEnumerable<SchoolItemDto> items) =>
        items.OrderByDescending(i => i.InCatchment)
            .ThenBy(i => i.DistanceKm ?? double.MaxValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private async Task<IEnumerable<SchoolItemDto>> NearbyAsync(double lat, double lng, double radiusKm,
        System.Linq.Expressions.Expression<Func<School, bool>> filter, CancellationToken ct, bool includeOutOfZone = false, bool perLevel = false)
    {
        var dLat = radiusKm / 111.0;
        var dLng = radiusKm / (111.0 * Math.Max(0.2, Math.Cos(lat * Math.PI / 180)));
        var rows = await schools.Schools.AsNoTracking().Where(filter)
            .Where(s => s.Latitude >= lat - dLat && s.Latitude <= lat + dLat && s.Longitude >= lng - dLng && s.Longitude <= lng + dLng)
            .ToListAsync(ct);
        var items = rows.Select(s => ToItem(s, lat, lng, false, false, includeOutOfZone)).Where(i => i is { DistanceKm: { } d } && d <= radiusKm)
            .OrderBy(i => i!.DistanceKm).Select(i => i!);
        // government schools: the nearest few per level, so primary and secondary are both represented
        return perLevel ? items.GroupBy(i => i.Category).SelectMany(g => g.Take(MaxPerNearbyGroup)) : items.Take(MaxPerNearbyGroup);
    }

    public static SchoolItemDto? ToItem(School s, double lat, double lng, bool hideDistance, bool inCatchment, bool includeOutOfZone = false)
    {
        var category = SchoolMapping.Category(s, inCatchment, includeOutOfZone);
        if (category == null) return null;
        double? distance = hideDistance ? null : Math.Round(Geo.HaversineKm(lat, lng, s.Latitude, s.Longitude), 2);
        return new SchoolItemDto(s.Name, category, s.Kind == SchoolKinds.Childcare ? null : s.Sector, s.Level, s.YearRange, s.Gender, distance, inCatchment,
            hideDistance ? null : s.Latitude, hideDistance ? null : s.Longitude);
    }
}
