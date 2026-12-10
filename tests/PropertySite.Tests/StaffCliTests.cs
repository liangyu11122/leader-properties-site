using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PropertySite.Api.Data;
using PropertySite.Api.Services;

namespace PropertySite.Tests;

/// <summary>Operator commands `create-staff` and `reset-staff-password`.</summary>
public class StaffCliTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-cli-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];
    private readonly List<string> _logLines = [];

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
            b.UseSetting("Storage:DataPath", dataPath ?? Path.Combine(_dir, "data"));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Source", "Local");
            b.UseSetting("Feed:Sftp:Password", "");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Mail:Mode", "Pickup");
            b.UseSetting("Mail:OutboxPath", Path.Combine(_dir, "outbox"));
            b.ConfigureLogging(l => l.AddProvider(new Lines(_logLines)));
        });
        _disposables.Add(f);
        return f;
    }

    private static async Task<(int Code, string Out, string Err)> Run(WebApplicationFactory<Program> f, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await StaffCli.RunAsync(args, f.Services, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static string PasswordFrom(string output)
    {
        const string marker = "Temporary password (shown once): ";
        var line = output.Split('\n').Single(l => l.StartsWith(marker, StringComparison.Ordinal));
        return line[marker.Length..].Trim();
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient c, string email, string password)
    {
        var guest = await c.GetFromJsonAsync<JsonElement>("/api/auth/me", Json);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { username = email, password }) };
        req.Headers.Add("X-CSRF-TOKEN", guest.GetProperty("csrfToken").GetString());
        return (await c.SendAsync(req)).StatusCode;
    }

    [Fact]
    public async Task Create_makes_an_active_account_with_a_one_time_temporary_password_that_must_be_changed()
    {
        var f = NewFactory();
        var r = await Run(f, "create-staff", "agent@leader.test", "Demo Agent", "Agent");
        Assert.Equal(0, r.Code);
        var temp = PasswordFrom(r.Out);
        Assert.True(temp.Length >= 14);
        Assert.DoesNotContain(temp, r.Err);
        Assert.All(temp, ch => Assert.DoesNotContain(ch, "0O1lI"));

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = await db.StaffUsers.SingleAsync(x => x.Email == "agent@leader.test");
            Assert.True(u.IsActive);
            Assert.True(u.MustChangePassword);
            Assert.Equal("Agent", u.Role);
            Assert.Equal("Demo Agent", u.DisplayName);
            Assert.DoesNotContain(temp, u.PasswordHash);
        }

        Assert.Equal(HttpStatusCode.OK, await LoginAsync(f.CreateClient(), "agent@leader.test", temp));
    }

    [Fact]
    public async Task Errors_are_clear_and_exit_non_zero()
    {
        var f = NewFactory();
        Assert.Equal(0, (await Run(f, "create-staff", "boss@leader.test", "Boss", "Admin")).Code);

        var dup = await Run(f, "create-staff", "BOSS@leader.test", "Again", "Agent");
        Assert.Equal(1, dup.Code);
        Assert.Contains("already exists", dup.Err);
        Assert.DoesNotContain("Temporary password", dup.Out);

        var role = await Run(f, "create-staff", "x@leader.test", "X", "Owner");
        Assert.Equal(1, role.Code);
        Assert.Contains("Admin or Agent", role.Err);

        var mail = await Run(f, "create-staff", "not-an-email", "X", "Agent");
        Assert.Equal(1, mail.Code);
        Assert.Contains("valid email", mail.Err);

        var unknown = await Run(f, "reset-staff-password", "ghost@leader.test");
        Assert.Equal(1, unknown.Code);
        Assert.Contains("no account", unknown.Err);

        Assert.Equal(2, (await Run(f, "create-staff", "only@leader.test")).Code);
        Assert.Equal(2, (await Run(f, "reset-staff-password")).Code);
    }

    [Fact]
    public async Task Reset_sets_a_new_temporary_password_and_invalidates_the_old_one()
    {
        var f = NewFactory();
        var first = PasswordFrom((await Run(f, "create-staff", "agent@leader.test", "Demo Agent", "Agent")).Out);
        using (var scope = f.Services.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<StaffAccounts>();
            var u = (await accounts.FindByEmailAsync("agent@leader.test"))!;
            await accounts.ChangeOwnPasswordAsync(u, "Chosen-by-the-agent-77");
        }
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(f.CreateClient(), "agent@leader.test", "Chosen-by-the-agent-77"));

        var r = await Run(f, "reset-staff-password", "agent@leader.test");
        Assert.Equal(0, r.Code);
        var second = PasswordFrom(r.Out);
        Assert.NotEqual(first, second);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True((await db.StaffUsers.SingleAsync(x => x.Email == "agent@leader.test")).MustChangePassword);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(f.CreateClient(), "agent@leader.test", "Chosen-by-the-agent-77"));
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(f.CreateClient(), "agent@leader.test", second));
    }

    [Fact]
    public async Task The_audit_names_the_cli_and_no_password_reaches_the_audit_or_the_logs()
    {
        var f = NewFactory();
        var created = PasswordFrom((await Run(f, "create-staff", "agent@leader.test", "Demo Agent", "Agent")).Out);
        var reset = PasswordFrom((await Run(f, "reset-staff-password", "agent@leader.test")).Out);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = await db.AuditEntries.Where(a => a.Actor == "cli").ToListAsync();
        Assert.Contains(entries, a => a.Action == "user.create" && a.Target == "agent@leader.test");
        Assert.Contains(entries, a => a.Action == "user.reset-password" && a.Target == "agent@leader.test");
        var everything = string.Join("\n", await db.AuditEntries.Select(a => a.Actor + a.Action + a.Target + a.Detail).ToListAsync());
        string[] logs;
        lock (_logLines) logs = [.. _logLines];
        foreach (var secret in new[] { created, reset })
        {
            Assert.DoesNotContain(secret, everything);
            Assert.DoesNotContain(logs, l => l.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_real_command_works_in_a_separate_process_while_the_site_holds_the_database_open()
    {
        var data = Path.Combine(_dir, "shared-data");
        var f = NewFactory(data);
        using var site = f.CreateClient();
        // Touch the database through the running host so it is open (WAL) while the command runs.
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(0, (await Run(f, "create-staff", "first@leader.test", "First", "Admin")).Code);

        var dll = typeof(Program).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(dll)!, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "create-staff", "second@leader.test", "Second Agent", "Agent" }) psi.ArgumentList.Add(a);
        psi.Environment["Storage__DataPath"] = data;
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        psi.Environment["Feed__Source"] = "Local";
        psi.Environment["Feed__Local__Path"] = Path.Combine(_dir, "feed");
        psi.Environment["Mail__OutboxPath"] = Path.Combine(_dir, "outbox");
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(90_000), "the command did not finish");
        var output = await stdout;
        Assert.True(p.ExitCode == 0, $"exit {p.ExitCode}: {await stderr}\n{output}");
        var temp = PasswordFrom(output);

        Assert.Equal(HttpStatusCode.OK, await LoginAsync(site, "second@leader.test", temp));
        Assert.Equal(1, await CountAudit(f, "cli", "user.create", "second@leader.test"));
    }

    private static async Task<int> CountAudit(WebApplicationFactory<Program> f, string actor, string action, string target)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries.CountAsync(a => a.Actor == actor && a.Action == action && a.Target == target);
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
