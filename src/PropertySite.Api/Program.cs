using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using System.Threading.RateLimiting;
using PropertySite.Api.Feed;
using PropertySite.Api.Mail;
using PropertySite.Api.Nearby;
using PropertySite.Api.Options;
using PropertySite.Api.Parsing;
using PropertySite.Api.Schools;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;

// `dotnet run -- hash-password "<password>"` prints a value for Admin:PasswordHash.
if (args.Length == 2 && args[0] == "hash-password")
{
    Console.WriteLine(PasswordHasher.Hash(args[1]));
    return;
}

// `PropertySite.Api healthcheck [url]` exits 0 when /health answers 200. Used by the Docker HEALTHCHECK (the runtime image has no curl).
if (args.Length >= 1 && args[0] == "healthcheck")
{
    var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';')[0] ?? "8080";
    var url = args.Length > 1 ? args[1] : $"http://127.0.0.1:{port}/health";
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var hostHeader = HealthCheckHost.From(Environment.GetEnvironmentVariable("AllowedHosts"));
        if (hostHeader != null) request.Headers.Host = hostHeader;
        Environment.ExitCode = (await client.SendAsync(request)).IsSuccessStatusCode ? 0 : 1;
    }
    catch { Environment.ExitCode = 1; }
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FeedOptions>(builder.Configuration.GetSection(FeedOptions.Section));
builder.Services.Configure<SyncOptions>(builder.Configuration.GetSection(SyncOptions.Section));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.Section));
builder.Services.Configure<SiteOptions>(builder.Configuration.GetSection(SiteOptions.Section));
builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.Section));

builder.Services.Configure<SchoolDataOptions>(builder.Configuration.GetSection(SchoolDataOptions.Section));
builder.Services.Configure<GeocodingOptions>(builder.Configuration.GetSection(GeocodingOptions.Section));
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection(MailOptions.Section));
// Email settings saved by an administrator (Settings > Email) are layered over the configuration values.
builder.Services.AddSingleton<SettingSecrets>();
builder.Services.AddSingleton<MailSettingsStore>();
builder.Services.AddSingleton<FeedSettingsStore>();
builder.Services.AddOptions<MailOptions>().PostConfigure<MailSettingsStore>((o, store) => store.Overlay(o));
builder.Services.AddOptions<FeedOptions>().PostConfigure<FeedSettingsStore>((o, store) => store.Overlay(o));
builder.Services.AddOptions<SyncOptions>().PostConfigure<FeedSettingsStore>((o, store) => store.Overlay(o));
builder.Services.Configure<ApplicationOptions>(builder.Configuration.GetSection(ApplicationOptions.Section));

builder.Services.AddSingleton<DataPaths>();
builder.Services.AddSingleton<SiteClock>();
builder.Services.AddHttpClient();

var forwarded = builder.Configuration.GetSection(ForwardedHeadersSettings.Section).Get<ForwardedHeadersSettings>() ?? new();
if (forwarded.Enabled) builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o => ForwardedHeadersSetup.Apply(o, forwarded));

// Cookies and antiforgery tokens are protected with keys kept in the data folder, so sessions survive restarts and redeploys.
builder.Services.AddDataProtection().SetApplicationName("PropertySite")
    .PersistKeysToFileSystem(new DirectoryInfo(DataPaths.KeyRingFolder(builder.Configuration, builder.Environment.ContentRootPath)));

builder.Services.AddDbContext<AppDbContext>((sp, o) =>
    o.UseSqlite($"Data Source={Path.Combine(sp.GetRequiredService<DataPaths>().Root, "propertysite.db")}"));

// School catchments + nearby schools/childcare live in their own SQLite file so they can be re-imported independently.
builder.Services.AddDbContext<SchoolDbContext>((sp, o) =>
    o.UseSqlite($"Data Source={Path.Combine(sp.GetRequiredService<DataPaths>().Root, "schools.db")}"));
