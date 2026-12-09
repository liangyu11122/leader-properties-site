using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PropertySite.Api.Data;

namespace PropertySite.Tests;

/// <summary>Per-person staff accounts: roles, first-admin setup, session invalidation and the authorization matrix.</summary>
public class StaffAuthTests : IDisposable
{
    private const string LegacyPassword = "correct horse battery";
    private const string SetupToken = "setup-token-for-tests-0123456789";
    private const string AdminPassword = "Tr0ub4dor&three-ish";
    private const string ApiKey = "scheduler-key";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-staff-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private readonly CapturingLoggerProvider _logs = new();

    public void Dispose()
    {
        foreach (var f in _factories) f.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private WebApplicationFactory<Program> NewFactory(string env = "Development", bool legacy = true, bool setupToken = false)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(env);
            b.UseSetting("Storage:DataPath", Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", legacy ? LegacyPassword : "");
            b.UseSetting("Admin:ApiKey", ApiKey);
            b.UseSetting("Setup:Token", setupToken ? SetupToken : "");
            b.ConfigureLogging(l => l.AddProvider(_logs));
        });
        _factories.Add(f);
        return f;
    }

    private record Me(bool IsAuthenticated, string Role, string? Username, string? DisplayName, string? Email, bool MustChangePassword, string CsrfToken);
    private record UserView(int Id, string Email, string DisplayName, string Role, bool IsActive, bool MustChangePassword);
    private record Created(UserView User, string TemporaryPassword);

    private static async Task<Me> ReadMe(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<Me>(Json))!;

    private static HttpRequestMessage Req(HttpMethod m, string url, string csrf, object? body = null)
    {
        var req = new HttpRequestMessage(m, url);
        if (csrf != "") req.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<(HttpResponseMessage res, Me? me)> LoginAsync(HttpClient c, string user, string password)
    {
        var guest = await ReadMe(await c.GetAsync("/api/auth/me"));
        var res = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/login", guest.CsrfToken, new { username = user, password }));
        return (res, res.IsSuccessStatusCode ? await ReadMe(res) : null);
    }

    /// <summary>A Development site with the legacy admin signed in, from which accounts can be created.</summary>
    private async Task<(WebApplicationFactory<Program> f, HttpClient legacy, Me legacyMe)> LegacySiteAsync()
    {
        var f = NewFactory();
        var c = f.CreateClient();
        var (res, me) = await LoginAsync(c, "admin", LegacyPassword);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (f, c, me!);
    }

    private static async Task<Created> CreateUserAsync(HttpClient admin, string csrf, string name, string email, string role)
    {
        var res = await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/users", csrf, new { displayName = name, email, role }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<Created>(Json))!;
    }

    /// <summary>Creates a user and completes the forced password change, leaving the client signed in with a real password.</summary>
    private static async Task<(HttpClient client, Me me, UserView user)> SignedInAsync(
        WebApplicationFactory<Program> f, HttpClient admin, string csrf, string name, string email, string role, string password = AdminPassword)
    {
        var created = await CreateUserAsync(admin, csrf, name, email, role);
        var c = f.CreateClient();
        var (res, me) = await LoginAsync(c, email, created.TemporaryPassword);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(me!.MustChangePassword);
        var change = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = created.TemporaryPassword, newPassword = password }));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        var after = await ReadMe(change);
        Assert.False(after.MustChangePassword);
        return (c, after, created.User);
    }

    [Fact]
    public async Task Setup_is_unavailable_without_a_configured_token()
    {
        var c = NewFactory("Production", legacy: false, setupToken: false).CreateClient();
        var status = await c.GetFromJsonAsync<JsonElement>("/api/setup/status");
        Assert.False(status.GetProperty("available").GetBoolean());
        var me = await ReadMe(await c.GetAsync("/api/auth/me"));
        var res = await c.SendAsync(Req(HttpMethod.Post, "/api/setup", me.CsrfToken,
            new { token = SetupToken, displayName = "Owner", email = "owner@example.test", password = AdminPassword }));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Setup_link_creates_the_first_admin_once_then_is_gone_for_good()
    {
        var f = NewFactory("Production", legacy: false, setupToken: true);
        var c = f.CreateClient();
        Assert.True((await c.GetFromJsonAsync<JsonElement>("/api/setup/status")).GetProperty("available").GetBoolean());
        var guest = await ReadMe(await c.GetAsync("/api/auth/me"));

        var wrong = await c.SendAsync(Req(HttpMethod.Post, "/api/setup", guest.CsrfToken,
            new { token = "not-the-token-not-the-token-xx", displayName = "Owner", email = "owner@example.test", password = AdminPassword }));
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        var weak = await c.SendAsync(Req(HttpMethod.Post, "/api/setup", guest.CsrfToken,
            new { token = SetupToken, displayName = "Owner", email = "owner@example.test", password = "short" }));
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await c.SendAsync(Req(HttpMethod.Post, "/api/setup", guest.CsrfToken,
            new { token = SetupToken, displayName = "Owner Person", email = "Owner@Example.test", password = AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var me = await ReadMe(ok);
        Assert.Equal("admin", me.Role);
        Assert.Equal("Owner Person", me.DisplayName);
        Assert.Equal("owner@example.test", me.Email);

        // Disabled from now on: status says so, and even the correct token is refused.
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/setup/status")).GetProperty("available").GetBoolean());
        var again = await f.CreateClient().SendAsync(Req(HttpMethod.Post, "/api/setup", me.CsrfToken,
            new { token = SetupToken, displayName = "Intruder", email = "intruder@example.test", password = AdminPassword }));
        Assert.True(again.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, again.StatusCode.ToString());

        using var scope = f.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().StaffUsers.CountAsync());
    }

    [Fact]
    public async Task Legacy_shared_admin_stops_working_in_Production_once_a_database_admin_exists()
    {
        var f = NewFactory("Production", legacy: true, setupToken: true);
        var c = f.CreateClient();
        var (legacyRes, _) = await LoginAsync(c, "admin", LegacyPassword);
        Assert.Equal(HttpStatusCode.OK, legacyRes.StatusCode);

        var owner = f.CreateClient();
        var guest = await ReadMe(await owner.GetAsync("/api/auth/me"));
        var setup = await owner.SendAsync(Req(HttpMethod.Post, "/api/setup", guest.CsrfToken,
            new { token = SetupToken, displayName = "Owner", email = "owner@example.test", password = AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        // The already signed-in shared session is rejected on its next request ...
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/sync/status")).StatusCode);
        // ... and the shared password no longer signs anyone in.
        var (again, _) = await LoginAsync(f.CreateClient(), "admin", LegacyPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }

    [Fact]
    public async Task Created_user_gets_a_temporary_password_that_only_allows_changing_it()
    {
        var (f, admin, adminMe) = await LegacySiteAsync();
        var created = await CreateUserAsync(admin, adminMe.CsrfToken, "Jess Agent", "Jess@Example.test", "Agent");
        Assert.Equal("jess@example.test", created.User.Email);
        Assert.Equal("agent", created.User.Role.ToLowerInvariant());
        Assert.True(created.User.MustChangePassword);
        Assert.True(created.TemporaryPassword.Length >= 12);

        var c = f.CreateClient();
        var (_, me) = await LoginAsync(c, "jess@example.test", created.TemporaryPassword);
        Assert.Equal("agent", me!.Role);
        Assert.True(me.MustChangePassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/admin/sync/status")).StatusCode);

        var bad = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = "wrong wrong wrong", newPassword = AdminPassword }));
        Assert.True(bad.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, bad.StatusCode.ToString());
        var weak = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = created.TemporaryPassword, newPassword = "password1234" }));
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = created.TemporaryPassword, newPassword = AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/admin/sync/status")).StatusCode);

        // The temporary password is dead; the chosen one works.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(f.CreateClient(), "jess@example.test", created.TemporaryPassword)).res.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(f.CreateClient(), "jess@example.test", AdminPassword)).res.StatusCode);
    }

    [Fact]
    public async Task Authorization_matrix_for_guest_agent_and_admin()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        var (agent, agentMe, _) = await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Agent One", "agent1@example.test", "Agent");
        var (admin, adminMe, _) = await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Admin Two", "admin2@example.test", "Admin");
        var guest = f.CreateClient();
        var guestMe = await ReadMe(await guest.GetAsync("/api/auth/me"));

        (string Method, string Url, object? Body, HttpStatusCode Guest, HttpStatusCode Agent, HttpStatusCode Admin)[] matrix =
        [
            ("GET", "/api/admin/sync/status", null, HttpStatusCode.Unauthorized, HttpStatusCode.OK, HttpStatusCode.OK),
            ("POST", "/api/admin/sync?force=true", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("PUT", "/api/admin/suburbs/test/profile", new { suburb = "T", state = "NSW", postcode = "2000" }, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NoContent),
            ("GET", "/api/admin/mail", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("POST", "/api/admin/mail/retry-failed", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("GET", "/api/admin/schools/status", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("GET", "/api/admin/nearby/status", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("GET", "/api/admin/users", null, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
            ("POST", "/api/admin/users", new { displayName = "X", email = "x@example.test", role = "Agent" }, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.OK),
        ];

        foreach (var (method, url, body, g, a, ad) in matrix)
        {
            var m = new HttpMethod(method);
            var rg = await guest.SendAsync(Req(m, url, guestMe.CsrfToken, body));
            var ra = await agent.SendAsync(Req(m, url, agentMe.CsrfToken, body));
            var rd = await admin.SendAsync(Req(m, url, adminMe.CsrfToken, body));
            Assert.True(g == rg.StatusCode, $"guest {method} {url}: {rg.StatusCode}");
            Assert.True(a == ra.StatusCode, $"agent {method} {url}: {ra.StatusCode}");
            Assert.True(ad == rd.StatusCode, $"admin {method} {url}: {rd.StatusCode}");
        }

        // Everyone signed in can run a normal sync; guests cannot.
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.SendAsync(Req(HttpMethod.Post, "/api/admin/sync", guestMe.CsrfToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.SendAsync(Req(HttpMethod.Post, "/api/admin/sync", agentMe.CsrfToken))).StatusCode);

        // The machine key keeps working for sync and the admin tools, but never for people management.
        foreach (var (url, expected) in new[] { ("/api/admin/sync/status", HttpStatusCode.OK), ("/api/admin/mail", HttpStatusCode.OK), ("/api/admin/users", HttpStatusCode.Unauthorized) })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Admin-Key", ApiKey);
            Assert.True(expected == (await guest.SendAsync(req)).StatusCode, "api key " + url);
        }
        var keyedPost = new HttpRequestMessage(HttpMethod.Post, "/api/admin/users") { Content = JsonContent.Create(new { displayName = "K", email = "k@example.test", role = "Admin" }) };
        keyedPost.Headers.Add("X-Admin-Key", ApiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.SendAsync(keyedPost)).StatusCode);
    }

    [Fact]
    public async Task Changing_role_or_disabling_takes_effect_on_the_very_next_request()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        var (agent, _, agentUser) = await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Agent One", "agent1@example.test", "Agent");
        var (admin, adminMe, _) = await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Admin Two", "admin2@example.test", "Admin");
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/admin/sync/status")).StatusCode);

        // Disable the agent: their existing cookie stops working immediately.
        var off = await admin.SendAsync(Req(HttpMethod.Put, $"/api/admin/users/{agentUser.Id}", adminMe.CsrfToken, new { isActive = false }));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/admin/sync/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(f.CreateClient(), "agent1@example.test", AdminPassword)).res.StatusCode);

        // Re-enable and promote: a fresh login is an admin.
        await admin.SendAsync(Req(HttpMethod.Put, $"/api/admin/users/{agentUser.Id}", adminMe.CsrfToken, new { isActive = true, role = "Admin" }));
        var again = f.CreateClient();
        var (_, me) = await LoginAsync(again, "agent1@example.test", AdminPassword);
        Assert.Equal("admin", me!.Role);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/admin/users")).StatusCode);

        // Reset password: the old one stops working at once and the new temporary one forces a change.
        var reset = await admin.SendAsync(Req(HttpMethod.Post, $"/api/admin/users/{agentUser.Id}/reset-password", adminMe.CsrfToken));
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var temp = (await reset.Content.ReadFromJsonAsync<Created>(Json))!.TemporaryPassword;
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.GetAsync("/api/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(f.CreateClient(), "agent1@example.test", AdminPassword)).res.StatusCode);
        Assert.True((await LoginAsync(f.CreateClient(), "agent1@example.test", temp)).me!.MustChangePassword);
    }

    [Fact]
    public async Task The_last_active_admin_cannot_be_demoted_or_disabled()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        var (admin, adminMe, me) = await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Only Admin", "only@example.test", "Admin");

        var demote = await admin.SendAsync(Req(HttpMethod.Put, $"/api/admin/users/{me.Id}", adminMe.CsrfToken, new { role = "Agent" }));
        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        var disable = await admin.SendAsync(Req(HttpMethod.Put, $"/api/admin/users/{me.Id}", adminMe.CsrfToken, new { isActive = false }));
        Assert.Equal(HttpStatusCode.Conflict, disable.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/users")).StatusCode);

        // With a second admin the first can be demoted.
        await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Second Admin", "second@example.test", "Admin");
        var ok = await admin.SendAsync(Req(HttpMethod.Put, $"/api/admin/users/{me.Id}", adminMe.CsrfToken, new { role = "Agent" }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Duplicate_emails_and_bad_input_are_rejected()
    {
        var (_, legacy, legacyMe) = await LegacySiteAsync();
        await CreateUserAsync(legacy, legacyMe.CsrfToken, "One", "dup@example.test", "Agent");
        foreach (var body in new object[]
        {
            new { displayName = "Two", email = "DUP@example.test", role = "Agent" },
            new { displayName = "", email = "x@example.test", role = "Agent" },
            new { displayName = "Bad", email = "not-an-email", role = "Agent" },
            new { displayName = "Bad", email = "y@example.test", role = "Superuser" },
        })
        {
            var res = await legacy.SendAsync(Req(HttpMethod.Post, "/api/admin/users", legacyMe.CsrfToken, body));
            Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, res.StatusCode.ToString());
        }
    }

    [Fact]
    public async Task Failed_logins_are_throttled_per_account_and_never_reveal_which_part_was_wrong()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Agent One", "agent1@example.test", "Agent");

        var c = f.CreateClient();
        var known = await LoginAsync(c, "agent1@example.test", "wrong wrong wrong");
        var unknown = await LoginAsync(c, "nobody@example.test", "wrong wrong wrong");
        Assert.Equal(await known.res.Content.ReadAsStringAsync(), await unknown.res.Content.ReadAsStringAsync());

        for (var i = 0; i < 6; i++) await LoginAsync(c, "agent1@example.test", "wrong wrong wrong");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(c, "agent1@example.test", AdminPassword)).res.StatusCode);
    }

    [Fact]
    public async Task Responses_and_logs_never_contain_hashes_stamps_or_passwords()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        var created = await CreateUserAsync(legacy, legacyMe.CsrfToken, "Agent One", "agent1@example.test", "Agent");
        var list = await legacy.GetStringAsync("/api/admin/users");
        var me = await legacy.GetStringAsync("/api/auth/me");
        foreach (var body in new[] { list, me })
        {
            Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("securityStamp", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PBKDF2", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(created.TemporaryPassword, body);
        }

        await SignedInAsync(f, legacy, legacyMe.CsrfToken, "Agent Two", "agent2@example.test", "Agent", AdminPassword);
        await LoginAsync(f.CreateClient(), "agent2@example.test", "wrong wrong wrong");
        var logs = string.Join('\n', _logs.Messages);
        foreach (var secret in new[] { created.TemporaryPassword, AdminPassword, LegacyPassword, SetupToken, ApiKey })
            Assert.DoesNotContain(secret, logs);
    }

    [Fact]
    public async Task Audit_log_records_who_did_what_without_values()
    {
        var (f, legacy, legacyMe) = await LegacySiteAsync();
        var created = await CreateUserAsync(legacy, legacyMe.CsrfToken, "Agent One", "agent1@example.test", "Agent");
        await legacy.SendAsync(Req(HttpMethod.Post, $"/api/admin/users/{created.User.Id}/reset-password", legacyMe.CsrfToken));

        using var scope = f.Services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries.AsNoTracking().ToListAsync();
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.DoesNotContain(created.TemporaryPassword, e.Detail ?? ""));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages { get { lock (_messages) return [.. _messages]; } }
        public ILogger CreateLogger(string categoryName) => new Capture(this);
        public void Dispose() { }

        private sealed class Capture(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._messages) owner._messages.Add(formatter(state, exception) + exception);
            }
        }
    }
}
