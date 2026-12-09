using System.Text.RegularExpressions;
using PropertySite.Api.Options;
using PropertySite.Api.Schools;

namespace PropertySite.Api.Nearby;

public static class Cat
{
    public const string Schools = "schools";
    public const string Childcare = "childcare";
    public const string Transport = "transport";
    public const string Shopping = "shopping";
    public const string Parks = "parks";
    public const string Health = "health";
    public const string Lifestyle = "lifestyle";

    public static readonly IReadOnlyList<(string Key, string Label)> All =
    [
        (Schools, "School Catchment Zones"), (Childcare, "Childcare"), (Transport, "Transport"),
        (Shopping, "Shopping"), (Parks, "Parks"), (Health, "Health"), (Lifestyle, "Cafes, fitness & libraries")
    ];
}

/// <summary>One kind of place. <see cref="Group"/> decides which Overpass query fetches it: "wide" for sparse features that need a large catchment (stations, hospitals), "local" for dense ones.</summary>
public record SubDef(string Key, string Category, string Label, string Group, double DefaultRadiusKm, int Priority, double DedupeKm);

public record CellPlan(string Key, string Group, double South, double West, double North, double East);

/// <summary>Pure rules (no I/O): categories, default radii, OSM tag mapping, grid cells and walking time. Unit tested.</summary>
public static partial class NearbyCatalog
{
    public const string Wide = "wide";
    public const string Local = "local";
    public const double CellDegrees = 0.05;
    public const string OsmSource = "OSM";

    public static readonly IReadOnlyList<SubDef> Subs =
    [
        new("Train", Cat.Transport, "Train station", Wide, 5, 0, 0.4),
        new("Metro", Cat.Transport, "Metro station", Wide, 5, 1, 0.4),
        new("LightRail", Cat.Transport, "Light rail stop", Wide, 5, 2, 0.3),
        new("Ferry", Cat.Transport, "Ferry wharf", Wide, 5, 3, 0.4),
        new("Bus", Cat.Transport, "Bus stop", Local, 0.6, 4, 0.15),
        new("Supermarket", Cat.Shopping, "Supermarket", Local, 3, 0, 0.1),
        new("ShoppingCentre", Cat.Shopping, "Shopping centre", Wide, 3, 1, 0.3),
        new("Park", Cat.Parks, "Park", Local, 2, 0, 0.1),
        new("Hospital", Cat.Health, "Hospital", Wide, 8, 0, 0.4),
        new("MedicalCentre", Cat.Health, "Medical centre", Local, 2, 1, 0.1),
        new("Library", Cat.Lifestyle, "Library", Local, 3, 0, 0.1),
        new("Cafe", Cat.Lifestyle, "Cafe", Local, 1, 1, 0.05),
        new("Restaurant", Cat.Lifestyle, "Restaurant", Local, 1, 2, 0.05),
        new("Gym", Cat.Lifestyle, "Gym", Local, 2, 3, 0.1),
    ];

    public static SubDef? Sub(string key) => Subs.FirstOrDefault(s => s.Key == key);

    public static double RadiusKm(SubDef s, NearbyOptions o) =>
        o.RadiiKm.TryGetValue(s.Key, out var r) && r > 0 ? r : s.DefaultRadiusKm;

    public static double GroupRadiusKm(string group, NearbyOptions o) =>
        Subs.Where(s => s.Group == group).Max(s => RadiusKm(s, o));

    /// <summary>Walking time: straight-line distance x 1.3 / 80 m per minute. Approximate and labelled as such in the UI.</summary>
    public static int WalkMinutes(double distanceMetres) => Math.Max(1, (int)Math.Ceiling(distanceMetres * 1.3 / 80.0));

    public static (int X, int Y) CellIndex(double lat, double lng) =>
        ((int)Math.Floor(lat / CellDegrees), (int)Math.Floor(lng / CellDegrees));

    /// <summary>
    /// The two cells (one per group) that cover every radius for a point. A cell is fetched with a margin equal to the group's largest radius,
    /// so any point inside the cell has all its places inside the fetched box.
    /// </summary>
    public static IReadOnlyList<CellPlan> CellsFor(double lat, double lng, NearbyOptions o)
    {
        var (ix, iy) = CellIndex(lat, lng);
        var plans = new List<CellPlan>();
        foreach (var group in new[] { Wide, Local })
        {
            var r = GroupRadiusKm(group, o);
            var s = ix * CellDegrees; var w = iy * CellDegrees;
            var n = s + CellDegrees; var e = w + CellDegrees;
            var dLat = r / 111.0 * 1.02 + 0.0005;
            var dLng = r / (111.0 * Math.Max(0.2, Math.Cos(Math.Max(Math.Abs(s), Math.Abs(n)) * Math.PI / 180))) * 1.02 + 0.0005;
            plans.Add(new CellPlan($"{group}:{r:0.#}:{ix}:{iy}", group, Math.Round(s - dLat, 5), Math.Round(w - dLng, 5), Math.Round(n + dLat, 5), Math.Round(e + dLng, 5)));
        }
        return plans;
    }

