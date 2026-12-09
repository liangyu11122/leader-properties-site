using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PropertySite.Tests;

public class DataProtectionKeyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-dpkeys-" + Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private WebApplicationFactory<Program> Host() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Development");
        b.UseSetting("Storage:DataPath", Path.Combine(_dir, "data"));
        b.UseSetting("Sync:Enabled", "false");
        b.UseSetting("Geocoding:Enabled", "false");
        b.UseSetting("Nearby:Enabled", "false");
        b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
        b.UseSetting("Admin:Password", "correct horse battery");
    });

    private static IEnumerable<string> Cookies(HttpResponseMessage r) =>
        (r.Headers.TryGetValues("Set-Cookie", out var v) ? v : []).Select(c => c.Split(';')[0]);

    [Fact]
    public async Task Admin_session_survives_a_restart_because_the_key_ring_lives_in_the_data_folder()
    {
        string adminCookie;
        using (var first = Host())
        {
            var c = first.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var guest = await c.GetAsync("/api/auth/me");
            var csrf = (await guest.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("csrfToken").GetString()!;
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { username = "admin", password = "correct horse battery" }) };
            req.Headers.Add("X-CSRF-TOKEN", csrf);
            req.Headers.Add("Cookie", string.Join("; ", Cookies(guest)));
            var login = await c.SendAsync(req);
            login.EnsureSuccessStatusCode();
            adminCookie = Cookies(login).Single(x => x.StartsWith("ps_admin="));
        }

        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_dir, "data", "keys"), "key-*.xml"));

        using var second = Host();
        var req2 = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        req2.Headers.Add("Cookie", adminCookie);
        var me = await (await second.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(req2)).Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(me.GetProperty("isAuthenticated").GetBoolean());
    }
}
