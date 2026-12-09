using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

// FeedSyncService uses a process-wide gate, so sync-related tests must not run concurrently.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PropertySite.Tests;

public class AuthTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-auth-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    public void Dispose()
    {
        foreach (var f in _factories) f.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private HttpClient NewClient(string env = "Development", string? password = Password, string? apiKey = null)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(env);
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", password ?? "");
            b.UseSetting("Admin:ApiKey", apiKey ?? "");
        });
        _factories.Add(f);
        return f.CreateClient();
    }

    private record Me(bool IsAuthenticated, string Role, string? Username, string CsrfToken);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<Me> Read(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<Me>(Json))!;

    private static HttpRequestMessage Post(string url, string csrf, object? body = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    private async Task<(HttpClient client, Me me)> LoginAsync()
    {
        var c = NewClient();
        var guest = await Read(await c.GetAsync("/api/auth/me"));
        var res = await c.SendAsync(Post("/api/auth/login", guest.CsrfToken, new { username = "admin", password = Password }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (c, await Read(res));
    }

    [Fact]
    public async Task Guest_is_rejected_by_every_admin_endpoint()
    {
        var c = NewClient();
        var me = await Read(await c.GetAsync("/api/auth/me"));
        Assert.Equal("guest", me.Role);
        Assert.False(me.IsAuthenticated);

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/sync/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Post("/api/admin/sync", me.CsrfToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PutAsJsonAsync("/api/admin/suburbs/x/profile", new { })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_login_sync_and_logout()
    {
        var (c, admin) = await LoginAsync();
        Assert.Equal("admin", admin.Role);
        Assert.Equal("admin", (await Read(await c.GetAsync("/api/auth/me"))).Role);

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/admin/sync/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Post("/api/admin/sync", admin.CsrfToken))).StatusCode);

        var after = await Read(await c.SendAsync(Post("/api/auth/logout", admin.CsrfToken)));
        Assert.Equal("guest", after.Role);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/sync/status")).StatusCode);
    }

    [Fact]
    public async Task State_changing_calls_need_the_csrf_token()
    {
        var c = NewClient();
        var guest = await Read(await c.GetAsync("/api/auth/me"));
        var noToken = await c.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = Password });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var (c2, admin) = await LoginAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await c2.PostAsync("/api/admin/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c2.SendAsync(Post("/api/admin/sync", guest.CsrfToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c2.SendAsync(Post("/api/admin/sync", admin.CsrfToken))).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_then_locked_out()
    {
        var c = NewClient();
        var guest = await Read(await c.GetAsync("/api/auth/me"));
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Post("/api/auth/login", guest.CsrfToken, new { username = "admin", password = "nope" }))).StatusCode);

        // Even the right password is refused while locked out.
        var locked = await c.SendAsync(Post("/api/auth/login", guest.CsrfToken, new { username = "admin", password = Password }));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.NotNull(locked.Headers.RetryAfter);
    }

    [Fact]
    public async Task Api_key_works_for_machines_without_csrf_and_wrong_key_is_rejected()
    {
        var c = NewClient(apiKey: "scheduler-key");
        var ok = new HttpRequestMessage(HttpMethod.Post, "/api/admin/sync");
        ok.Headers.Add("X-Admin-Key", "scheduler-key");
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(ok)).StatusCode);

        var bad = new HttpRequestMessage(HttpMethod.Post, "/api/admin/sync");
        bad.Headers.Add("X-Admin-Key", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(bad)).StatusCode);

        var disabled = NewClient();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/admin/sync/status");
        req.Headers.Add("X-Admin-Key", "scheduler-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await disabled.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Login_is_disabled_outside_development_without_a_password()
    {
        var c = NewClient(env: "Production", password: null);
        var guest = await Read(await c.GetAsync("/api/auth/me"));
        var res = await c.SendAsync(Post("/api/auth/login", guest.CsrfToken, new { username = "admin", password = "anything" }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/sync/status")).StatusCode);
    }

    [Fact]
    public async Task Weak_password_is_refused_outside_development()
    {
        var weak = NewClient(env: "Production", password: "admin");
        var g = await Read(await weak.GetAsync("/api/auth/me"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await weak.SendAsync(Post("/api/auth/login", g.CsrfToken, new { username = "admin", password = "admin" }))).StatusCode);

        var strong = NewClient(env: "Production", password: Password);
        g = await Read(await strong.GetAsync("/api/auth/me"));
        Assert.Equal(HttpStatusCode.OK, (await strong.SendAsync(Post("/api/auth/login", g.CsrfToken, new { username = "admin", password = Password }))).StatusCode);
    }

    [Fact]
    public void Password_hash_round_trips_and_rejects_wrong_passwords()
    {
        var hash = PasswordHasher.Hash("s3cret");
        Assert.True(PasswordHasher.Verify("s3cret", hash));
        Assert.False(PasswordHasher.Verify("S3cret", hash));
        Assert.False(PasswordHasher.Verify("s3cret", "garbage"));
    }

    [Fact]
    public void Lockout_expires_after_the_configured_time()
    {
        var clock = new ManualClock();
        var throttle = new LoginThrottle(Microsoft.Extensions.Options.Options.Create(new AdminOptions { MaxFailedAttempts = 2, LockoutMinutes = 10 }), clock);
        throttle.Failure("k"); Assert.Null(throttle.RetryAfter("k"));
        throttle.Failure("k"); Assert.NotNull(throttle.RetryAfter("k"));
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(throttle.RetryAfter("k"));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
