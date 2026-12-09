using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Tests;

public class ProductionDefaultsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-prod-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    public void Dispose()
    {
        foreach (var f in _factories) f.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static List<string> Check(bool dev = false, FeedOptions? feed = null, MailOptions? mail = null, bool admin = true, string? hosts = "example.com.au", NearbyOptions? nearby = null) =>
        ProductionChecks.Evaluate(dev, feed ?? SafeFeed(), mail ?? SafeMail(), admin, hosts, nearby ?? new NearbyOptions { TileUrl = "https://tiles.example.com/{z}/{x}/{y}.png" });

    private static FeedOptions SafeFeed() => new() { Source = "Sftp", Sftp = new SftpOptions { Password = "x" } };
    private static MailOptions SafeMail() => new() { Mode = "Smtp", PublicSiteUrl = "https://example.com.au", Smtp = new SmtpOptions { Username = "u", Password = "p" } };

    [Fact]
    public void A_fully_configured_production_setup_raises_nothing() => Assert.Empty(Check());

    [Fact]
    public void Development_is_never_nagged() => Assert.Empty(ProductionChecks.Evaluate(true, new FeedOptions(), new MailOptions(), false, "*", new NearbyOptions()));

    [Fact]
    public void Out_of_the_box_defaults_trip_every_check()
    {
        var all = ProductionChecks.Evaluate(false, new FeedOptions(), new MailOptions(), false, "*", new NearbyOptions());
        Assert.Contains(all, p => p.Contains("Feed:Source"));
        Assert.Contains(all, p => p.Contains("Mail:Mode"));
        Assert.Contains(all, p => p.Contains("Admin login"));
        Assert.Contains(all, p => p.Contains("AllowedHosts"));
        Assert.Contains(all, p => p.Contains("OpenStreetMap"));
        Assert.Contains(all, p => p.Contains("PublicSiteUrl"));
    }

    [Fact]
    public void Individual_mistakes_are_reported_on_their_own()
    {
        Assert.Single(Check(feed: new FeedOptions { Source = "Local" }), p => p.Contains("Feed:Source"));
        Assert.Single(Check(feed: new FeedOptions { Source = "Sftp" }), p => p.Contains("Sftp"));
        Assert.Single(Check(mail: new MailOptions { Mode = "Smtp", PublicSiteUrl = "https://example.com.au" }), p => p.Contains("Smtp"));
        Assert.Single(Check(mail: new MailOptions { Mode = "Smtp", PublicSiteUrl = "https://example.com.au", RedirectAllTo = "me@example.com", Smtp = SafeMail().Smtp }), p => p.Contains("RedirectAllTo"));
        Assert.Single(Check(hosts: null), p => p.Contains("AllowedHosts"));
        Assert.Single(Check(hosts: "a.com;*"), p => p.Contains("AllowedHosts"));
        Assert.Single(Check(admin: false), p => p.Contains("Admin login"));
    }

    private WebApplicationFactory<Program> Production(Dictionary<string, string?>? extra = null)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, "data"));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            foreach (var (k, v) in extra ?? []) b.UseSetting(k, v);
        });
        _factories.Add(f);
        return f;
    }

    [Fact]
    public void Fail_fast_opt_in_refuses_to_start_with_unsafe_defaults()
    {
        var f = Production(new() { [ProductionChecks.FailOnUnsafeKey] = "true" });
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("unsafe production setting", ex.ToString());
    }

    [Fact]
    public async Task By_default_unsafe_production_settings_only_warn_and_the_site_still_starts()
    {
        var res = await Production().CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Health_is_unauthenticated_carries_no_data_and_is_outside_the_rate_limiter()
    {
        var c = Production(new() { ["Applications:PerIpPerHour"] = "1" }).CreateClient();
        string? body = null;
        for (var i = 0; i < 25; i++)
        {
            var res = await c.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            body = await res.Content.ReadAsStringAsync();
        }
        Assert.Equal("{\"status\":\"ok\"}", body);
    }

    [Fact]
    public async Task A_fresh_database_has_no_demo_suburb_profile_and_the_old_placeholder_row_is_removed_on_startup()
    {
        var f = Production();
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Empty(db.SuburbProfiles); // nothing seeded any more
            db.SuburbProfiles.AddRange(
                new SuburbProfile { Slug = "strathfield-nsw-2135", Suburb = "Strathfield", State = "NSW", Postcode = "2135", Summary = "Intro. " + SamplePlaceholderCleanup.Marker + " - replace it via PUT." },
                new SuburbProfile { Slug = "burwood-nsw-2134", Suburb = "Burwood", State = "NSW", Postcode = "2134", Summary = "Written by the agency." });
            await db.SaveChangesAsync();
            Assert.Equal(1, SamplePlaceholderCleanup.RemoveSeededSuburbPlaceholders(db));
            Assert.Equal(0, SamplePlaceholderCleanup.RemoveSeededSuburbPlaceholders(db)); // idempotent
            Assert.Equal(["burwood-nsw-2134"], db.SuburbProfiles.Select(p => p.Slug).ToList());
        }
    }
}
