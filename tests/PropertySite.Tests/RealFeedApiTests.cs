using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;

namespace PropertySite.Tests;

/// <summary>Site clock pinned to a Sydney wall-clock time, so "upcoming inspection" assertions do not depend on today's date.</summary>
public sealed class FixedSiteClock(IOptions<SiteOptions> options, DateTime local) : SiteClock(options)
{
    public override DateTime LocalNow => local;
}

/// <summary>The real app on a temp copy of ONLY the two sanitised real feed files (never the real server), clock pinned to 2026-12-09 11:00 Sydney.</summary>
public sealed class RealFeedApiFixture : IAsyncLifetime
{
    public static readonly DateTime Now = new(2026, 12, 9, 11, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-real-" + Guid.NewGuid().ToString("N"));
    private WebApplicationFactory<Program> _factory = null!;
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _factory.Services;
    public string DataDir => Path.Combine(_dir, "data");

    public async Task InitializeAsync()
    {
        var feed = Path.Combine(_dir, "feed");
        var web = Path.Combine(_dir, "wwwroot");
        Directory.CreateDirectory(feed); Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "index.html"), "<!doctype html><title>spa-shell</title>");
        foreach (var f in new[] { "reapit-2318-file1.xml", "reapit-2318-file2.xml" })
        {
            // the way Reapit really delivers: credentials in the root element (here: obviously fake ones)
            var text = File.ReadAllText(RealFeedParserTests.FeedPath(f)).Replace("username=\"\" password=\"\"", $"username=\"{Secrets.User}\" password=\"{Secrets.Pass}\"");
            File.WriteAllText(Path.Combine(feed, "LP-2318_" + f), text);
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseWebRoot(web);
            b.UseSetting("Storage:DataPath", DataDir);
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Sync:MinFileAgeSeconds", "0");
            b.UseSetting("Sync:DownloadRemoteImages", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Source", "Local");
            b.UseSetting("Feed:Local:Path", feed);
            b.UseSetting("Mail:Mode", "Pickup");
            b.UseSetting("Admin:Password", "");
            b.ConfigureTestServices(s => s.AddSingleton<SiteClock>(sp => new FixedSiteClock(sp.GetRequiredService<IOptions<SiteOptions>>(), Now)));
        });
        Client = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<FeedSyncService>().RunAsync("test", default);
        Assert.True(run.Success, run.Message);
        Assert.Equal(3, run.ListingsUpserted);
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }
}

public static class Secrets
{
    public const string User = "ZZUSER-7731";
    public const string Pass = "ZZPASS-9942";
}

