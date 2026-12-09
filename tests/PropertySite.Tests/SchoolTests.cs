using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Schools;

namespace PropertySite.Tests;

public class SchoolTests
{
    [Fact]
    public void Haversine_matches_known_distances()
    {
        // Strathfield station to Burwood station is roughly 1 km
        var km = Geo.HaversineKm(-33.8794, 151.0937, -33.8773, 151.1044);
        Assert.InRange(km, 0.9, 1.4);
        Assert.Equal(0, Geo.HaversineKm(-33.9, 151.1, -33.9, 151.1), 6);
        Assert.InRange(Geo.HaversineKm(-33.8688, 151.2093, -37.8136, 144.9631), 700, 720); // Sydney - Melbourne
    }

    private static (double Lng, double Lat)[] Square(double lng, double lat, double size) =>
        [(lng, lat), (lng + size, lat), (lng + size, lat + size), (lng, lat + size), (lng, lat)];

    [Fact]
    public void PointInPolygon_handles_inside_outside_and_holes()
    {
        var outer = Square(151.0, -34.0, 0.1);
        var hole = Square(151.04, -33.96, 0.02);
        Assert.True(Geo.PointInRings(-33.95, 151.05 - 0.04, [outer]));
        Assert.False(Geo.PointInRings(-33.5, 151.05, [outer]));
        Assert.False(Geo.PointInRings(-33.95, 151.05, [outer, hole])); // inside the hole
        Assert.True(Geo.PointInRings(-33.99, 151.01, [outer, hole]));
    }

    [Fact]
    public void Rings_survive_pack_and_unpack()
    {
        var rings = new List<(double, double)[]> { Square(151.0, -34.0, 0.1), Square(151.5, -34.5, 0.2) };
        var back = Geo.UnpackRings(Geo.PackRings(rings));
        Assert.Equal(2, back.Count);
        Assert.Equal(rings[1], back[1]);
    }

    [Fact]
    public void Government_and_private_tag_mapping()
    {
        Assert.Equal(("Primary", "K-6"), SchoolMapping.FromGovernment("Primary School", "Kindergarten to Year 6"));
        Assert.Equal(("Secondary", "7-12"), SchoolMapping.FromGovernment("Secondary School", "Year 7 to Year 12"));
        Assert.Equal(("Combined", "K-12"), SchoolMapping.FromGovernment("Central/Community School", "Kindergarten to Year 12"));
        Assert.Equal("CoEd", SchoolMapping.Gender("Coed"));
        Assert.Equal("Girls", SchoolMapping.Gender("girls"));
        Assert.Equal("Boys", SchoolMapping.Gender("male"));
        Assert.Equal(("Combined", "K-12"), SchoolMapping.FromIsced("1;2;3"));
        Assert.Equal(("Primary", "K-6"), SchoolMapping.FromIsced("1"));
        Assert.Equal("Secondary", SchoolMapping.LevelFromName("St Example High School"));
    }

    [Fact]
    public void Category_depends_on_sector_level_and_catchment()
    {
        var gov = new School { Sector = SchoolMapping.Government, Level = "Secondary" };
        Assert.Equal("secondary", SchoolMapping.Category(gov, true));
        Assert.Null(SchoolMapping.Category(gov, false));
        Assert.Equal("primary", SchoolMapping.Category(new School { Sector = SchoolMapping.Government, Level = "Primary" }, true));
        Assert.Equal("private", SchoolMapping.Category(new School { Sector = SchoolMapping.Private }, false));
        Assert.Equal("childcare", SchoolMapping.Category(new School { Kind = SchoolKinds.Childcare }, false));
    }

