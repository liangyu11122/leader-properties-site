using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>The feed settings an administrator saved. The SFTP password is only ever stored encrypted.</summary>
public record StoredFeedSettings(string Source, string Host, int Port, string Username, string RemotePath, int IntervalMinutes, string? PasswordProtected);

/// <summary>
/// Feed settings saved in the database override configuration/environment values and apply without a restart: they are layered over
/// <see cref="FeedOptions"/> and <see cref="SyncOptions"/> as a post-configuration step, the options caches are cleared on every change and
/// the background sync is woken so the new source is used straight away.
/// </summary>
public class FeedSettingsStore(IServiceScopeFactory scopes, SettingSecrets secrets, IOptionsMonitorCache<FeedOptions> feedCache,
    IOptionsMonitorCache<SyncOptions> syncCache, ILogger<FeedSettingsStore> log)
{
    public const string Key = "feed";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record State(StoredFeedSettings? Stored, string? Password, bool PasswordLost, DateTime? UpdatedUtc, string? UpdatedBy);

    private volatile State current = new(null, null, false, null, null);
    private CancellationTokenSource changed = new();

    public State Current => current;

    /// <summary>Cancelled the next time settings are saved. Capture it before starting work, then wait on it to be woken by a change.</summary>
    public CancellationToken ChangeToken => changed.Token;

    public void Load()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var row = scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.AsNoTracking().FirstOrDefault(s => s.Key == Key);
            Apply(row);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Could not read the saved feed settings; configuration values are used.");
        }
    }

    private void Apply(AppSetting? row)
    {
        State next = new(null, null, false, null, null);
        if (row != null)
        {
            try
            {
                var stored = JsonSerializer.Deserialize<StoredFeedSettings>(row.Value, Json);
                if (stored != null)
                {
                    var password = secrets.TryUnprotect(stored.PasswordProtected);
                    var lost = !string.IsNullOrEmpty(stored.PasswordProtected) && password == null;
                    if (lost) log.LogWarning("The saved SFTP password cannot be decrypted (the Data Protection key ring changed). It is treated as unset: an administrator must enter it again under Settings > Property feed.");
                    next = new State(stored, password, lost, row.UpdatedUtc, row.UpdatedBy);
                }
            }
            catch (Exception ex) { log.LogError(ex, "The saved feed settings are unreadable and are ignored."); }
        }
        current = next;
        feedCache.Clear();
        syncCache.Clear();
    }

    public void Overlay(FeedOptions o)
    {
        var s = current;
        if (s.Stored is not { } f) return;
        o.Source = f.Source;
        o.Sftp.Host = f.Host;
        o.Sftp.Port = f.Port;
        o.Sftp.Username = f.Username;
        o.Sftp.RemotePath = f.RemotePath;
        // A saved password wins; with none saved the configured (environment) password stays; a lost one is treated as unset.
        if (s.PasswordLost) o.Sftp.Password = "";
        else if (!string.IsNullOrEmpty(s.Password)) o.Sftp.Password = s.Password;
    }

    public void Overlay(SyncOptions o)
    {
        if (current.Stored is { } f) o.IntervalMinutes = f.IntervalMinutes;
    }

    /// <summary><paramref name="newPassword"/> null keeps the current secret; <paramref name="clearPassword"/> removes it.</summary>
    public async Task SaveAsync(AppDbContext db, StoredFeedSettings values, string? newPassword, bool clearPassword, string actor, CancellationToken ct)
    {
        var previous = current;
        string? protectedPassword;
        if (clearPassword) protectedPassword = null;
        else if (!string.IsNullOrEmpty(newPassword)) protectedPassword = secrets.Protect(newPassword);
        else protectedPassword = previous.PasswordLost ? null : previous.Stored?.PasswordProtected;

        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row == null) db.AppSettings.Add(row = new AppSetting { Key = Key });
        row.Value = JsonSerializer.Serialize(values with { PasswordProtected = protectedPassword }, Json);
        row.UpdatedUtc = DateTime.UtcNow;
        row.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
        Apply(row);
        Interlocked.Exchange(ref changed, new CancellationTokenSource()).Cancel();
    }
}

/// <summary>Problems with the feed configuration that would leave the site without listings. Shown in Settings and logged at startup.</summary>
public static class FeedWarnings
{
    public static List<string> Evaluate(bool isDevelopment, FeedOptions feed, string contentRoot, bool passwordLost = false)
    {
        var w = new List<string>();
        if (feed.Source.Equals("Sftp", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(feed.Sftp.Host) || string.IsNullOrWhiteSpace(feed.Sftp.Username))
                w.Add("The SFTP server or username is missing, so no listings can be synced.");
            else if (string.IsNullOrEmpty(feed.Sftp.Password) && string.IsNullOrEmpty(feed.Sftp.PrivateKeyPath))
                w.Add("The SFTP password is not set, so no listings can be synced.");
            if (passwordLost) w.Add("The saved SFTP password could not be decrypted (the server's key ring changed). Enter it again and save.");
        }
        else if (!isDevelopment)
        {
            var folder = LocalFolder(feed, contentRoot);
            if (!Directory.Exists(folder))
                w.Add($"The feed source is Local and its folder does not exist ({folder}): NO LISTINGS WILL APPEAR. Choose SFTP and enter the agency's server details.");
            else if (!Directory.EnumerateFileSystemEntries(folder).Any())
                w.Add($"The feed source is Local and its folder is empty ({folder}): NO LISTINGS WILL APPEAR. Choose SFTP and enter the agency's server details.");
            else
                w.Add("The feed source is Local: the site shows sample files from a folder, not the agency's real listings. Choose SFTP for the live feed.");
        }
        return w;
    }

    public static string LocalFolder(FeedOptions feed, string contentRoot) =>
        Path.GetFullPath(Path.IsPathRooted(feed.Local.Path) ? feed.Local.Path : Path.Combine(contentRoot, feed.Local.Path));
}