builder.Services.AddScoped<AgentDirectory>();
builder.Services.AddScoped<SchoolService>();
builder.Services.AddScoped<SchoolDataImporter>();
builder.Services.AddScoped<IGeocoder, NominatimGeocoder>();
builder.Services.AddHostedService<GeocodingBackgroundService>();

// "What's around": places cached from OpenStreetMap (more providers can be registered as INearbyPlaceProvider)
builder.Services.Configure<NearbyOptions>(builder.Configuration.GetSection(NearbyOptions.Section));
builder.Services.AddSingleton<INearbyPlaceProvider, OverpassPlaceProvider>();
builder.Services.AddScoped<NearbyService>();
builder.Services.AddScoped<NearbyEnrichmentService>();
builder.Services.AddHostedService<NearbyEnrichmentBackgroundService>();

// Feed source: pick via Feed:Source ("Local" for demo, "Sftp" for the real agency feed)
builder.Services.AddSingleton<LocalFolderFeedSource>();
builder.Services.AddSingleton<Func<Renci.SshNet.ConnectionInfo, Renci.SshNet.ISftpClient>>(_ => info => new Renci.SshNet.SftpClient(info));
builder.Services.AddSingleton<SftpFeedSource>();
// Settings > Property feed (saved in the database) can switch the source at runtime, so it is chosen on every call.
builder.Services.AddSingleton<IFeedSource, ConfiguredFeedSource>();

// Parsers are tried in this order. Add a new IFeedParser here when the real template format is known.
builder.Services.AddSingleton<IFeedParser, ReaxmlFeedParser>();
builder.Services.AddSingleton<IFeedParser, JsonFeedParser>();
builder.Services.AddSingleton<IFeedParser, CsvFeedParser>();

builder.Services.AddSingleton<ImageStore>();
builder.Services.AddScoped<FeedSyncService>();
builder.Services.AddHostedService<FeedSyncBackgroundService>();

// Admin sign-in: HttpOnly SameSite=Strict cookie for people, X-Admin-Key (optional) for schedulers.
builder.Services.AddSingleton<AdminCredentials>();
builder.Services.AddScoped<StaffAccounts>();
builder.Services.Configure<SetupOptions>(builder.Configuration.GetSection(SetupOptions.Section));
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-CSRF-TOKEN";
    o.Cookie.Name = "ps_csrf";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});
builder.Services.AddAuthentication(AuthRoles.CookieScheme)
    .AddCookie(AuthRoles.CookieScheme, o =>
    {
        o.Cookie.Name = "ps_admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.SlidingExpiration = false;
        o.Events.OnValidatePrincipal = StaffCookieValidator.ValidateAsync;
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    })
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null);
builder.Services.AddAuthorization(AuthRoles.AddPolicies);

// Email: every outgoing message is queued in the DB outbox and sent by a background service with retry/backoff.
builder.Services.AddSingleton<OutboxPaths>();
builder.Services.AddSingleton<IEmailSender, PickupEmailSender>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<OutboxService>();
builder.Services.AddScoped<OutboxDispatcher>();
builder.Services.AddHostedService<OutboxBackgroundService>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("applications", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, ctx.RequestServices.GetRequiredService<IOptions<ApplicationOptions>>().Value.PerIpPerHour), Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
});

builder.Services.AddControllers().AddJsonOptions(o =>
    o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase);

var app = builder.Build();

var paths = app.Services.GetRequiredService<DataPaths>();
app.Services.GetRequiredService<AdminCredentials>(); // resolve at startup so the dev password / disabled-login warning is logged immediately
if (forwarded.Enabled) app.UseForwardedHeaders(); // first: everything below (rate limiter, login lockout, Secure cookies) must see the visitor, not the proxy

