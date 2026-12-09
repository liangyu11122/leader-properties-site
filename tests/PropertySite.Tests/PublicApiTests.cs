using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Sync;

namespace PropertySite.Tests;

/// <summary>Boots the real app against a temp copy of sample-feed/, syncs it once and adds a few hand-made rows.</summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string HiddenWithPin = "TEST-HIDDEN";
    public const string OpenHome = "TEST-OPEN";
    public const string Withdrawn = "TEST-GONE";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-api-" + Guid.NewGuid().ToString("N"));
    private WebApplicationFactory<Program> _factory = null!;
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _factory.Services;

    public static string RepoFolder(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, name);
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException(name);
    }

    public async Task InitializeAsync()
    {
        var feed = Path.Combine(_dir, "feed");
        Directory.CreateDirectory(feed);
        foreach (var f in Directory.GetFiles(RepoFolder("sample-feed"))) File.Copy(f, Path.Combine(feed, Path.GetFileName(f)));

        // A stub SPA shell, so the index.html fallback is always active (as in a built/-Single deployment) and the JSON-404 catch-all is really exercised.
        var web = Path.Combine(_dir, "wwwroot");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "index.html"), "<!doctype html><title>spa-shell</title>");

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseWebRoot(web);
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, "data"));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Sync:MinFileAgeSeconds", "0");
            b.UseSetting("Sync:DownloadRemoteImages", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Source", "Local");
            b.UseSetting("Feed:Local:Path", feed);
            b.UseSetting("Mail:Mode", "Pickup");
            b.UseSetting("Admin:Password", "");
        });
        Client = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<FeedSyncService>().RunAsync("test", default);
        Assert.True(run.Success, run.Message);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Properties.AddRange(
            new Property
            {
                ExternalId = HiddenWithPin, ListingType = ListingType.Sale, PropertyType = "House", DisplayAddress = false,
                StreetNo = "7", StreetName = "Secret", StreetType = "Court", Suburb = "Testville", State = "NSW", Postcode = "2999",
                Latitude = -33.9, Longitude = 151.1, Price = 3_000_000
            },
            new Property
            {
                ExternalId = OpenHome, ListingType = ListingType.Rent, PropertyType = "Unit",
                StreetNo = "1", StreetName = "Open", StreetType = "Road", Suburb = "Testville", State = "NSW", Postcode = "2999", Price = 500,
                Inspections = [new Inspection { Start = DateTime.UtcNow.AddDays(30), End = DateTime.UtcNow.AddDays(30).AddMinutes(30) }]
            },
            new Property
            {
                ExternalId = Withdrawn, ListingType = ListingType.Sale, Status = ListingStatus.Withdrawn, PropertyType = "House",
                StreetNo = "9", StreetName = "Gone", StreetType = "Lane", Suburb = "Testville", State = "NSW", Postcode = "2999"
            });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }
}

