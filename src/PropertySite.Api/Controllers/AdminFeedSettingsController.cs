using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;

namespace PropertySite.Api.Controllers;

public class FeedSettingsRequest
{
    public string? Source { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? Username { get; set; }
    public string? RemotePath { get; set; }
    public int? IntervalMinutes { get; set; }
    /// <summary>Write-only. Null or absent keeps the saved password.</summary>
    public string? Password { get; set; }
    public bool ClearPassword { get; set; }
}

/// <summary>Property feed settings. Administrators signed in as a person only (the machine X-Admin-Key is not accepted).</summary>
[ApiController]
[Authorize(Policy = AuthRoles.HumanAdmin)]
[CsrfProtect]
[Route("api/admin/settings/feed")]
public class AdminFeedSettingsController(AppDbContext db, FeedSettingsStore store, IOptionsMonitor<FeedOptions> feed, IOptionsMonitor<SyncOptions> sync,
    Func<Renci.SshNet.ConnectionInfo, Renci.SshNet.ISftpClient> sftpFactory, IHostEnvironment env, ILoggerFactory loggers) : ControllerBase
{
    private static readonly string[] Sources = ["Sftp", "Local"];

    [HttpGet]
    public async Task<object> Get(CancellationToken ct) => await ViewAsync(ct);

    private async Task<object> ViewAsync(CancellationToken ct)
    {
        var o = feed.CurrentValue;
        var s = store.Current;
        var folder = FeedWarnings.LocalFolder(o, env.ContentRootPath);
        var folderExists = Directory.Exists(folder);
        var recent = await db.AuditEntries.AsNoTracking().Where(a => a.Action.StartsWith("feed.")).OrderByDescending(a => a.Id).Take(10)
            .Select(a => new { a.AtUtc, a.Actor, a.Action, a.Detail }).ToListAsync(ct);
        var last = await db.SyncRuns.AsNoTracking().OrderByDescending(r => r.Id).Select(r => new
        {
            r.StartedUtc, r.FinishedUtc, r.Success, r.Trigger, r.Source, r.FilesFound, r.FilesProcessed, r.FilesFailed, r.ListingsUpserted, r.Message
        }).FirstOrDefaultAsync(ct);
        return new
        {
            source = o.Source.Equals("Sftp", StringComparison.OrdinalIgnoreCase) ? "Sftp" : "Local",
            host = o.Sftp.Host,
            port = o.Sftp.Port,
            username = o.Sftp.Username,
            remotePath = o.Sftp.RemotePath,
            intervalMinutes = sync.CurrentValue.IntervalMinutes,
            passwordSet = !string.IsNullOrEmpty(o.Sftp.Password) || !string.IsNullOrEmpty(o.Sftp.PrivateKeyPath),
            passwordNeedsReentry = s.PasswordLost,
            deleteRemoteAfterProcessing = o.Sftp.DeleteRemoteAfterProcessing,
            localFolder = new { path = folder, exists = folderExists, files = folderExists ? Directory.EnumerateFiles(folder).Count() : 0 },
            origin = s.Stored == null ? "configuration" : "settings",
            updatedUtc = s.UpdatedUtc,
            updatedBy = s.UpdatedBy,
            running = FeedSyncService.IsRunning,
            listings = await db.Properties.CountAsync(ct),
            lastRun = last,
            warnings = FeedWarnings.Evaluate(env.IsDevelopment(), o, env.ContentRootPath, s.PasswordLost),
            recentChanges = recent
        };
    }

    private sealed record Checked(string Source, string Host, int Port, string Username, string RemotePath, int Interval);

    private Checked? Validate(FeedSettingsRequest body, Dictionary<string, string> errors)
    {
        var source = Sources.FirstOrDefault(m => m.Equals(body.Source?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (source == null) errors["source"] = "Choose Sftp or Local.";
        var host = (body.Host ?? "").Trim();
        if (host.Length > 253 || host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '/' || c == '\\' || c == '@')) errors["host"] = "Enter a host name such as ftp.example.com.";
        else if (source == "Sftp" && host.Length == 0) errors["host"] = "The server is required for SFTP.";
        var port = body.Port ?? 22;
        if (port is < 1 or > 65535) errors["port"] = "Port must be between 1 and 65535.";
        var username = (body.Username ?? "").Trim();
        if (username.Length > 254 || username.Any(char.IsControl)) errors["username"] = "That username is not valid.";
        else if (source == "Sftp" && username.Length == 0) errors["username"] = "The username is required for SFTP.";
        var path = (body.RemotePath ?? "").Trim();
        if (path.Length > 260 || path.Any(char.IsControl) || path.Split('/', '\\').Contains("..")) errors["remotePath"] = "Enter the folder on the server, for example /www/in.";
        else if (source == "Sftp" && path.Length == 0) errors["remotePath"] = "The folder is required for SFTP.";
        var interval = body.IntervalMinutes ?? 5;
        if (interval is < 1 or > 1440) errors["intervalMinutes"] = "Choose between 1 and 1440 minutes.";
        if (body.Password != null && (body.Password.Length > 512 || body.Password.Any(char.IsControl))) errors["password"] = "That password is not valid.";
        return errors.Count > 0 ? null : new Checked(source!, host, port, username, path, interval);
    }

    [HttpPut]
    public async Task<ActionResult> Put([FromBody] FeedSettingsRequest body, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var v = Validate(body, errors);
        if (v == null) return BadRequest(new { error = "Please fix the highlighted fields.", errors });

        var before = feed.CurrentValue;
        var changed = new List<string>();
        void Diff(string name, string? a, string? b) { if (!string.Equals(a ?? "", b ?? "", StringComparison.Ordinal)) changed.Add(name); }
        Diff("source", before.Source, v.Source); Diff("host", before.Sftp.Host, v.Host); Diff("port", before.Sftp.Port.ToString(), v.Port.ToString());
        Diff("username", before.Sftp.Username, v.Username); Diff("remotePath", before.Sftp.RemotePath, v.RemotePath);
        Diff("intervalMinutes", sync.CurrentValue.IntervalMinutes.ToString(), v.Interval.ToString());
        if (body.ClearPassword) changed.Add("password cleared");
        else if (!string.IsNullOrEmpty(body.Password)) changed.Add("password changed");

        var actor = AuthRoles.Actor(User);
        await store.SaveAsync(db, new StoredFeedSettings(v.Source, v.Host, v.Port, v.Username, v.RemotePath, v.Interval, null),
            body.ClearPassword ? null : body.Password, body.ClearPassword, actor, ct);
        db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "feed.settings", Target = "feed", Detail = changed.Count == 0 ? "saved without changes" : "changed: " + string.Join(", ", changed) });
        await db.SaveChangesAsync(ct);
        return Ok(await ViewAsync(ct));
    }

