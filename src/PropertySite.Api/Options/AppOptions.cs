namespace PropertySite.Api.Options;

public class FeedOptions
{
    public const string Section = "Feed";

    /// <summary>"Local" (folder, for demo/dev) or "Sftp" (the real agency feed).</summary>
    public string Source { get; set; } = "Local";
    public SftpOptions Sftp { get; set; } = new();
    public LocalFeedOptions Local { get; set; } = new();
    /// <summary>Files with these extensions are treated as feed files; everything else is only used as potential image files.</summary>
    public string[] FeedExtensions { get; set; } = [".xml", ".json", ".csv", ".zip"];
}

public class SftpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    /// <summary>Never commit this. Use user-secrets or the Feed__Sftp__Password environment variable.</summary>
    public string Password { get; set; } = "";
    public string? PrivateKeyPath { get; set; }
    /// <summary>Relative to the SFTP login directory, or absolute. Matched case-insensitively if needed.</summary>
    public string RemotePath { get; set; } = "www/In";
    public bool Recursive { get; set; }
    public int TimeoutSeconds { get; set; } = 30;
    /// <summary>DANGER: deletes remote feed files after successful processing. Off by default (read-only).</summary>
    public bool DeleteRemoteAfterProcessing { get; set; }
}

public class LocalFeedOptions
{
    /// <summary>Relative paths are resolved against the API content root.</summary>
    public string Path { get; set; } = "../../sample-feed";
    public bool Recursive { get; set; }
}

public class SyncOptions
{
    public const string Section = "Sync";
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 5;
    public int InitialDelaySeconds { get; set; } = 3;
    /// <summary>Keep a copy of every processed raw feed file under App_Data/archive.</summary>
    public bool ArchiveRawFiles { get; set; } = true;
    public bool DownloadRemoteImages { get; set; } = true;

    /// <summary>Feed and image files modified less than this many seconds ago are left for the next pass (they may still be uploading). 0 disables.</summary>
    public int MinFileAgeSeconds { get; set; } = 30;
    /// <summary>How many images of one listing are fetched/encoded at once.</summary>
    public int ImageParallelism { get; set; } = 6;
    /// <summary>Longest edge of the card/gallery-strip variant.</summary>
    public int ThumbPixels { get; set; } = 400;
    /// <summary>Longest edge of the full-size variant shown in the viewer. Originals are not kept.</summary>
    public int LargePixels { get; set; } = 1600;
    /// <summary>"jpg" or "webp".</summary>
    public string ImageFormat { get; set; } = "jpg";
    public int ImageQuality { get; set; } = 80;
    public int MaxImageMegabytes { get; set; } = 30;
    /// <summary>Unresolved images (not delivered yet, download failed) are retried this many times with exponential backoff, starting at RetryBaseMinutes.</summary>
    public int ImageRetryMax { get; set; } = 6;
    public int ImageRetryBaseMinutes { get; set; } = 5;
    /// <summary>Feeds that reference images by URL are re-checked (conditional GET) this often, so an image replaced in place is picked up. 0 disables.</summary>
    public int RemoteImageRecheckMinutes { get; set; } = 360;
}

public class StorageOptions
{
    public const string Section = "Storage";
    /// <summary>Relative paths are resolved against the API content root. Holds the SQLite DB, images, archive and the Data Protection key ring.</summary>
    public string DataPath { get; set; } = "App_Data";
}

/// <summary>
/// Behind a reverse proxy (Caddy, nginx, a cloud load balancer) the app sees the proxy as the client. X-Forwarded-For / -Proto are honoured
/// ONLY when the direct peer is a trusted proxy (loopback is always trusted); from anyone else they are ignored, so visitors cannot spoof their IP.
/// The app port must never be reachable from the internet except through the proxy.
/// </summary>
public class ForwardedHeadersSettings
{
    public const string Section = "ForwardedHeaders";
    /// <summary>Set false when no proxy is used at all.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Extra trusted proxies: IP addresses or CIDR networks (for example "172.28.0.0/16" for a Docker network). Entries may also be comma separated, which suits one environment variable.</summary>
    public string[] Trusted { get; set; } = [];
    /// <summary>How many proxies in a chain are looked through (1 = a single reverse proxy).</summary>
    public int ForwardLimit { get; set; } = 1;
    /// <summary>Header that carries the visitor's address instead of X-Forwarded-For, for platforms that set a sanitised single-value header (Fly.io: "Fly-Client-IP"). Empty = X-Forwarded-For. Still only honoured from a trusted proxy.</summary>
    public string? ClientIpHeader { get; set; }
}