public class PublicApiTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private HttpClient Http => fx.Client;

    private async Task<JsonElement> GetJson(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await Http.GetAsync(url);
        Assert.Equal(expected, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private async Task<List<JsonElement>> Items(string query) =>
        (await GetJson("/api/properties?pageSize=60&" + query)).GetProperty("items").EnumerateArray().ToList();

    private static string[] Ids(IEnumerable<JsonElement> items) => items.Select(i => i.GetProperty("externalId").GetString()!).OrderBy(x => x).ToArray();

    private async Task<int> IdOf(string externalId) =>
        (await Items("status=all")).Single(i => i.GetProperty("externalId").GetString() == externalId).GetProperty("id").GetInt32();

    [Fact]
    public async Task Default_list_is_current_listings_only()
    {
        var page = await GetJson("/api/properties?pageSize=60");
        Assert.Equal(14, page.GetProperty("total").GetInt32()); // 12 sample + 2 hand-made (withdrawn one excluded)
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.All(items, i => Assert.Equal("current", i.GetProperty("status").GetString()));
        Assert.DoesNotContain("1P10801", Ids(items));
        Assert.DoesNotContain(ApiFixture.Withdrawn, Ids(items));
    }

    [Fact]
    public async Task Listing_type_and_sold_status_filters()
    {
        var rent = await Items("listingType=rent");
        Assert.Equal(new[] { "2R20011", "2R20014", "CSV-2002", ApiFixture.OpenHome }.OrderBy(x => x), Ids(rent));
        Assert.All(rent, i => Assert.Equal("rent", i.GetProperty("listingType").GetString()));

        var sold = await Items("status=sold");
        Assert.Equal(["1P10801", "1P10802", "1P10803", "1P10804", "2R20015"], Ids(sold));
    }

    [Fact]
    public async Task Suburb_beds_and_price_filters_combine()
    {
        Assert.Equal(["1P10957", "1P10970", "1P10999", "CSV-2001"], Ids(await Items("listingType=sale&suburb=Burwood")));
        Assert.Equal(["1P10951", "1P10960", "1P10970", "1P10999"], Ids(await Items("listingType=sale&minBeds=4")));
        Assert.Equal(["1P10948", "1P10960", "CSV-2001"], Ids(await Items("listingType=sale&maxPrice=1000000")));
        Assert.Equal(["1P10948", "1P10960", "CSV-2001"], Ids(await Items("listingType=sale&maxPrice=1000000&minPrice=800000")));
        Assert.Equal(["1P10948"], Ids(await Items("listingType=sale&maxPrice=950000&minPrice=880000&minBeds=2&minBaths=2")));
        Assert.Equal(["1P10951", "1P10999", "JSON-1001", ApiFixture.HiddenWithPin], Ids(await Items("propertyType=House&listingType=sale&minPrice=1400000")));
    }

    private static List<double?> Prices(IEnumerable<JsonElement> items) =>
        items.Select(i => i.GetProperty("price").ValueKind == JsonValueKind.Null ? (double?)null : i.GetProperty("price").GetDouble()).ToList();

    [Fact]
    public async Task Sorting_orders_by_price_with_unpriced_last()
    {
        foreach (var (sort, descending) in new[] { ("priceAsc", false), ("priceDesc", true) })
        {
            var prices = Prices(await Items("listingType=sale&sort=" + sort));
            var priced = prices.TakeWhile(p => p != null).Select(p => p!.Value).ToList();
            Assert.True(priced.Count >= 8);
            Assert.Equal(descending ? priced.OrderByDescending(p => p) : priced.OrderBy(p => p), priced);
            Assert.All(prices.Skip(priced.Count), p => Assert.Null(p));
        }
        // 1P10970's price is hidden (display="no"), so the highest visible price is the hand-made 3,000,000 listing
        Assert.Equal(3_000_000, Prices(await Items("listingType=sale&sort=priceDesc"))[0]);
    }

    [Fact]
    public async Task Paging_is_stable_and_clamped()
    {
        var p1 = await GetJson("/api/properties?pageSize=5&page=1&sort=priceAsc");
        var p2 = await GetJson("/api/properties?pageSize=5&page=2&sort=priceAsc");
        Assert.Equal(14, p1.GetProperty("total").GetInt32());
        Assert.Equal(5, p1.GetProperty("items").GetArrayLength());
        Assert.Empty(Ids(p1.GetProperty("items").EnumerateArray()).Intersect(Ids(p2.GetProperty("items").EnumerateArray())));
        Assert.Equal(2, p2.GetProperty("page").GetInt32());
        Assert.Equal(4, (await GetJson("/api/properties?pageSize=5&page=3")).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await GetJson("/api/properties?pageSize=5&page=4")).GetProperty("items").GetArrayLength());

        var clamped = await GetJson("/api/properties?pageSize=5000&page=0");
        Assert.Equal(60, clamped.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, clamped.GetProperty("page").GetInt32());
    }

    [Fact]
    public async Task Free_text_search_matches_suburb_and_listing_id_and_escapes_wildcards()
    {
        Assert.Equal(["1P10948", "2R20011"], Ids(await Items("q=strathfield")));
        Assert.Equal(["1P10948"], Ids(await Items("q=1P10948")));
        Assert.Empty(await Items("q=%25"));
        Assert.Empty(await Items("q=nosuchplace"));
    }

    [Fact]
    public async Task Hidden_address_is_not_searchable_or_exposed()
    {
        // "Hidden" is the street name of sample listing 1P10970 and "Secret" of the hand-made one
        Assert.Empty(await Items("q=Hidden"));
        Assert.Empty(await Items("q=Secret"));

        foreach (var ext in new[] { "1P10970", ApiFixture.HiddenWithPin })
        {
            var summary = (await Items("status=all")).Single(i => i.GetProperty("externalId").GetString() == ext);
            Assert.Equal(JsonValueKind.Null, summary.GetProperty("streetAddress").ValueKind);

            var raw = await (await Http.GetAsync("/api/properties/" + summary.GetProperty("id").GetInt32())).Content.ReadAsStringAsync();
            Assert.DoesNotContain("Hidden", raw);
            Assert.DoesNotContain("Secret", raw);
            using var detail = JsonDocument.Parse(raw);
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty("streetAddress").ValueKind);
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty("latitude").ValueKind);
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty("longitude").ValueKind);
            Assert.StartsWith(detail.RootElement.GetProperty("suburb").GetString()!, detail.RootElement.GetProperty("fullAddress").GetString());
        }
    }

    [Fact]
    public async Task Detail_returns_address_images_agents_and_coordinates_for_public_listings()
    {
        var d = await GetJson("/api/properties/" + await IdOf("1P10948"));
        Assert.Equal("203/39 Cooper Street", d.GetProperty("streetAddress").GetString());
        Assert.Equal("203/39 Cooper Street, Strathfield NSW 2135", d.GetProperty("fullAddress").GetString());
        Assert.Equal(890000, d.GetProperty("price").GetDouble());
        Assert.True(d.GetProperty("images").GetArrayLength() >= 1);
        Assert.True(d.GetProperty("agents").GetArrayLength() >= 1);
        Assert.Equal("strathfield-nsw-2135", d.GetProperty("suburbSlug").GetString());
    }

    [Fact]
    public async Task Stress_listing_exposes_all_one_hundred_images()
    {
        var d = await GetJson("/api/properties/" + await IdOf("1P10999"));
        Assert.Equal(100, d.GetProperty("images").GetArrayLength());
    }

    [Fact]
    public async Task Open_home_filter_and_next_inspection()
    {
        var open = await Items("openHomes=true");
        Assert.Equal([ApiFixture.OpenHome], Ids(open.Where(i => i.GetProperty("suburb").GetString() == "Testville")));
        Assert.Equal(JsonValueKind.String, open.Single(i => i.GetProperty("externalId").GetString() == ApiFixture.OpenHome).GetProperty("nextInspectionStart").ValueKind);
    }

    [Theory]
    [InlineData("/api/properties/999999")]
    [InlineData("/api/properties/abc")]
    [InlineData("/api/properties/12%EF%BC%89%E6%9C%89")]
    [InlineData("/api/suburbs/no-such-suburb-nsw-0000")]
    [InlineData("/api/unknown-endpoint")]
    [InlineData("/api/properties/1/unknown")]
    public async Task Unknown_resources_are_404_without_leaking_internals(string url)
    {
        var res = await Http.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain("   at ", body);
        Assert.DoesNotContain("<html", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Withdrawn_listing_is_not_served()
    {
        using var scope = fx.Services.CreateScope();
        var id = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Properties
            .Where(p => p.ExternalId == ApiFixture.Withdrawn).Select(p => p.Id).SingleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Http.GetAsync("/api/properties/" + id)).StatusCode);
    }

    [Fact]
    public async Task Filters_and_suggestions_reflect_the_data()
    {
        var f = await GetJson("/api/properties/filters");
        Assert.Contains(f.GetProperty("suburbs").EnumerateArray(), s => s.GetProperty("suburb").GetString() == "Burwood");
        Assert.Contains("Townhouse", f.GetProperty("propertyTypes").EnumerateArray().Select(x => x.GetString()));

        var hits = (await GetJson("/api/properties/suggest?q=burw")).EnumerateArray().ToList();
        Assert.Contains(hits, h => h.GetProperty("slug").GetString() == "burwood-nsw-2134");
        Assert.Empty((await GetJson("/api/properties/suggest?q=b")).EnumerateArray());
    }

    [Fact]
    public async Task Suburb_list_and_profile_are_derived_from_listings()
    {
        var list = (await GetJson("/api/suburbs")).EnumerateArray().ToList();
        var burwood = list.Single(s => s.GetProperty("slug").GetString() == "burwood-nsw-2134");
        Assert.Equal(4, burwood.GetProperty("forSale").GetInt32());
        Assert.Equal(1, burwood.GetProperty("forRent").GetInt32());

        var detail = await GetJson("/api/suburbs/burwood-nsw-2134");
        Assert.Equal("Burwood", detail.GetProperty("suburb").GetString());
        Assert.True(detail.GetProperty("stats").GetProperty("medianSalePrice").GetDouble() > 0);
    }

    [Fact]
    public async Task Site_endpoint_lists_the_agent_team()
    {
        var site = await GetJson("/api/site");
        Assert.True(site.GetProperty("team").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Agent_ids_in_the_directory_are_unique()
    {
        var site = await GetJson("/api/site");
        var ids = site.GetProperty("team").EnumerateArray().Select(t => t.GetProperty("id").GetString()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task Enquiry_is_accepted_and_stored_but_invalid_input_is_rejected()
    {
        var ok = await Http.PostAsJsonAsync("/api/enquiries", new { kind = "property", propertyId = "1P10948", firstName = "Pat", lastName = "Buyer", email = "pat@example.com", message = "Is it still available?" });
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        using (var scope = fx.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Enquiries.AnyAsync(e => e.Email == "pat@example.com" && e.PropertyExternalId == "1P10948"));

        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostAsJsonAsync("/api/enquiries", new { firstName = "Pat", email = "not-an-email", message = "hi" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostAsJsonAsync("/api/enquiries", new { firstName = "Pat", email = "pat@example.com", message = "" })).StatusCode);
    }
}