    /// <summary>
    /// Connects and lists the feed folder without changing anything on the server. The form values (not yet saved) are used when sent;
    /// an empty password means "use the saved one".
    /// </summary>
    [HttpPost("test")]
    public async Task<ActionResult> Test([FromBody] FeedSettingsRequest? body, CancellationToken ct)
    {
        var current = feed.CurrentValue;
        var o = new FeedOptions
        {
            Source = current.Source,
            FeedExtensions = current.FeedExtensions,
            Local = current.Local,
            Sftp = new SftpOptions
            {
                Host = current.Sftp.Host, Port = current.Sftp.Port, Username = current.Sftp.Username, Password = current.Sftp.Password,
                PrivateKeyPath = current.Sftp.PrivateKeyPath, RemotePath = current.Sftp.RemotePath, Recursive = current.Sftp.Recursive,
                TimeoutSeconds = 15, DeleteRemoteAfterProcessing = false
            }
        };
        if (body != null)
        {
            var errors = new Dictionary<string, string>();
            var v = Validate(body, errors);
            if (v == null) return BadRequest(new { error = "Please fix the highlighted fields.", errors });
            o.Source = v.Source; o.Sftp.Host = v.Host; o.Sftp.Port = v.Port; o.Sftp.Username = v.Username; o.Sftp.RemotePath = v.RemotePath;
            if (!string.IsNullOrEmpty(body.Password)) o.Sftp.Password = body.Password;
        }

        var actor = AuthRoles.Actor(User);
        string? error = null;
        int files = 0, feedFiles = 0;
        string[] sample = [];
        var isSftp = o.Source.Equals("Sftp", StringComparison.OrdinalIgnoreCase);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            IFeedSource source = isSftp
                ? new SftpFeedSource(new FixedOptionsMonitor<FeedOptions>(o), loggers.CreateLogger<SftpFeedSource>(), sftpFactory)
                : new LocalFolderFeedSource(new FixedOptionsMonitor<FeedOptions>(o), env);
            await using var session = await source.OpenAsync(timeout.Token);
            var list = await session.ListAsync(timeout.Token);
            files = list.Count;
            feedFiles = list.Count(f => o.FeedExtensions.Any(e => f.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
            sample = list.OrderByDescending(f => f.ModifiedUtc).Take(5).Select(f => f.Name).ToArray();
        }
        catch (Exception ex)
        {
            error = FeedErrors.Describe(ex, o.Sftp.Host, o.Sftp.Port, o.Sftp.Password);
            loggers.CreateLogger<AdminFeedSettingsController>().LogWarning("Feed connection test ({Source}) failed: {Error}", o.Source, error);
        }

        db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "feed.test", Target = isSftp ? o.Sftp.Host : "local folder", Detail = error == null ? $"ok, {files} file(s)" : "failed: " + error });
        await db.SaveChangesAsync(CancellationToken.None);
        return Ok(new { ok = error == null, source = isSftp ? "Sftp" : "Local", files, feedFiles, sample, error });
    }
}