public class SiteOptions
{
    public const string Section = "Site";
    public string Name { get; set; } = "Leader Properties";
    /// <summary>Time zone used to interpret open-home times in the feed.</summary>
    public string TimeZone { get; set; } = "Australia/Sydney";
    public ContactOptions Contact { get; set; } = new();
    /// <summary>Static "Our Agents" directory (the CRM feed only carries the listing agent of each property).</summary>
    public List<TeamMember> Team { get; set; } = new();
    /// <summary>Public preview mode: every non-GET /api request is refused, so strangers cannot submit forms or change anything.</summary>
    public bool PreviewReadOnly { get; set; }
}

public class ContactOptions
{
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
}

public class TeamMember
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Photo { get; set; } = "";
}

public class SchoolDataOptions
{
    public const string Section = "SchoolData";
    /// <summary>NSW Department of Education intake-zone shapefiles (CC BY).</summary>
    public string CatchmentsUrl { get; set; } = "https://data.nsw.gov.au/data/dataset/8b1e8161-7252-43d9-81ed-6311569cb1d7/resource/32d6f502-ddb1-45d9-b114-5e34ddfd33ac/download/catchments.zip";
    /// <summary>NSW public schools master dataset with coordinates (CC BY).</summary>
    public string MasterCsvUrl { get; set; } = "https://data.nsw.gov.au/data/dataset/78c10ea3-8d04-4c9c-b255-bbf8547e37e7/resource/3e6d5f6a-055c-440d-a690-fc0537c31095/download/master_dataset.csv";
    /// <summary>OpenStreetMap Overpass endpoint used for private schools and childcare centres (ODbL).</summary>
    public string OverpassUrl { get; set; } = "https://overpass-api.de/api/interpreter";
    /// <summary>Bounding box (south, west, north, east) for the OSM import. Default covers NSW. Tiled automatically.</summary>
    public double[] Region { get; set; } = [-37.6, 140.9, -28.1, 153.7];
    public string UserAgent { get; set; } = "LeaderPropertiesSite/1.0 (school data import; reception@leaderproperties.com.au)";
    public int PrivateSchoolRadiusKm { get; set; } = 5;
    /// <summary>Government schools outside the listing's intake zone are listed (after the zone schools) when within this distance.</summary>
    public int GovernmentSchoolRadiusKm { get; set; } = 5;
    public int ChildcareRadiusKm { get; set; } = 3;
}

public class NearbyOptions
{
    public const string Section = "Nearby";
    /// <summary>Background enrichment of listings (nearby places fetched from OpenStreetMap and cached locally). Pages never call external APIs.</summary>
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 60;
    /// <summary>A cached grid cell is refreshed after this many days.</summary>
    public int RefreshDays { get; set; } = 30;
    /// <summary>Overpass endpoints tried in order (first = primary, others = mirrors). Public servers are for light use: one request at a time.</summary>
    public string[] OverpassUrls { get; set; } = ["https://overpass-api.de/api/interpreter", "https://overpass.kumi.systems/api/interpreter"];
    public string UserAgent { get; set; } = "LeaderPropertiesSite/1.0 (nearby places; reception@leaderproperties.com.au)";
    /// <summary>Minimum pause between two Overpass requests.</summary>
    public double MinIntervalSeconds { get; set; } = 5;
    public int MaxCellsPerPass { get; set; } = 12;
    public int RetryMax { get; set; } = 4;
    public int RetryBaseMinutes { get; set; } = 5;
    public int MaxPerSubcategory { get; set; } = 5;
    /// <summary>Per sub-type radius override in km, keyed by Train, Metro, LightRail, Ferry, Bus, Supermarket, ShoppingCentre, Park, Hospital, MedicalCentre, Library, Cafe, Restaurant, Gym.</summary>
    public Dictionary<string, double> RadiiKm { get; set; } = new();
    /// <summary>Map tiles. The public OpenStreetMap server is for light use only; set a MapTiler/Stadia/etc. URL (with your key) in production.</summary>
    public string TileUrl { get; set; } = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    public string TileAttribution { get; set; } = "&copy; OpenStreetMap contributors";
}

