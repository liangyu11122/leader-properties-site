using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;
using Renci.SshNet;

namespace PropertySite.Tests;

/// <summary>Settings > Property feed: authorization, secrecy, immediate effect, the read-only connection test and the startup warnings.</summary>
public class FeedSettingsTests : IDisposable
{
    private const string LegacyPassword = "correct horse battery";
    private const string AdminPassword = "Tr0ub4dor&three-ish";
    private const string SftpPassword = "sftp-s3cret-pass-QWERTY";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-feed-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];
    private readonly List<string> _logLines = [];
    private readonly FakeSftpServer _server = new();

    public FeedSettingsTests()
    {
        _server.AddFile("/www/in/listing-1.xml", "<propertyList/>");
        _server.AddFile("/www/in/listing-2.xml", "<propertyList/>");
        _server.AddFile("/www/in/readme.txt", "hello");
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private WebApplicationFactory<Program> NewFactory(string? dataPath = null)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Storage:DataPath", dataPath ?? Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Source", "Local");
            b.UseSetting("Feed:Sftp:Password", "");
            b.UseSetting("Feed:Sftp:PrivateKeyPath", "");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", LegacyPassword);
            b.UseSetting("Admin:ApiKey", "scheduler-key");
            b.UseSetting("Mail:Mode", "Pickup");
            b.UseSetting("Mail:OutboxPath", Path.Combine(_dir, "outbox"));
            b.ConfigureLogging(l => l.AddProvider(new Lines(_logLines)));
            b.ConfigureServices(s => s.AddSingleton<Func<ConnectionInfo, ISftpClient>>(_ => _ => _server.CreateClient()));
        });
        _disposables.Add(f);
        return f;
    }

    private record Me(bool IsAuthenticated, string Role, string? Email, string CsrfToken);
    private record Created(JsonElement User, string TemporaryPassword);

    private static HttpRequestMessage Req(HttpMethod m, string url, string csrf, object? body = null)
    {
        var req = new HttpRequestMessage(m, url);
        if (csrf != "") req.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<Me> LoginAsync(HttpClient c, string user, string password)
    {
        var guest = (await c.GetFromJsonAsync<Me>("/api/auth/me", Json))!;
        var res = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/login", guest.CsrfToken, new { username = user, password }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<Me>(Json))!;
    }

    private static async Task<(HttpClient client, Me me)> StaffAsync(WebApplicationFactory<Program> f, string role, string email)
    {
        var legacy = f.CreateClient();
        var lme = await LoginAsync(legacy, "admin", LegacyPassword);
        var res = await legacy.SendAsync(Req(HttpMethod.Post, "/api/admin/users", lme.CsrfToken, new { displayName = role + " Person", email, role }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<Created>(Json))!;
        var c = f.CreateClient();
        var me = await LoginAsync(c, email, created.TemporaryPassword);
        var change = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = created.TemporaryPassword, newPassword = AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        return (c, (await change.Content.ReadFromJsonAsync<Me>(Json))!);
    }

    private static object Sftp(string? password = SftpPassword, string source = "Sftp", string host = "sftp.example.test", string path = "/www/in", int interval = 15) => new
    {
        source, host, port = 22, username = "feeduser", remotePath = path, intervalMinutes = interval, password
    };

    [Fact]
    public async Task Only_signed_in_administrators_can_use_the_feed_settings()
    {
        var f = NewFactory();
        var (admin, adminMe) = await StaffAsync(f, "Admin", "admin@example.test");
        var (agent, agentMe) = await StaffAsync(f, "Agent", "agent@example.test");
        var guest = f.CreateClient();
        var guestMe = (await guest.GetFromJsonAsync<Me>("/api/auth/me", Json))!;
        var machine = f.CreateClient();
        machine.DefaultRequestHeaders.Add("X-Admin-Key", "scheduler-key");

        async Task<HttpStatusCode> Call(HttpClient c, string csrf, HttpMethod m, string url, object? body = null) => (await c.SendAsync(Req(m, url, csrf, body))).StatusCode;
        var cases = new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, "/api/admin/settings/feed", null),
            (HttpMethod.Put, "/api/admin/settings/feed", Sftp()),
            (HttpMethod.Post, "/api/admin/settings/feed/test", new { }),
        };
        foreach (var (m, url, body) in cases)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Call(guest, guestMe.CsrfToken, m, url, body));
            Assert.Equal(HttpStatusCode.Forbidden, await Call(agent, agentMe.CsrfToken, m, url, body));
            Assert.True(await Call(machine, "", m, url, body) is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"X-Admin-Key must not open {url}");
        }
        Assert.Equal(HttpStatusCode.OK, await Call(admin, adminMe.CsrfToken, HttpMethod.Get, "/api/admin/settings/feed"));
        Assert.NotEqual(HttpStatusCode.OK, await Call(admin, "", HttpMethod.Put, "/api/admin/settings/feed", Sftp()));
        Assert.Empty(_server.Mutations);
    }

    [Fact]
    public async Task Saved_settings_switch_the_source_at_once_and_secrets_never_leak()
    {
        var f = NewFactory();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");

        var before = await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/feed");
        Assert.Equal("Local", before.GetProperty("source").GetString());
        Assert.Equal("configuration", before.GetProperty("origin").GetString());
        Assert.False(before.GetProperty("passwordSet").GetBoolean());
        var source = f.Services.GetRequiredService<IFeedSource>();
        Assert.Equal("Local folder", source.Name);

        var woken = f.Services.GetRequiredService<FeedSettingsStore>().ChangeToken;
        var save = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, Sftp()));
        var saved = await save.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Contains("\"passwordSet\":true", saved);
        Assert.Contains("\"origin\":\"settings\"", saved);

        // Consumers see it without a restart, the same IFeedSource instance now reads from SFTP and the sync is woken.
        var feed = f.Services.GetRequiredService<IOptionsMonitor<FeedOptions>>().CurrentValue;
        Assert.Equal("Sftp", feed.Source);
        Assert.Equal("sftp.example.test", feed.Sftp.Host);
        Assert.Equal(SftpPassword, feed.Sftp.Password);
        Assert.Equal(15, f.Services.GetRequiredService<IOptionsMonitor<SyncOptions>>().CurrentValue.IntervalMinutes);
        Assert.Equal("SFTP", source.Name);
        Assert.True(woken.IsCancellationRequested);
        // The remote delete switch is configuration-only and stays off.
        Assert.False(feed.Sftp.DeleteRemoteAfterProcessing);

        var again = await admin.GetStringAsync("/api/admin/settings/feed");
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = (await db.AppSettings.AsNoTracking().SingleAsync(s => s.Key == "feed")).Value;
        Assert.DoesNotContain(SftpPassword, row);
        var cipher = JsonDocument.Parse(row).RootElement.GetProperty("passwordProtected").GetString()!;
        var audit = string.Join('\n', (await db.AuditEntries.AsNoTracking().Where(a => a.Action.StartsWith("feed.")).ToListAsync()).Select(a => a.Action + " " + a.Detail));
        var everything = string.Join('\n', saved, again, audit, string.Join('\n', _logLines));
        Assert.DoesNotContain(SftpPassword, everything);
        Assert.DoesNotContain(cipher, everything);
        Assert.Contains("feed.settings", audit);
        Assert.Contains("password changed", audit);

        // A blank password keeps the saved one; clearing removes it.
        var keep = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, Sftp(password: null, interval: 30)));
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        Assert.Equal(SftpPassword, f.Services.GetRequiredService<IOptionsMonitor<FeedOptions>>().CurrentValue.Sftp.Password);
        var clear = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, new
        {
            source = "Sftp", host = "sftp.example.test", port = 22, username = "feeduser", remotePath = "/www/in", intervalMinutes = 30, clearPassword = true
        }));
        Assert.False((await clear.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("passwordSet").GetBoolean());
    }

    [Fact]
    public async Task Test_connection_lists_the_folder_read_only_and_reports_failures_without_the_password()
    {
        var f = NewFactory();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");

        var ok = await (await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/feed/test", me.CsrfToken, Sftp()))).Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(ok).RootElement;
        Assert.True(json.GetProperty("ok").GetBoolean(), ok);
        Assert.Equal(3, json.GetProperty("files").GetInt32());
        Assert.Equal(2, json.GetProperty("feedFiles").GetInt32());
        Assert.Empty(_server.Mutations);

        _server.ConnectFails = true;
        var failed = await (await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/feed/test", me.CsrfToken, Sftp()))).Content.ReadAsStringAsync();
        var fj = JsonDocument.Parse(failed).RootElement;
        Assert.False(fj.GetProperty("ok").GetBoolean());
        Assert.Contains("sftp.example.test", fj.GetProperty("error").GetString());
        Assert.DoesNotContain(SftpPassword, failed);
        _server.ConnectFails = false;

        var missing = await (await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/feed/test", me.CsrfToken, Sftp(path: "/www/nope")))).Content.ReadAsStringAsync();
        Assert.False(JsonDocument.Parse(missing).RootElement.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain(SftpPassword, string.Join('\n', missing, string.Join('\n', _logLines)));
        Assert.Empty(_server.Mutations);

        // Testing never saves anything.
        var view = await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/feed");
        Assert.Equal("configuration", view.GetProperty("origin").GetString());
    }

    [Fact]
    public async Task Bad_values_are_rejected_field_by_field_and_nothing_is_saved()
    {
        var f = NewFactory();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        var bad = new { source = "Carrier pigeon", host = "bad host/x", port = 70000, username = "", remotePath = "../etc", intervalMinutes = 0, password = (string?)null };

        var res = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, bad));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var field in new[] { "source", "host", "port", "remotePath", "intervalMinutes" })
            Assert.True(errors.TryGetProperty(field, out _), field);

        var sftpNoHost = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, Sftp(host: "")));
        Assert.Equal(HttpStatusCode.BadRequest, sftpNoHost.StatusCode);
        Assert.Equal("configuration", (await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/feed")).GetProperty("origin").GetString());
    }

    [Fact]
    public async Task Settings_survive_a_restart_and_a_lost_key_ring_asks_for_re_entry()
    {
        var data = Path.Combine(_dir, "data");
        var first = NewFactory(data);
        var (admin, me) = await StaffAsync(first, "Admin", "admin@example.test");
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, Sftp()));
        first.Dispose();

        var second = NewFactory(data);
        var o = second.Services.GetRequiredService<IOptionsMonitor<FeedOptions>>().CurrentValue;
        Assert.Equal("Sftp", o.Source);
        Assert.Equal(SftpPassword, o.Sftp.Password);
        second.Dispose();

        Directory.Delete(Path.Combine(data, "keys"), true);
        var third = NewFactory(data);
        Assert.Equal("", third.Services.GetRequiredService<IOptionsMonitor<FeedOptions>>().CurrentValue.Sftp.Password);
        var (admin3, me3) = await StaffAsync(third, "Admin", "second-admin@example.test");
        var view = await admin3.GetFromJsonAsync<JsonElement>("/api/admin/settings/feed");
        Assert.True(view.GetProperty("passwordNeedsReentry").GetBoolean());
        Assert.False(view.GetProperty("passwordSet").GetBoolean());
        Assert.Contains(view.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("could not be decrypted"));

        var fix = await admin3.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me3.CsrfToken, Sftp()));
        Assert.Equal(HttpStatusCode.OK, fix.StatusCode);
        Assert.False((await admin3.GetFromJsonAsync<JsonElement>("/api/admin/settings/feed")).GetProperty("passwordNeedsReentry").GetBoolean());
    }

    [Fact]
    public async Task Saving_wakes_the_background_sync_so_the_new_source_is_used_straight_away()
    {
        var f = NewFactory();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        var store = f.Services.GetRequiredService<FeedSettingsStore>();
        var token = store.ChangeToken;
        Assert.False(token.IsCancellationRequested);
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/feed", me.CsrfToken, Sftp()));
        Assert.True(token.IsCancellationRequested);
        Assert.False(store.ChangeToken.IsCancellationRequested);
    }

    [Fact]
    public void A_production_site_reading_a_missing_or_empty_local_folder_is_flagged_loudly()
    {
        var feed = new FeedOptions { Source = "Local", Local = { Path = Path.Combine(_dir, "nothing-here") } };
        Assert.Contains(FeedWarnings.Evaluate(false, feed, _dir), w => w.Contains("NO LISTINGS WILL APPEAR"));
        Directory.CreateDirectory(feed.Local.Path);
        Assert.Contains(FeedWarnings.Evaluate(false, feed, _dir), w => w.Contains("NO LISTINGS WILL APPEAR"));
        File.WriteAllText(Path.Combine(feed.Local.Path, "a.xml"), "<x/>");
        var sample = FeedWarnings.Evaluate(false, feed, _dir);
        Assert.DoesNotContain(sample, w => w.Contains("NO LISTINGS"));
        Assert.Single(sample);
        Assert.Empty(FeedWarnings.Evaluate(true, feed, _dir));

        var sftp = new FeedOptions { Source = "Sftp", Sftp = { Host = "h", Username = "u", Password = "" } };
        Assert.Contains(FeedWarnings.Evaluate(false, sftp, _dir), w => w.Contains("password is not set"));
        sftp.Sftp.Password = "x";
        Assert.Empty(FeedWarnings.Evaluate(false, sftp, _dir));
    }

    private sealed class Lines(List<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(sink);
        public void Dispose() { }

        private sealed class Capture(List<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (sink) sink.Add(formatter(state, exception) + exception);
            }
        }
    }
}