// `dotnet PropertySite.Api.dll backup <folder>` writes a consistent, timestamped backup of the databases, images and key ring, then exits.
if (args.Length == 2 && args[0] == "backup")
{
    var target = DataBackup.CreateFullBackup(paths.Root, args[1]);
    Console.WriteLine($"Backup written to {target}");
    return;
}
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var upgradeLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SchemaUpgrade");
    DataBackup.UpgradeWithSnapshot(db, paths.Root, "propertysite.db", upgradeLog);
    DataBackup.UpgradeWithSnapshot(scope.ServiceProvider.GetRequiredService<SchoolDbContext>(), paths.Root, "schools.db", upgradeLog);
    SamplePlaceholderCleanup.RemoveSeededSuburbPlaceholders(db);
    // Write-ahead logging lets sign-ins, edits and the background sync write at the same time without "database is locked"
    // (the setting is stored in the database file, so it sticks).
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    app.Services.GetRequiredService<MailSettingsStore>().Load();
    app.Services.GetRequiredService<FeedSettingsStore>().Load();
}

// `docker-entrypoint.sh create-staff EMAIL "Name" Admin|Agent` and `reset-staff-password EMAIL` print a one-time temporary password, then exit.
if (StaffCli.IsCommand(args))
{
    Environment.ExitCode = await StaffCli.RunAsync(args, app.Services, Console.Out, Console.Error);
    return;
}

if (!app.Environment.IsDevelopment())
{
    var o = app.Services;
    bool anyAdmin, setupOpen;
    using (var checkScope = o.CreateScope())
    {
        anyAdmin = await checkScope.ServiceProvider.GetRequiredService<StaffAccounts>().AnyActiveAdminAsync();
        setupOpen = !anyAdmin && (o.GetRequiredService<IOptions<SetupOptions>>().Value.Token ?? "").Length >= SetupOptions.MinTokenLength;
    }
    if (setupOpen) app.Logger.LogWarning("First-admin setup is OPEN: the owner can create the first administrator at /setup using the Setup:Token link. Remove Setup__Token once done.");
    var feedNow = o.GetRequiredService<IOptionsMonitor<FeedOptions>>().CurrentValue;
    foreach (var warning in FeedWarnings.Evaluate(false, feedNow, app.Environment.ContentRootPath, o.GetRequiredService<FeedSettingsStore>().Current.PasswordLost))
    {
        if (warning.Contains("NO LISTINGS", StringComparison.Ordinal)) app.Logger.LogError("FEED: {Problem}", warning);
        else app.Logger.LogWarning("FEED: {Problem}", warning);
    }
    ProductionChecks.Report(
        ProductionChecks.Evaluate(false, feedNow, o.GetRequiredService<IOptionsMonitor<MailOptions>>().CurrentValue,
            o.GetRequiredService<AdminCredentials>().Enabled || anyAdmin || setupOpen, app.Configuration["AllowedHosts"], o.GetRequiredService<IOptions<NearbyOptions>>().Value),
        app.Configuration.GetValue<bool>(ProductionChecks.FailOnUnsafeKey), app.Logger);
}

// `dotnet run -- import-school-data` downloads and loads the school datasets, then exits.
if (args.Length >= 1 && args[0] == "import-school-data")
{
    using var importScope = app.Services.CreateScope();
    var result = await importScope.ServiceProvider.GetRequiredService<SchoolDataImporter>().RunAsync(CancellationToken.None);
    Console.WriteLine($"School import {(result.Success ? "OK" : "FAILED")}: {result.GovernmentSchools} government schools, {result.Catchments} intake zones, {result.PrivateSchools} private schools, {result.ChildcareCentres} childcare centres. {result.Message}");
    Environment.ExitCode = result.Success ? 0 : 1;
    return;
}

// Images downloaded from the feed
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(paths.Images),
    RequestPath = "/media/images",
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "public,max-age=86400"
});

// Built React app (copied to wwwroot by start.ps1 -Build)
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRateLimiter();
app.UseMiddleware<PreviewReadOnlyMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
// Unknown API routes must be a JSON 404, not the SPA shell served with 200.
app.Map("/api/{**rest}", () => Results.NotFound(new { error = "Not found" }));
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