public class GeocodingOptions
{
    public const string Section = "Geocoding";
    /// <summary>Background job that fills in coordinates for listings whose feed has none. Results are cached in the school database.</summary>
    public bool Enabled { get; set; } = true;
    public string Provider { get; set; } = "Nominatim";
    public string BaseUrl { get; set; } = "https://nominatim.openstreetmap.org";
    /// <summary>Nominatim's usage policy requires an identifying User-Agent. Maximum rate is 1 request/second.</summary>
    public string UserAgent { get; set; } = "LeaderPropertiesSite/1.0 (property site geocoder; reception@leaderproperties.com.au)";
    public double MinIntervalSeconds { get; set; } = 1.2;
    public int PollSeconds { get; set; } = 60;
    public int RetryFailedAfterDays { get; set; } = 7;
}

public class AdminOptions
{
    public const string Section = "Admin";
    /// <summary>Optional machine-to-machine credential: send it as X-Admin-Key to call /api/admin/* (e.g. from a scheduler). Empty = disabled.</summary>
    public string ApiKey { get; set; } = "";
    public string Username { get; set; } = "admin";
    /// <summary>Preferred. PBKDF2 hash produced by `dotnet run --project src/PropertySite.Api -- hash-password "..."`.</summary>
    public string PasswordHash { get; set; } = "";
    /// <summary>Plain-text alternative to PasswordHash. Never commit; use user-secrets or the Admin__Password environment variable.</summary>
    public string Password { get; set; } = "";
    public int SessionHours { get; set; } = 8;
    public int MaxFailedAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 10;
    /// <summary>
    /// Test/dev escape hatch: keep the shared Admin:* login working even after a real administrator account exists.
    /// Leave false on a real server (Development always allows the shared login).
    /// </summary>
    public bool SharedLoginAlongsideAccounts { get; set; }
}

public class SetupOptions
{
    public const string Section = "Setup";
    /// <summary>
    /// One-time secret (at least 24 characters) that opens the first-admin page at /setup#token=... while no active admin exists.
    /// Keep it in a secret / environment variable (Setup__Token) and remove it once the first admin has been created.
    /// </summary>
    public string Token { get; set; } = "";
    public const int MinTokenLength = 24;
}

public class MailOptions
{
    public const string Section = "Mail";
    /// <summary>Pickup = write .eml files to disk (default, nothing leaves the machine); Smtp = really send; Off = queue but never deliver.</summary>
    public string Mode { get; set; } = "Pickup";
    public SmtpOptions Smtp { get; set; } = new();
    public string FromAddress { get; set; } = "noreply@leaderproperties.com.au";
    public string FromName { get; set; } = "Leader Properties Website";
    /// <summary>Used when the listing agent has no email in the feed.</summary>
    public string DefaultTo { get; set; } = "reception@leaderproperties.com.au";
    public string? Cc { get; set; }
    /// <summary>Safety valve for testing: when set, EVERY message goes only to this address, with a [TEST] subject prefix and the real recipients listed in the body.</summary>
    public string? RedirectAllTo { get; set; }
    /// <summary>Send the applicant a confirmation copy. Off by default.</summary>
    public bool SendApplicantConfirmation { get; set; }
    /// <summary>Send the person who made an enquiry a short, generic confirmation copy. Off by default; throttled per address and per hour.</summary>
    public bool SendEnquirerConfirmation { get; set; }
    /// <summary>Where queued attachments and pickup .eml files live. Empty = an 'outbox' folder inside the data folder (Storage:DataPath). Must NOT be inside the public /media/images folder.</summary>
    public string OutboxPath { get; set; } = "";
    public int MaxAttempts { get; set; } = 6;
    public int[] RetryMinutes { get; set; } = [1, 5, 15, 60];
    public int PollSeconds { get; set; } = 10;
    /// <summary>How long attachment files of messages that failed permanently are kept.</summary>
    public int FailedRetentionDays { get; set; } = 14;
    public string PublicSiteUrl { get; set; } = "http://localhost:5173";
}

public class SmtpOptions
{
    public string Host { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    /// <summary>StartTls | SslOnConnect | None</summary>
    public string Security { get; set; } = "StartTls";
    public string Username { get; set; } = "";
    /// <summary>Secret. Use user-secrets or the Mail__Smtp__Password environment variable. Never logged.</summary>
    public string Password { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password);
}

public class ApplicationOptions
{
    public const string Section = "Applications";
    public int MaxFiles { get; set; } = 10;
    public long MaxFileBytes { get; set; } = 10 * 1024 * 1024;
    public long MaxTotalBytes { get; set; } = 15 * 1024 * 1024;
    public int PerIpPerHour { get; set; } = 10;
    /// <summary>Optional Cloudflare Turnstile secret. Empty = CAPTCHA disabled.</summary>
    public string TurnstileSecret { get; set; } = "";
}