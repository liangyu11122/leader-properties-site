using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>Production settings that are legal but almost certainly wrong on a public server.</summary>
public static class ProductionChecks
{
    public const string FailOnUnsafeKey = "Production:FailOnUnsafeDefaults";

    /// <summary>Returns one human readable problem per unsafe setting. Empty in Development.</summary>
    public static List<string> Evaluate(bool isDevelopment, FeedOptions feed, MailOptions mail, bool adminLoginEnabled, string? allowedHosts, NearbyOptions nearby)
    {
        var problems = new List<string>();
        if (isDevelopment) return problems;

        if (string.Equals(feed.Source, "Local", StringComparison.OrdinalIgnoreCase))
            problems.Add("Feed:Source is 'Local': the site reads demo/sample files from a folder, not the agency's SFTP feed. Set Feed__Source=Sftp and Feed__Sftp__Password.");
        else if (string.Equals(feed.Source, "Sftp", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(feed.Sftp.Password) && string.IsNullOrEmpty(feed.Sftp.PrivateKeyPath))
            problems.Add("Feed:Source is 'Sftp' but neither Feed:Sftp:Password nor Feed:Sftp:PrivateKeyPath is set, so no listings will be synced.");

        if (string.Equals(mail.Mode, "Pickup", StringComparison.OrdinalIgnoreCase))
            problems.Add("Mail:Mode is 'Pickup': enquiry and rental-application emails are only written to disk and never sent. Set Mail__Mode=Smtp and the Mail__Smtp__* settings.");
        else if (string.Equals(mail.Mode, "Off", StringComparison.OrdinalIgnoreCase))
            problems.Add("Mail:Mode is 'Off': enquiry and rental-application emails are queued but never delivered.");
        else if (string.Equals(mail.Mode, "Smtp", StringComparison.OrdinalIgnoreCase) && !mail.Smtp.IsConfigured)
            problems.Add("Mail:Mode is 'Smtp' but Mail:Smtp Host/Username/Password are incomplete, so emails will fail.");
        if (!string.IsNullOrWhiteSpace(mail.RedirectAllTo))
            problems.Add("Mail:RedirectAllTo is set: EVERY email is diverted to that test address instead of the agents. Clear it for go-live.");
        if (Uri.TryCreate(mail.PublicSiteUrl, UriKind.Absolute, out var site) && site.IsLoopback)
            problems.Add($"Mail:PublicSiteUrl is '{mail.PublicSiteUrl}': links in emails would point at localhost. Set it to the public https URL.");

        if (!adminLoginEnabled)
            problems.Add("Admin login is unavailable: nobody can sign in to the staff pages because there is no administrator account and neither Setup:Token (first-admin page) nor Admin:PasswordHash is set.");

        if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Split(';', StringSplitOptions.TrimEntries).Contains("*"))
            problems.Add("AllowedHosts is '*': the site answers for any Host header. Set AllowedHosts to your domain(s), e.g. 'www.example.com.au;example.com.au'.");

        if (nearby.TileUrl.Contains("tile.openstreetmap.org", StringComparison.OrdinalIgnoreCase))
            problems.Add("Nearby:TileUrl is the public OpenStreetMap tile server, which is for light use only. Configure a production tile provider (Nearby__TileUrl / Nearby__TileAttribution).");

        return problems;
    }

    /// <summary>Logs every problem as a warning; throws when Production:FailOnUnsafeDefaults is true.</summary>
    public static void Report(IReadOnlyList<string> problems, bool failFast, ILogger log)
    {
        if (problems.Count == 0) return;
        log.LogWarning("=== {Count} UNSAFE PRODUCTION SETTING(S) - fix before going live ===", problems.Count);
        foreach (var p in problems) log.LogWarning("UNSAFE CONFIG: {Problem}", p);
        if (failFast) throw new InvalidOperationException($"Refusing to start: {problems.Count} unsafe production setting(s) and {FailOnUnsafeKey}=true. {string.Join(" | ", problems)}");
    }
}

/// <summary>Older databases were seeded with a Strathfield profile whose summary said it was sample text. It must never reach the public.</summary>
public static class SamplePlaceholderCleanup
{
    public const string Marker = "This profile is sample text";

    public static int RemoveSeededSuburbPlaceholders(AppDbContext db)
    {
        var stale = db.SuburbProfiles.Where(p => p.Summary != null && p.Summary.Contains(Marker)).ToList();
        if (stale.Count == 0) return 0;
        db.SuburbProfiles.RemoveRange(stale);
        return db.SaveChanges();
    }
}