    // ---------- OpenStreetMap tag mapping ----------

    public static (string Category, string Sub)? MapOsm(IReadOnlyDictionary<string, string> t)
    {
        string? G(string k) => t.TryGetValue(k, out var v) ? v.Trim().ToLowerInvariant() : null;
        bool Yes(string k) => G(k) == "yes";
        static (string, string) R(string sub) => (Sub(sub)!.Category, sub);

        if (!t.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) return null;
        if (G("disused") == "yes" || G("abandoned") == "yes" || t.Keys.Any(k => k.StartsWith("disused:") || k.StartsWith("abandoned:") || k.StartsWith("proposed:") || k.StartsWith("construction:")))
            return null;
        if (G("railway") == "construction" || G("railway") == "proposed" || G("highway") == "proposed") return null;

        if (G("highway") == "bus_stop") return R("Bus");

        var railway = G("railway");
        var pt = G("public_transport");
        var station = G("station");
        if (G("amenity") == "ferry_terminal" || station == "ferry" || (pt == "station" && Yes("ferry") && !Yes("train"))) return R("Ferry");

        if (railway is "station" or "halt" or "tram_stop" || pt == "station")
        {
            if (station is "funicular" or "monorail" or "miniature") return null;
            if (railway == "tram_stop" || station == "light_rail" || ((Yes("light_rail") || Yes("tram")) && !Yes("train") && !Yes("subway"))) return R("LightRail");
            if (station == "subway" || (Yes("subway") && !Yes("train")) || MetroName().IsMatch(name)) return R("Metro");
            if (railway is "station" or "halt" || station == "train" || Yes("train")) return R("Train");
            if (pt == "station" && Yes("bus")) return R("Bus");
            return null;
        }

        if (G("shop") == "supermarket") return R("Supermarket");
        if (G("shop") == "mall") return R("ShoppingCentre");
        if (G("leisure") == "park") return R("Park");
        if (G("amenity") == "hospital" || G("healthcare") == "hospital") return R("Hospital");
        if (G("amenity") is "clinic" or "doctors" || G("healthcare") == "centre") return R("MedicalCentre");
        if (G("amenity") == "library") return R("Library");
        if (G("amenity") == "cafe") return R("Cafe");
        if (G("amenity") == "restaurant") return R("Restaurant");
        if (G("leisure") == "fitness_centre" || G("amenity") == "gym") return R("Gym");
        return null;
    }

    [GeneratedRegex(@"\bmetro\b", RegexOptions.IgnoreCase)] private static partial Regex MetroName();

    /// <summary>Overpass QL for one cell. `out center` returns a point for ways/relations too.</summary>
    public static string OverpassQuery(CellPlan c)
    {
        var b = FormattableString.Invariant($"({c.South},{c.West},{c.North},{c.East})");
        var body = c.Group == Wide
            ? $"""
               nwr["railway"~"^(station|halt|tram_stop)$"]{b};
               nwr["public_transport"="station"]{b};
               nwr["amenity"="ferry_terminal"]{b};
               nwr["amenity"="hospital"]{b};
               nwr["shop"="mall"]{b};
               """
            : $"""
               nwr["highway"="bus_stop"]{b};
               nwr["shop"="supermarket"]{b};
               nwr["leisure"~"^(park|fitness_centre)$"]{b};
               nwr["amenity"~"^(clinic|doctors|library|cafe|restaurant|gym)$"]{b};
               """;
        return $"[out:json][timeout:120];\n(\n{body}\n);\nout center tags;";
    }

    public static string NormalizeName(string name)
    {
        var n = name.ToLowerInvariant();
        n = StationWords().Replace(n, " ");
        return Regex.Replace(n, @"[^a-z0-9]+", " ").Trim();
    }

    [GeneratedRegex(@"\b(railway|train|metro|light rail|ferry|wharf|station|platform\s*\d*|stop)\b")] private static partial Regex StationWords();
}

/// <summary>Result row of the (cached, local) lookup.</summary>
public record PlaceHit(NearbyPlace Place, SubDef Sub, double DistanceM);

public static class NearbyRank
{
    /// <summary>Same-named places within the sub-type's dedupe distance are one place (a station mapped as node + relation, or both sides of a street); the nearest wins.</summary>
    public static List<PlaceHit> Dedupe(IEnumerable<PlaceHit> hits)
    {
        var kept = new List<PlaceHit>();
        foreach (var h in hits.OrderBy(h => h.DistanceM))
        {
            var norm = NearbyCatalog.NormalizeName(h.Place.Name);
            var dup = kept.Any(k => k.Sub.Key == h.Sub.Key && NearbyCatalog.NormalizeName(k.Place.Name) == norm &&
                Geo.HaversineKm(k.Place.Latitude, k.Place.Longitude, h.Place.Latitude, h.Place.Longitude) <= h.Sub.DedupeKm);
            if (!dup) kept.Add(h);
        }
        return kept;
    }
}
