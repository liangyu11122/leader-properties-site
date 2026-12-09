using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Nearby;
using PropertySite.Api.Options;
using PropertySite.Api.Schools;

namespace PropertySite.Tests;

public class NearbyTests : IAsyncLifetime
{
    private readonly SqliteConnection _appConn = new("Data Source=:memory:");
    private readonly SqliteConnection _schoolConn = new("Data Source=:memory:");
    private AppDbContext _db = null!;
    private SchoolDbContext _schools = null!;
    private readonly NearbyOptions _opt = new() { MinIntervalSeconds = 0 };

    public async Task InitializeAsync()
    {
        await _appConn.OpenAsync(); await _schoolConn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_appConn).Options);
        await _db.Database.EnsureCreatedAsync();
        _schools = new SchoolDbContext(new DbContextOptionsBuilder<SchoolDbContext>().UseSqlite(_schoolConn).Options);
        await _schools.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync(); await _schools.DisposeAsync();
        await _appConn.DisposeAsync(); await _schoolConn.DisposeAsync();
    }

    // ---------- category mapping ----------

    private static (string, string)? Map(params (string, string)[] tags) =>
        NearbyCatalog.MapOsm(tags.ToDictionary(t => t.Item1, t => t.Item2));

    [Fact]
    public void Osm_tags_map_to_categories()
    {
        Assert.Equal(("transport", "Train"), Map(("railway", "station"), ("name", "Burwood Station"), ("station", "train")));
        Assert.Equal(("transport", "Metro"), Map(("railway", "station"), ("name", "Sydenham Metro"), ("station", "subway")));
        Assert.Equal(("transport", "Metro"), Map(("railway", "station"), ("name", "Chatswood Metro Station")));
        Assert.Equal(("transport", "LightRail"), Map(("railway", "tram_stop"), ("name", "Dulwich Hill")));
        Assert.Equal(("transport", "LightRail"), Map(("railway", "station"), ("station", "light_rail"), ("name", "Central Chalmers Street")));
        Assert.Equal(("transport", "Ferry"), Map(("amenity", "ferry_terminal"), ("name", "Circular Quay Wharf")));
        Assert.Equal(("transport", "Bus"), Map(("highway", "bus_stop"), ("name", "Burwood Rd at Park Ave")));
        Assert.Equal(("shopping", "Supermarket"), Map(("shop", "supermarket"), ("name", "Woolworths")));
        Assert.Equal(("shopping", "ShoppingCentre"), Map(("shop", "mall"), ("name", "Westfield Burwood")));
        Assert.Equal(("parks", "Park"), Map(("leisure", "park"), ("name", "Burwood Park")));
        Assert.Equal(("health", "Hospital"), Map(("amenity", "hospital"), ("name", "Concord Hospital")));
        Assert.Equal(("health", "MedicalCentre"), Map(("amenity", "doctors"), ("name", "Burwood Medical")));
        Assert.Equal(("lifestyle", "Library"), Map(("amenity", "library"), ("name", "Burwood Library")));
        Assert.Equal(("lifestyle", "Cafe"), Map(("amenity", "cafe"), ("name", "Bean There")));
        Assert.Equal(("lifestyle", "Gym"), Map(("leisure", "fitness_centre"), ("name", "Anytime")));
    }

    [Fact]
    public void Osm_tags_without_name_or_disused_or_unknown_are_ignored()
    {
        Assert.Null(Map(("highway", "bus_stop")));
        Assert.Null(Map(("railway", "station"), ("name", "Old Station"), ("disused", "yes")));
        Assert.Null(Map(("railway", "station"), ("name", "Future"), ("proposed:railway", "station")));
        Assert.Null(Map(("amenity", "bench"), ("name", "x")));
    }

    [Fact]
    public void Overpass_response_is_parsed_with_centres_and_errors_detected()
    {
        const string json = """
            {"elements":[
              {"type":"node","id":1,"lat":-33.87,"lon":151.10,"tags":{"railway":"station","name":"Burwood","operator":"Sydney Trains"}},
              {"type":"way","id":2,"center":{"lat":-33.88,"lon":151.11},"tags":{"leisure":"park","name":"Burwood Park"}},
              {"type":"node","id":3,"lat":-33.0,"lon":151.0,"tags":{"amenity":"bench"}}]}
            """;
        var list = OverpassPlaceProvider.ParseResponse(json);
        Assert.Equal(2, list.Count);
        Assert.Equal("way/2", list[1].SourceId);
        Assert.Equal(-33.88, list[1].Lat);
        Assert.Contains("Sydney Trains", list[0].Attributes);
        Assert.Throws<OverpassException>(() => OverpassPlaceProvider.ParseResponse("""{"elements":[],"remark":"runtime error: Query timed out"}"""));
    }

    // ---------- radii, walking time, cells ----------

    [Fact]
    public void Walking_time_uses_detour_factor_and_default_radii_match_the_brief()
    {
        Assert.Equal(1, NearbyCatalog.WalkMinutes(10));
        Assert.Equal(17, NearbyCatalog.WalkMinutes(1000)); // 1000 * 1.3 / 80 = 16.25
        double R(string k) => NearbyCatalog.RadiusKm(NearbyCatalog.Sub(k)!, new NearbyOptions());
        Assert.Equal(5, R("Train")); Assert.Equal(5, R("Metro")); Assert.Equal(5, R("LightRail"));
        Assert.Equal(0.6, R("Bus")); Assert.Equal(3, R("Supermarket")); Assert.Equal(2, R("Park")); Assert.Equal(8, R("Hospital"));
        Assert.Equal(2, NearbyCatalog.RadiusKm(NearbyCatalog.Sub("Park")!, new NearbyOptions { RadiiKm = { ["Park"] = 2 } }));
        Assert.Equal(4, NearbyCatalog.RadiusKm(NearbyCatalog.Sub("Park")!, new NearbyOptions { RadiiKm = { ["Park"] = 4 } }));
    }

    [Fact]
    public void Cells_cover_every_radius_and_are_shared_by_neighbouring_listings()
    {
        var a = NearbyCatalog.CellsFor(-33.8770, 151.1040, _opt);
        var b = NearbyCatalog.CellsFor(-33.8790, 151.1010, _opt);
        Assert.Equal(a.Select(c => c.Key), b.Select(c => c.Key));
        Assert.Equal(2, a.Count);
        foreach (var cell in a)
        {
            var radius = NearbyCatalog.GroupRadiusKm(cell.Group, _opt);
            Assert.True(Geo.HaversineKm(-33.8770, 151.1040, -33.8770, cell.West) >= radius);
            Assert.True(Geo.HaversineKm(-33.8770, 151.1040, cell.North, 151.1040) >= radius);
            Assert.True(Geo.HaversineKm(-33.8770, 151.1040, cell.South, 151.1040) >= radius);
            Assert.True(Geo.HaversineKm(-33.8770, 151.1040, -33.8770, cell.East) >= radius);
        }
    }

    // ---------- enrichment + caching ----------

    private sealed class FakeProvider : INearbyPlaceProvider
    {
        public string Name => "Fake";
        public int Calls;
        public bool Fail;
        public List<FetchedPlace> Places = [];
        public Task<IReadOnlyList<FetchedPlace>> FetchAsync(CellPlan cell, CancellationToken ct)
        {
            Calls++;
            if (Fail) throw new OverpassException("HTTP 429", true);
            // only return what belongs to the group, as the real query would
            var ids = cell.Group == NearbyCatalog.Wide ? new[] { "Train", "Hospital" } : new[] { "Bus", "Park", "Supermarket" };
            return Task.FromResult<IReadOnlyList<FetchedPlace>>(Places.Where(p => ids.Contains(p.Subcategory)).ToList());
        }
    }

    private static FetchedPlace Place(string sub, string name, double lat, double lng, string id) =>
        new(NearbyCatalog.Sub(sub)!.Category, sub, name, lat, lng, "OSM", id, null);

    private static List<FetchedPlace> Sample() =>
    [
        Place("Train", "Burwood Station", -33.8773, 151.1044, "node/1"),
        Place("Train", "Burwood Railway Station", -33.8774, 151.1045, "relation/9"), // duplicate of the node
        Place("Train", "Far Away Station", -33.70, 151.30, "node/2"),
        Place("Bus", "Burwood Rd at Park Ave", -33.8780, 151.1050, "node/3"),
        Place("Bus", "Distant Bus Stop", -33.8900, 151.1200, "node/4"),
        Place("Park", "Burwood Park", -33.8790, 151.1030, "way/5"),
        Place("Supermarket", "Woolworths", -33.8760, 151.1060, "node/6"),
        Place("Hospital", "Concord Hospital", -33.8380, 151.1010, "way/7"),
    ];

    private NearbyEnrichmentService Service(FakeProvider provider)
    {
        var schoolSvc = new SchoolService(_db, _schools, Options.Create(new SchoolDataOptions()));
        return new NearbyEnrichmentService(_db, _schools, schoolSvc, [provider], new TestOptionsMonitor<NearbyOptions>(_opt), NullLogger<NearbyEnrichmentService>.Instance);
    }

    private async Task<Property> AddProperty(string ext, double? lat, double? lng, bool displayAddress = true, bool hideNearby = false, ListingStatus status = ListingStatus.Current)
    {
        var p = new Property
        {
            ExternalId = ext, Suburb = "Burwood", State = "NSW", Postcode = "2134", StreetName = "Burwood", StreetType = "Road", StreetNo = "1",
            Latitude = lat, Longitude = lng, DisplayAddress = displayAddress, HideNearby = hideNearby, Status = status
        };
        _db.Properties.Add(p);
        await _db.SaveChangesAsync();
        return p;
    }

    [Fact]
    public async Task Enrichment_fetches_each_cell_once_and_caches_for_neighbours_and_later_passes()
    {
        var provider = new FakeProvider { Places = Sample() };
        var svc = Service(provider);
        var p1 = await AddProperty("A", -33.8770, 151.1040);
        var p2 = await AddProperty("B", -33.8790, 151.1010);

        var pass = await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(2, provider.Calls);        // one wide + one local cell shared by both listings
        Assert.Equal(2, pass.CellsFetched);
        var counts = await svc.GetCountsAsync(CancellationToken.None);
        Assert.Equal(2, counts.Enriched); Assert.Equal(0, counts.Pending); Assert.Equal(0, counts.Failed);

        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(2, provider.Calls);        // cached: nothing refetched

        var p3 = await AddProperty("C", -33.8795, 151.1010);
        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(2, provider.Calls);        // a new listing in the same cell costs no request
        Assert.Equal(3, (await svc.GetCountsAsync(CancellationToken.None)).Enriched);
        Assert.NotEqual(0, p1.Id + p2.Id + p3.Id);

        await svc.RunPassAsync(true, CancellationToken.None);
        Assert.Equal(4, provider.Calls);        // force refetches
        Assert.Equal(await _schools.NearbyPlaces.CountAsync(), (await _schools.NearbyPlaces.Select(x => x.Uid).Distinct().CountAsync())); // idempotent upsert, no duplicates
    }

    [Fact]
    public async Task Stale_cells_are_refreshed_and_vanished_places_removed()
    {
        var provider = new FakeProvider { Places = Sample() };
        var svc = Service(provider);
        await AddProperty("A", -33.8770, 151.1040);
        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.True(await _schools.NearbyPlaces.AnyAsync(x => x.Name == "Woolworths"));

        provider.Places.RemoveAll(p => p.Name == "Woolworths");
        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(2, provider.Calls); // still fresh

        await _schools.NearbyCells.ExecuteUpdateAsync(s => s.SetProperty(c => c.FetchedUtc, DateTime.UtcNow.AddDays(-45)));
        _schools.ChangeTracker.Clear();
        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(4, provider.Calls); // monthly refresh
        Assert.False(await _schools.NearbyPlaces.AnyAsync(x => x.Name == "Woolworths"));
    }

    [Fact]
    public async Task Rate_limited_fetch_is_recorded_with_backoff_and_recovers_later()
    {
        var provider = new FakeProvider { Places = Sample(), Fail = true };
        var svc = Service(provider);
        await AddProperty("A", -33.8770, 151.1040);

        await svc.RunPassAsync(false, CancellationToken.None);
        var counts = await svc.GetCountsAsync(CancellationToken.None);
        Assert.Equal(1, counts.Failed); Assert.Equal(0, counts.Enriched);
        Assert.Equal(2, counts.CellsFailed);
        var calls = provider.Calls;

        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(calls, provider.Calls); // not retried before NextAttemptUtc

        provider.Fail = false;
        await _schools.NearbyCells.ExecuteUpdateAsync(s => s.SetProperty(c => c.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)));
        _schools.ChangeTracker.Clear();
        await svc.RunPassAsync(false, CancellationToken.None);
        counts = await svc.GetCountsAsync(CancellationToken.None);
        Assert.Equal(1, counts.Enriched); Assert.Equal(0, counts.Failed);
    }

    [Fact]
    public async Task Listings_without_coordinates_hidden_by_agent_or_withdrawn_are_not_fetched()
    {
        var provider = new FakeProvider { Places = Sample() };
        var svc = Service(provider);
        await AddProperty("NOCOORD", null, null);
        await AddProperty("HIDDEN", -33.8770, 151.1040, hideNearby: true);
        await AddProperty("GONE", -33.8770, 151.1040, status: ListingStatus.Withdrawn);
        await svc.RunPassAsync(false, CancellationToken.None);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(1, (await svc.GetCountsAsync(CancellationToken.None)).NoCoordinates);
    }

    [Theory]
    [InlineData(ListingStatus.Sold)]
    [InlineData(ListingStatus.Leased)]
    public async Task Sold_and_leased_listings_are_enriched_and_end_up_ready(ListingStatus status)
    {
        var provider = new FakeProvider { Places = Sample() };
        var p = await AddProperty("SOLD", -33.8770, 151.1040, status: status);
        var svc = await Seeded(provider);
        var dto = (await svc.GetForPropertyAsync(p.Id, null, CancellationToken.None))!;
        Assert.Equal("ready", dto.Status);
        Assert.Contains(dto.Groups, g => g.Category == "transport");
    }

    [Fact]
    public async Task Status_is_pending_only_while_a_pass_will_still_process_the_listing()
    {
        var p = await AddProperty("NEW", -33.8770, 151.1040);
        var schoolSvc = new SchoolService(_db, _schools, Options.Create(new SchoolDataOptions()));
        var waiting = new NearbyService(_db, _schools, schoolSvc, Options.Create(_opt)); // enrichment on, not run yet
        Assert.Equal("pending", (await waiting.GetForPropertyAsync(p.Id, null, CancellationToken.None))!.Status);

        var off = new NearbyService(_db, _schools, schoolSvc, Options.Create(new NearbyOptions { Enabled = false }));
        Assert.Equal("ready", (await off.GetForPropertyAsync(p.Id, null, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task Withdrawn_listing_has_no_nearby_page()
    {
        var p = await AddProperty("GONE", -33.8770, 151.1040, status: ListingStatus.Withdrawn);
        var svc = await Seeded(new FakeProvider { Places = Sample() });
        Assert.Null(await svc.GetForPropertyAsync(p.Id, null, CancellationToken.None));
    }

    // ---------- reading: ordering, radii, hidden address ----------

    private async Task<NearbyService> Seeded(FakeProvider provider)
    {
        await Service(provider).RunPassAsync(false, CancellationToken.None);
        var schoolSvc = new SchoolService(_db, _schools, Options.Create(new SchoolDataOptions()));
        return new NearbyService(_db, _schools, schoolSvc, Options.Create(_opt));
    }

    [Fact]
    public async Task Visible_listing_gets_grouped_sorted_deduplicated_places_within_radius()
    {
        var provider = new FakeProvider { Places = Sample() };
        var p = await AddProperty("A", -33.8770, 151.1040);
        var svc = await Seeded(provider);

        var dto = (await svc.GetForPropertyAsync(p.Id, null, CancellationToken.None))!;
        Assert.Equal("ready", dto.Status);
        Assert.False(dto.AddressHidden);
        Assert.NotNull(dto.Lat);
        var transport = dto.Groups.Single(g => g.Category == "transport").Items;
        Assert.Single(transport, i => i.Subcategory == "Train");                      // node + relation merged, far station beyond 5 km dropped
        Assert.DoesNotContain(transport, i => i.Name == "Distant Bus Stop");           // beyond the 600 m bus radius
        Assert.Equal("Train", transport[0].Subcategory);                               // train before bus
        Assert.All(dto.Groups.SelectMany(g => g.Items), i => { Assert.NotNull(i.DistanceM); Assert.NotNull(i.WalkMinutes); Assert.NotNull(i.Lat); });
        Assert.Contains(dto.Groups, g => g.Category == "health" && g.Items.Any(i => i.Name == "Concord Hospital"));
        Assert.Contains(dto.Attributions, a => a.Contains("OpenStreetMap"));

        var only = (await svc.GetForPropertyAsync(p.Id, "parks", CancellationToken.None))!;
        Assert.Equal("parks", Assert.Single(only.Groups).Category);
    }

    [Fact]
    public async Task Hidden_address_returns_no_coordinates_distances_or_non_school_places()
    {
        var provider = new FakeProvider { Places = Sample() };
        var p = await AddProperty("H", -33.8770, 151.1040, displayAddress: false);
        var svc = await Seeded(provider);

        var dto = (await svc.GetForPropertyAsync(p.Id, null, CancellationToken.None))!;
        Assert.True(dto.AddressHidden);
        Assert.Equal("hidden-address", dto.Status);
        Assert.Null(dto.Lat); Assert.Null(dto.Lng);
        Assert.All(dto.Groups.SelectMany(g => g.Items), i =>
        {
            Assert.Equal("schools", i.Category);
            Assert.Null(i.DistanceM); Assert.Null(i.WalkMinutes); Assert.Null(i.Lat); Assert.Null(i.Lng);
        });
    }

    [Fact]
    public async Task Hide_whats_around_flag_hides_everything()
    {
        var p = await AddProperty("N", -33.8770, 151.1040, hideNearby: true);
        var svc = await Seeded(new FakeProvider { Places = Sample() });
        var dto = (await svc.GetForPropertyAsync(p.Id, null, CancellationToken.None))!;
        Assert.True(dto.HiddenByAgent);
        Assert.Empty(dto.Groups);
        Assert.Null(dto.Lat);
        Assert.Null(await svc.GetForPropertyAsync(99999, null, CancellationToken.None));
    }
}

internal sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
