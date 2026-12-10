using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>Encrypts secrets kept in the database with the Data Protection key ring (persisted on the data volume).</summary>
public class SettingSecrets(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("PropertySite.Settings.v1");

    public string Protect(string plain) => protector.Protect(plain);

    /// <summary>Null when the value cannot be decrypted (for example the key ring was lost); callers then treat the secret as unset.</summary>
    public string? TryUnprotect(string? cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return null;
        try { return protector.Unprotect(cipher); }
        catch (Exception) { return null; }
    }
}

/// <summary>The email settings an administrator saved. The password is only ever stored encrypted.</summary>
public record StoredMailSettings(
    string Mode, string Host, int Port, string Security, string Username,
    string FromAddress, string FromName, string DefaultTo, string? Cc, string? RedirectAllTo,
    bool SendApplicantConfirmation, string? PasswordProtected, bool SendEnquirerConfirmation = false);

/// <summary>
/// Settings saved in the database override configuration/environment values and apply to the next email without a restart:
/// they are layered over <see cref="MailOptions"/> as a post-configuration step and the options cache is cleared on every change.
/// </summary>
public class MailSettingsStore(IServiceScopeFactory scopes, SettingSecrets secrets, IOptionsMonitorCache<MailOptions> cache, ILogger<MailSettingsStore> log)
{
    public const string Key = "mail";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record State(StoredMailSettings? Stored, string? Password, bool PasswordLost, DateTime? UpdatedUtc, string? UpdatedBy);

    private volatile State current = new(null, null, false, null, null);
    public State Current => current;

    /// <summary>Reads the saved settings (call after the schema upgrade, and again whenever they may have changed).</summary>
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
            log.LogError(ex, "Could not read the saved email settings; configuration values are used.");
        }
    }

    private void Apply(AppSetting? row)
    {
        State next = new(null, null, false, null, null);
        if (row != null)
        {
            try
            {
                var stored = JsonSerializer.Deserialize<StoredMailSettings>(row.Value, Json);
                if (stored != null)
                {
                    var password = secrets.TryUnprotect(stored.PasswordProtected);
                    var lost = !string.IsNullOrEmpty(stored.PasswordProtected) && password == null;
                    if (lost) log.LogWarning("The saved SMTP password cannot be decrypted (the Data Protection key ring changed). It is treated as unset: an administrator must enter it again under Settings > Email.");
                    next = new State(stored, password, lost, row.UpdatedUtc, row.UpdatedBy);
                }
            }
            catch (Exception ex) { log.LogError(ex, "The saved email settings are unreadable and are ignored."); }
        }
        current = next;
        cache.Clear();
    }

    /// <summary>Layers the saved values over the configuration values.</summary>
    public void Overlay(MailOptions o)
    {
        var s = current;
        if (s.Stored is not { } m) return;
        o.Mode = m.Mode;
        o.FromAddress = m.FromAddress;
        o.FromName = m.FromName;
        o.DefaultTo = m.DefaultTo;
        o.Cc = m.Cc;
        o.RedirectAllTo = m.RedirectAllTo;
        o.SendApplicantConfirmation = m.SendApplicantConfirmation;
        o.SendEnquirerConfirmation = m.SendEnquirerConfirmation;
        o.Smtp.Host = m.Host;
        o.Smtp.Port = m.Port;
        o.Smtp.Security = m.Security;
        o.Smtp.Username = m.Username;
        // A saved password wins; with none saved the configured (environment) password stays; a lost one is treated as unset.
        if (s.PasswordLost) o.Smtp.Password = "";
        else if (!string.IsNullOrEmpty(s.Password)) o.Smtp.Password = s.Password;
    }

    /// <summary>Saves the settings. <paramref name="newPassword"/> null keeps the current secret; <paramref name="clearPassword"/> removes it.</summary>
    public async Task SaveAsync(AppDbContext db, StoredMailSettings values, string? newPassword, bool clearPassword, string actor, CancellationToken ct)
    {
        var previous = current;
        string? protectedPassword;
        if (clearPassword) protectedPassword = null;
        else if (!string.IsNullOrEmpty(newPassword)) protectedPassword = secrets.Protect(newPassword);
        else protectedPassword = previous.PasswordLost ? null : previous.Stored?.PasswordProtected;

        var toStore = values with { PasswordProtected = protectedPassword };
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row == null) db.AppSettings.Add(row = new AppSetting { Key = Key });
        row.Value = JsonSerializer.Serialize(toStore, Json);
        row.UpdatedUtc = DateTime.UtcNow;
        row.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
        Apply(row);
    }
}