    [Fact]
    public void Osm_import_skips_government_schools_and_non_schools_and_keeps_private()
    {
        var gov = new List<School> { new() { Name = "Burwood Public School", Latitude = -33.8770, Longitude = 151.1040, Sector = SchoolMapping.Government } };
        static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();
        var els = new[]
        {
            El("""{"type":"node","id":1,"lat":-33.8771,"lon":151.1041,"tags":{"amenity":"school","name":"Burwood Public School"}}"""),
            El("""{"type":"node","id":2,"lat":-33.88,"lon":151.10,"tags":{"amenity":"school","name":"St Example College","isced:level":"1;2;3","school:gender":"girls"}}"""),
            El("""{"type":"node","id":3,"lat":-33.88,"lon":151.11,"tags":{"amenity":"school","name":"Happy Piano Music School"}}"""),
            El("""{"type":"node","id":4,"lat":-33.88,"lon":151.12,"tags":{"amenity":"childcare","name":"Little Stars"}}"""),
            El("""{"type":"node","id":5,"lat":-33.89,"lon":151.12,"tags":{"amenity":"school","name":"Some Operator Gov","operator:type":"government"}}"""),
        };
        var result = SchoolDataImporter.MapOsm(els, gov);
        Assert.Equal(2, result.Count);
        var priv = result.Single(s => s.Kind == SchoolKinds.School);
        Assert.Equal(("St Example College", SchoolMapping.Private, "Combined", "K-12", "Girls"), (priv.Name, priv.Sector, priv.Level, priv.YearRange, priv.Gender));
        Assert.Contains(result, s => s.Kind == SchoolKinds.Childcare && s.Name == "Little Stars");
    }

    private static async Task<(SchoolService svc, SqliteConnection conn)> Seed()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var db = new SchoolDbContext(new DbContextOptionsBuilder<SchoolDbContext>().UseSqlite(conn).Options);
        await db.Database.EnsureCreatedAsync();
        var ring = Square(151.0, -34.0, 0.1);
        db.Schools.AddRange(
            new School { Code = "1", Name = "Zone Primary", Sector = SchoolMapping.Government, Level = "Primary", YearRange = "K-6", Gender = "CoEd", Latitude = -33.97, Longitude = 151.03 },
            new School { Code = "2", Name = "Out Of Zone High", Sector = SchoolMapping.Government, Level = "Secondary", Latitude = -33.96, Longitude = 151.04 },
            new School { Name = "Nearby Private", Sector = SchoolMapping.Private, Level = "Combined", Latitude = -33.95, Longitude = 151.06 },
            new School { Name = "Little Stars", Kind = SchoolKinds.Childcare, Latitude = -33.951, Longitude = 151.051 });
        db.Catchments.Add(new SchoolCatchment
        {
            SchoolCode = "1", Name = "Zone PS", CatchType = "PRIMARY", Level = "Primary",
            MinLat = -34.0, MaxLat = -33.9, MinLng = 151.0, MaxLng = 151.1, Geometry = Geo.PackRings([ring])
        });
        await db.SaveChangesAsync();
        var svc = new SchoolService(null!, db, Microsoft.Extensions.Options.Options.Create(new SchoolDataOptions()));
        return (svc, conn);
    }

    [Fact]
    public async Task Visible_address_gets_zone_school_first_then_nearby_with_distances()
    {
        var (svc, conn) = await Seed();
        using var _ = conn;
        var items = await svc.BuildAsync(-33.95, 151.05, addressHidden: false, CancellationToken.None);
        Assert.Equal("Zone Primary", items[0].Name);
        Assert.True(items[0].InCatchment);
        Assert.All(items, i => Assert.NotNull(i.DistanceKm));
        // a government school outside the zone is now listed after the zone school, flagged as not in catchment
        Assert.Contains(items, i => i.Name == "Out Of Zone High" && !i.InCatchment && i.Category == "secondary");
        Assert.Contains(items, i => i.Category == "private");
        Assert.Contains(items, i => i.Category == "childcare");
        Assert.Equal(items.Skip(1).OrderBy(i => i.DistanceKm).Select(i => i.Name), items.Skip(1).Select(i => i.Name));
    }

    [Fact]
    public async Task Hidden_address_exposes_zone_names_only_and_no_distances()
    {
        var (svc, conn) = await Seed();
        using var _ = conn;
        var items = await svc.BuildAsync(-33.95, 151.05, addressHidden: true, CancellationToken.None);
        var only = Assert.Single(items);
        Assert.Equal("Zone Primary", only.Name);
        Assert.Null(only.DistanceKm);
    }
}
