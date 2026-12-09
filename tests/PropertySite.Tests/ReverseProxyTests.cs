using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Tests;

/// <summary>Sets the TCP peer address from a test header, since TestServer has none. Runs before the app's own pipeline, like a real socket would.</summary>
internal sealed class FakePeerStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Peer";
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((ctx, n) =>
        {
            if (ctx.Request.Headers.TryGetValue(Header, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
            return n();
        });
        next(app);
    };
}

public class ReverseProxyTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string TrustedProxy = "10.1.2.3";
    private const string Stranger = "203.0.113.9";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-proxy-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Dispose()
    {
        foreach (var f in _factories) f.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private WebApplicationFactory<Program> NewFactory(Dictionary<string, string?>? extra = null)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", Password);
            b.UseSetting("Admin:MaxFailedAttempts", "2");
            b.UseSetting("ForwardedHeaders:Trusted:0", "10.1.2.0/24");
            foreach (var (k, v) in extra ?? []) b.UseSetting(k, v);
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, FakePeerStartupFilter>());
        });
        _factories.Add(f);
        return f;
    }

    private HttpClient NewClient(Dictionary<string, string?>? extra = null) => NewFactory(extra).CreateClient();

    private static HttpRequestMessage Req(HttpMethod m, string url, string peer, string? xff = null, string? proto = null, object? body = null, string? csrf = null, string? clientIp = null)
    {
        var r = new HttpRequestMessage(m, url);
        r.Headers.Add(FakePeerStartupFilter.Header, peer);
        if (xff != null) r.Headers.Add("X-Forwarded-For", xff);
        if (clientIp != null) r.Headers.Add("Fly-Client-IP", clientIp);
        if (proto != null) r.Headers.Add("X-Forwarded-Proto", proto);
        if (csrf != null) r.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body != null) r.Content = JsonContent.Create(body);
        return r;
    }

    private static async Task<string> Csrf(HttpClient c, string peer)
    {
        var res = await c.SendAsync(Req(HttpMethod.Get, "/api/auth/me", peer));
        return (await res.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("csrfToken").GetString()!;
    }

    private static async Task<HttpStatusCode> BadLogin(HttpClient c, string csrf, string peer, string? xff, string user, string? clientIp = null) =>
        (await c.SendAsync(Req(HttpMethod.Post, "/api/auth/login", peer, xff, body: new { username = user, password = "wrong" }, csrf: csrf, clientIp: clientIp))).StatusCode;

    private static readonly Dictionary<string, string?> FlySettings = new()
    {
        ["ForwardedHeaders:ClientIpHeader"] = "Fly-Client-IP",
        ["ForwardedHeaders:Trusted:0"] = "172.16.0.0/12,fc00::/7",
    };

    [Theory]
    [InlineData("172.19.0.2")]
    [InlineData("fdaa:0:1234:a7b:1::2")]
    public async Task Fly_client_ip_header_is_used_from_the_private_network_and_the_forwarded_for_value_is_ignored(string flyPeer)
    {
        var c = NewClient(FlySettings);
        var csrf = await Csrf(c, "127.0.0.1");
        // Changing X-Forwarded-For per request must not dodge the lockout: only Fly-Client-IP counts.
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, flyPeer, "1.1.1.1", "f1", "198.51.100.7"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, flyPeer, "2.2.2.2", "f2", "198.51.100.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await BadLogin(c, csrf, flyPeer, "3.3.3.3", "f3", "198.51.100.7"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, flyPeer, "3.3.3.3", "f4", "198.51.100.8"));
    }

    [Fact]
    public async Task Fly_client_ip_header_from_a_public_peer_is_ignored()
    {
        var c = NewClient(FlySettings);
        var csrf = await Csrf(c, Stranger);
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, Stranger, null, "g1", "1.1.1.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, Stranger, null, "g2", "2.2.2.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await BadLogin(c, csrf, Stranger, null, "g3", "3.3.3.3"));
    }

    [Fact]
    public async Task Cookies_are_Secure_behind_the_Fly_proxy_that_sets_the_https_proto()
    {
        var f = NewFactory(FlySettings);
        var res = await f.CreateClient().SendAsync(Req(HttpMethod.Get, "/api/auth/me", "172.19.0.2", proto: "https", clientIp: "198.51.100.7"));
        Assert.Contains("secure", string.Join(";", res.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_lockout_keys_on_the_forwarded_client_ip_when_the_peer_is_a_trusted_proxy()
    {
        var c = NewClient();
        var csrf = await Csrf(c, "127.0.0.1");
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, TrustedProxy, "198.51.100.7", "u1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, TrustedProxy, "198.51.100.7", "u2"));
        // Same visitor, new username: locked by IP. A different visitor behind the same proxy is not.
        Assert.Equal(HttpStatusCode.TooManyRequests, await BadLogin(c, csrf, TrustedProxy, "198.51.100.7", "u3"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, TrustedProxy, "198.51.100.8", "u4"));
    }

    [Fact]
    public async Task Forwarded_for_from_an_untrusted_peer_is_ignored_so_the_lockout_cannot_be_dodged_by_spoofing()
    {
        var c = NewClient();
        var csrf = await Csrf(c, Stranger);
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, Stranger, "1.1.1.1", "s1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await BadLogin(c, csrf, Stranger, "2.2.2.2", "s2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await BadLogin(c, csrf, Stranger, "3.3.3.3", "s3"));
    }

    [Fact]
    public async Task Application_rate_limit_keys_on_the_forwarded_client_ip_and_ignores_spoofing_from_strangers()
    {
        var c = NewClient(new() { ["Applications:PerIpPerHour"] = "1" });
        async Task<HttpStatusCode> Apply(string peer, string xff)
        {
            var req = Req(HttpMethod.Post, "/api/properties/999999/applications", peer, xff);
            req.Content = new MultipartFormDataContent { { new StringContent("x"), "fullName" } };
            return (await c.SendAsync(req)).StatusCode;
        }

        Assert.NotEqual(HttpStatusCode.TooManyRequests, await Apply(TrustedProxy, "198.51.100.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Apply(TrustedProxy, "198.51.100.7"));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await Apply(TrustedProxy, "198.51.100.8"));

        Assert.NotEqual(HttpStatusCode.TooManyRequests, await Apply(Stranger, "5.5.5.5"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Apply(Stranger, "6.6.6.6"));
    }

    [Fact]
    public async Task Cookies_are_Secure_when_a_trusted_proxy_says_the_original_request_was_https_and_not_otherwise()
    {
        // A fresh client per request, because the antiforgery cookie is only issued when the client has none.
        var f = NewFactory();
        static string Csrf(HttpResponseMessage r) => string.Join(";", r.Headers.TryGetValues("Set-Cookie", out var v) ? v.Where(x => x.StartsWith("ps_csrf")) : []);

        var viaProxy = Csrf(await f.CreateClient().SendAsync(Req(HttpMethod.Get, "/api/auth/me", TrustedProxy, "198.51.100.7", "https")));
        Assert.Contains("secure", viaProxy, StringComparison.OrdinalIgnoreCase);

        var spoofed = Csrf(await f.CreateClient().SendAsync(Req(HttpMethod.Get, "/api/auth/me", Stranger, "198.51.100.7", "https")));
        Assert.StartsWith("ps_csrf", spoofed);
        Assert.DoesNotContain("secure", spoofed, StringComparison.OrdinalIgnoreCase);

        var plain = Csrf(await f.CreateClient().SendAsync(Req(HttpMethod.Get, "/api/auth/me", TrustedProxy, "198.51.100.7", "http")));
        Assert.StartsWith("ps_csrf", plain);
        Assert.DoesNotContain("secure", plain, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Forwarded_header_handling_can_be_switched_off()
    {
        var res = await NewFactory(new() { ["ForwardedHeaders:Enabled"] = "false" }).CreateClient().SendAsync(Req(HttpMethod.Get, "/api/auth/me", "127.0.0.1", "198.51.100.7", "https"));
        Assert.DoesNotContain("secure", string.Join(";", res.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("10.0.0.5, 172.28.0.0/16")]
    [InlineData("::1;192.168.1.1")]
    public void Trusted_entries_accept_addresses_networks_and_separators(string value)
    {
        var o = new ForwardedHeadersOptions();
        ForwardedHeadersSetup.Apply(o, new ForwardedHeadersSettings { Trusted = [value] });
        Assert.True(o.KnownProxies.Count > 1 || o.KnownIPNetworks.Count > 1);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("10.0.0.0/99")]
    [InlineData("not-an-ip")]
    public void Invalid_or_wildcard_trust_entries_fail_startup_instead_of_trusting_everyone(string value) =>
        Assert.Throws<InvalidOperationException>(() => ForwardedHeadersSetup.Apply(new ForwardedHeadersOptions(), new ForwardedHeadersSettings { Trusted = [value] }));
}