public class RealFeedApiTests(RealFeedApiFixture fx) : IClassFixture<RealFeedApiFixture>
{
    private async Task<(string Body, JsonElement Json)> Get(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await fx.Client.GetAsync(url);
        Assert.Equal(expected, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        return (body, JsonDocument.Parse(body).RootElement.Clone());
    }

    private async Task<List<JsonElement>> Items(string query = "") =>
        (await Get("/api/properties?pageSize=60&" + query)).Json.GetProperty("items").EnumerateArray().ToList();

    private async Task<JsonElement> Detail(string externalId)
    {
        var id = (await Items()).Single(i => i.GetProperty("externalId").GetString() == externalId).GetProperty("id").GetInt32();
        return (await Get($"/api/properties/{id}")).Json;
    }

    [Fact]
    public async Task List_shows_exactly_the_three_real_listings_with_displayed_prices()
    {
        var items = await Items();
        Assert.Equal(["1P10948", "1P10966", "1P10983"], items.Select(i => i.GetProperty("externalId").GetString()!).Order());
        var byId = items.ToDictionary(i => i.GetProperty("externalId").GetString()!);
        Assert.Equal("$780 pw", byId["1P10983"].GetProperty("priceText").GetString());
        Assert.Equal("$600,000 - $650,000", byId["1P10948"].GetProperty("priceText").GetString());
        Assert.Equal("$950,000 - $980,000", byId["1P10966"].GetProperty("priceText").GetString());
        Assert.Equal("606A/1-17 Elsie Street, Burwood NSW 2134", byId["1P10966"].GetProperty("fullAddress").GetString());
        Assert.Equal("203/39 Cooper Street, Strathfield NSW 2135", byId["1P10948"].GetProperty("fullAddress").GetString());
        Assert.Equal("606a-1-17-elsie-street-burwood-nsw-2134", byId["1P10966"].GetProperty("slug").GetString());
    }

    [Fact]
    public async Task Burwood_detail_has_address_features_agents_images_and_a_sydney_time_inspection()
    {
        var d = await Detail("1P10966");
        Assert.Equal("606A/1-17 Elsie Street", d.GetProperty("streetAddress").GetString());
        Assert.Equal((2, 2, 1), (d.GetProperty("bedrooms").GetInt32(), d.GetProperty("bathrooms").GetInt32(), d.GetProperty("carSpaces").GetInt32()));
        var features = d.GetProperty("features").EnumerateArray().Select(f => f.GetString()!).ToList();
        Assert.Contains("Close to Schools", features);
        Assert.Contains("Security System", features);
        Assert.DoesNotContain(features, f => f.Contains(','));
        Assert.Equal(20, d.GetProperty("images").GetArrayLength());
        Assert.Equal(1, d.GetProperty("floorplans").GetArrayLength());
        Assert.Equal(["Michelle Cai", "Haixia Qiao"], d.GetProperty("agents").EnumerateArray().Select(a => a.GetProperty("name").GetString()!));
        Assert.Equal("0400 000 003", d.GetProperty("agents")[0].GetProperty("mobile").GetString());

        // at 11:00 on 9 Dec both Burwood inspections are still ahead; Sydney wall-clock times pass through unshifted
        var insp = d.GetProperty("inspections").EnumerateArray().ToList();
        Assert.Equal(2, insp.Count);
        Assert.Equal("2026-12-09T15:00:00", insp[0].GetProperty("start").GetString());
        Assert.Equal("2026-12-09T15:30:00", insp[0].GetProperty("end").GetString());
        Assert.Equal("2026-12-12T11:00:00", insp[1].GetProperty("start").GetString());
        Assert.False(d.TryGetProperty("password", out _));
    }

    [Fact]
    public async Task Austral_rental_hides_bond_and_keeps_its_availability_date()
    {
        var d = await Detail("1P10983");
        Assert.Equal("rent", d.GetProperty("listingType").GetString());
        Assert.Equal(JsonValueKind.Null, d.GetProperty("bond").ValueKind);
        Assert.Equal(780, d.GetProperty("price").GetDouble());
        Assert.StartsWith("2026-11-10", d.GetProperty("availableFrom").GetString());
        Assert.Equal(372, d.GetProperty("landAreaSqm").GetDouble());
    }

    [Fact]
    public async Task Search_finds_the_burwood_unit_by_street_unit_or_suburb()
    {
        foreach (var q in new[] { "Elsie", "606A", "1-17", "Burwood", "606A/1-17 Elsie" })
            Assert.Equal(["1P10966"], (await Items("q=" + Uri.EscapeDataString(q))).Select(i => i.GetProperty("externalId").GetString()!));
        Assert.Equal(["1P10948"], (await Items("q=Cooper")).Select(i => i.GetProperty("externalId").GetString()!));
    }

    [Fact]
    public async Task Price_filters_and_sort_follow_the_displayed_range()
    {
        string[] Ids(List<JsonElement> l) => l.Select(i => i.GetProperty("externalId").GetString()!).ToArray();
        // a range matches a filter when it overlaps it; sorting uses the lower bound
        Assert.Equal(["1P10948"], Ids(await Items("listingType=sale&minPrice=620000&maxPrice=700000")));          // overlaps 600-650k only
        Assert.Equal(["1P10966"], Ids(await Items("listingType=sale&minPrice=960000&maxPrice=1200000")));         // inside 950-980k
        Assert.Empty(await Items("listingType=sale&minPrice=900000&maxPrice=940000"));                           // the stale <price> 900000 must not match
        Assert.Equal(["1P10948", "1P10966"], Ids(await Items("listingType=sale&sort=priceAsc")));
        Assert.Equal(["1P10966", "1P10948"], Ids(await Items("listingType=sale&sort=priceDesc")));
        Assert.Equal(["1P10983"], Ids(await Items("listingType=rent&minPrice=770&maxPrice=790")));
        Assert.Empty(await Items("listingType=rent&minPrice=700&maxPrice=760"));                                 // <rent> says 750, priceView wins
    }

    [Fact]
    public async Task Agents_are_listed_once_each_with_all_their_listings()
    {
        var team = (await Get("/api/site")).Json.GetProperty("team").EnumerateArray().ToList();
        Assert.Equal(["Alan Lin", "Haixia Qiao", "John Zhou", "Michelle Cai"], team.Select(a => a.GetProperty("name").GetString()!).Order());
        var alan = team.Single(a => a.GetProperty("name").GetString() == "Alan Lin");
        Assert.Equal(["1P10948", "1P10983"], alan.GetProperty("listings").EnumerateArray().Select(l => l.GetProperty("fullAddress").GetString()!).Select(a => a.Contains("Cooper") ? "1P10948" : "1P10983").Order());
        var michelle = team.Single(a => a.GetProperty("name").GetString() == "Michelle Cai");
        Assert.Equal(2, michelle.GetProperty("listings").GetArrayLength());   // Strathfield (file 1) and Burwood (file 2): one person, two formats of one mobile
        Assert.Equal("0400 000 003", michelle.GetProperty("phone").GetString());
    }

    [Fact]
    public async Task Suburb_pages_work_without_profile_data()
    {
        foreach (var (slug, forSale, forRent) in new[] { ("burwood-nsw-2134", 1, 0), ("strathfield-nsw-2135", 1, 0), ("austral-nsw-2179", 0, 1) })
        {
            var s = (await Get("/api/suburbs/" + slug)).Json;
            Assert.Equal((forSale, forRent), (s.GetProperty("forSale").GetInt32(), s.GetProperty("forRent").GetInt32()));
            Assert.Equal(1, s.GetProperty("listings").GetArrayLength());
        }
    }

    [Fact]
    public async Task An_enquiry_to_a_feed_agent_is_addressed_to_that_agent()
    {
        var team = (await Get("/api/site")).Json.GetProperty("team").EnumerateArray().ToList();
        var haixia = team.Single(a => a.GetProperty("name").GetString() == "Haixia Qiao");
        var res = await fx.Client.PostAsJsonAsync("/api/enquiries", new
        {
            kind = "agent", agentId = haixia.GetProperty("id").GetString(), firstName = "Pat", lastName = "Buyer",
            email = "pat@example.com", message = "Hello Haixia"
        });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);

        var found = false;
        for (var i = 0; i < 50 && !found; i++)
        {
            found = Directory.Exists(fx.DataDir) && Directory.EnumerateFiles(fx.DataDir, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".db") && !f.EndsWith(".xml") && !f.EndsWith(".jpg"))
                .Any(f => { try { return File.ReadAllText(f).Contains("haixia.qiao@example.com"); } catch { return false; } });
            if (!found) await Task.Delay(100);
        }
        Assert.True(found, "no outbox message addressed to the agent was written");
    }

    [Fact]
    public async Task Feed_credentials_never_appear_in_public_or_admin_output_or_the_archive()
    {
        var everything = new List<string>();
        foreach (var url in new[] { "/api/properties?pageSize=60", "/api/site", "/api/suburbs", "/api/admin/sync/status" })
        {
            var res = await fx.Client.GetAsync(url);
            if (res.IsSuccessStatusCode) everything.Add(await res.Content.ReadAsStringAsync());
        }
        foreach (var item in await Items()) everything.Add((await Get($"/api/properties/{item.GetProperty("id").GetInt32()}")).Body);
        Assert.True(everything.Count >= 5);
        Assert.All(everything, t => { Assert.DoesNotContain(Secrets.User, t); Assert.DoesNotContain(Secrets.Pass, t); });

        var files = Directory.EnumerateFiles(fx.DataDir, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".jpg") && !f.EndsWith(".webp")).ToList();
        foreach (var f in files)
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            Assert.DoesNotContain(Secrets.User, text);
            Assert.DoesNotContain(Secrets.Pass, text);
        }
        Assert.NotEmpty(files);
    }
}
