using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PropertySite.Tests;

/// <summary>Site:PreviewReadOnly: a public preview must answer every read normally and refuse every write before it reaches a controller.</summary>
public class PreviewReadOnlyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-preview-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    public void Dispose()
    {
        foreach (var f in _factories) f.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private HttpClient Client(bool preview)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", "preview test password");
            b.UseSetting("Site:PreviewReadOnly", preview ? "true" : "false");
        });
        _factories.Add(f);
        return f.CreateClient();
    }

    private static StringContent Json(string body = "{}") => new(body, Encoding.UTF8, "application/json");

    [Theory]
    [InlineData("POST", "/api/enquiries")]
    [InlineData("POST", "/api/properties/1/applications")]
    [InlineData("POST", "/api/auth/login")]
    [InlineData("POST", "/api/auth/logout")]
    [InlineData("POST", "/api/admin/sync")]
    [InlineData("PUT", "/api/admin/suburbs/strathfield/profile")]
    [InlineData("POST", "/api/admin/mail/test")]
    [InlineData("DELETE", "/api/anything")]
    [InlineData("PATCH", "/api/anything")]
    public async Task Writes_are_refused_with_a_clear_message(string method, string url)
    {
        var res = await Client(preview: true).SendAsync(new HttpRequestMessage(new HttpMethod(method), url) { Content = Json() });

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("read-only preview", body.GetProperty("error").GetString());
        Assert.True(body.GetProperty("previewReadOnly").GetBoolean());
    }

    [Fact]
    public async Task Reads_health_and_the_site_info_still_work()
    {
        var c = Client(preview: true);

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/properties")).StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await c.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/properties"))).StatusCode);
        var site = await (await c.GetAsync("/api/site")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(site.GetProperty("previewReadOnly").GetBoolean());
    }

    [Fact]
    public async Task Admin_reads_are_still_unauthenticated_in_preview()
    {
        var res = await Client(preview: true).GetAsync("/api/admin/sync/status");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Without_the_flag_writes_reach_the_controllers_as_before()
    {
        var c = Client(preview: false);

        var res = await c.PostAsync("/api/enquiries", Json());

        Assert.NotEqual(HttpStatusCode.Forbidden, res.StatusCode);
        var site = await (await c.GetAsync("/api/site")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(site.GetProperty("previewReadOnly").GetBoolean());
    }
}
