using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using PropertySite.Api.Parsing;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;
using SkiaSharp;

namespace PropertySite.Tests;

/// <summary>Scenario tests for images and for the same listing arriving several times.</summary>
public class ImageSyncTests : IAsyncLifetime
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-img-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSource _source = new();
    private readonly FakeHttp _http = new();
    private readonly SyncOptions _opt = new() { DownloadRemoteImages = true, ImageRetryBaseMinutes = 5, ThumbPixels = 100, LargePixels = 200 };
    private AppDbContext _db = null!;
    private DateTime _now = DateTime.UtcNow;

    public async Task InitializeAsync()
    {
        await _conn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _conn.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private FeedSyncService Svc()
    {
        var paths = new DataPaths(Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataPath = _dir }), new FakeEnv());
        var sync = new Stub<SyncOptions>(_opt);
        var feed = new Stub<FeedOptions>(new FeedOptions());
        var images = new ImageStore(paths, sync, _http, NullLogger<ImageStore>.Instance);
        return new FeedSyncService(_db, _source, [new ReaxmlFeedParser()], images, paths, feed, sync, NullLogger<FeedSyncService>.Instance);
    }

    private async Task<SyncRun> Run() { _db.ChangeTracker.Clear(); return await Svc().RunAsync("test", default); }

    private async Task<Property> Listing(string id = "L1")
    {
        _db.ChangeTracker.Clear();
        return await _db.Properties.Include(p => p.Images).SingleAsync(p => p.ExternalId == id);
    }

    private string ImageFolder(string id = "L1") => Path.Combine(_dir, "images", id);

    private static byte[] Jpeg(SKColor colour, int w = 400, int h = 300)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(colour);
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Jpeg, 90).ToArray();
    }

    private static string Xml(string id, string price, string mod, string status = "current", params (string Id, string Src, string? Mod)[] imgs) => $"""
        <propertyList><residential modTime="{mod}" status="{status}"><uniqueID>{id}</uniqueID><price display="yes">{price}</price>
        <address><streetNumber>1</streetNumber><street>Test Street</street><suburb>Burwood</suburb><state>NSW</state><postcode>2134</postcode></address>
        <category name="House"/>
        <images>{string.Concat(imgs.Select(i => $"<img id=\"{i.Id}\" url=\"{i.Src}\" format=\"jpg\"{(i.Mod == null ? "" : $" modTime=\"{i.Mod}\"")}/>"))}</images>
        </residential></propertyList>
        """;

    [Fact]
    public async Task Same_listing_sent_three_times_keeps_exactly_the_latest_version()
    {
        var red = Jpeg(SKColors.Red); var green = Jpeg(SKColors.Green); var blue = Jpeg(SKColors.Blue); var gold = Jpeg(SKColors.Gold);
        _source.Put("a.jpg", red); _source.Put("b.jpg", green); _source.Put("c.jpg", blue);
        _source.Put("v1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", "a.jpg", null), ("2", "b.jpg", null), ("3", "c.jpg", null)));
        await Run();
        var v1 = await Listing();
        Assert.Equal(3, v1.Images.Count);
        Assert.All(v1.Images, i => Assert.NotNull(i.ThumbUrl));

        // v2: price change, picture b removed, picture d added, c moved to the front
        _source.Put("d.jpg", gold);
        _source.Put("v2.xml", Xml("L1", "925000", "2026-12-02-09:00:00", "current", ("1", "c.jpg", null), ("2", "a.jpg", null), ("3", "d.jpg", null)), ageMinutes: 10);
        await Run();
        var v2 = await Listing();
        Assert.Equal(925000, v2.Price);
        Assert.Equal(["c.jpg", "a.jpg", "d.jpg"], v2.Images.OrderBy(i => i.SortOrder).Select(i => i.SourceKey).ToArray());

        // v3: b comes back, a is replaced by new content under the same name, price changes again
        _source.Put("a.jpg", Jpeg(SKColors.Purple), ageMinutes: 20);
        _source.Put("v3.xml", Xml("L1", "950000", "2026-12-03-09:00:00", "current", ("1", "b.jpg", null), ("2", "a.jpg", null)), ageMinutes: 30);
        await Run();

        Assert.Equal(1, await _db.Properties.CountAsync());
        var v3 = await Listing();
        Assert.Equal(950000, v3.Price);
        Assert.Equal(["b.jpg", "a.jpg"], v3.Images.OrderBy(i => i.SortOrder).Select(i => i.SourceKey).ToArray());
        var keep = v3.Images.SelectMany(i => new[] { i.Url, i.ThumbUrl }).Where(u => u != null).Select(u => Path.GetFileName(u!)).ToHashSet();
        var onDisk = Directory.GetFiles(ImageFolder()).Select(f => Path.GetFileName(f)!).ToHashSet();
        Assert.Equal(keep, onDisk);
        // the old (red) version of a.jpg is gone: no file from v1 for a.jpg survives
        var oldA = v1.Images.Single(i => i.SourceKey == "a.jpg");
        Assert.DoesNotContain(Path.GetFileName(oldA.Url), onDisk);
    }

    [Fact]
    public async Task Older_file_arriving_after_a_newer_one_is_ignored_and_counted()
    {
        _source.Put("a.jpg", Jpeg(SKColors.Red));
        _source.Put("new.xml", Xml("L1", "950000", "2026-12-05-09:00:00", "current", ("1", "a.jpg", null)));
        await Run();
        var before = await Listing();

        _source.Put("b.jpg", Jpeg(SKColors.Blue));
        _source.Put("old.xml", Xml("L1", "800000", "2026-12-01-09:00:00", "current", ("1", "b.jpg", null)), ageMinutes: 10);
        var run = await Run();

        var after = await Listing();
        Assert.Equal(950000, after.Price);
        Assert.Equal(before.Images.Single().Url, after.Images.Single().Url);
        Assert.Equal(1, run.ListingsSkippedStale);
        Assert.Equal(0, run.ListingsUpserted);
        // the stale delivery must not have written files
        Assert.Single(Directory.GetFiles(ImageFolder()), f => f.EndsWith("_l.jpg"));
    }

    [Fact]
    public async Task Xml_arriving_before_its_images_completes_on_the_next_pass_without_touching_the_xml()
    {
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", "a.jpg", null), ("2", "b.jpg", null)));
        var first = await Run();
        Assert.Empty((await Listing()).Images);
        Assert.Equal(2, first.ImagesMissing);
        Assert.Equal(2, (await _db.ProcessedFiles.SingleAsync()).MissingImages);

        // nothing changed: the next pass must leave it alone
        var idle = await Run();
        Assert.Equal(0, idle.FilesProcessed);

        _source.Put("a.jpg", Jpeg(SKColors.Red), ageMinutes: 5);
        _source.Put("b.jpg", Jpeg(SKColors.Blue), ageMinutes: 5);
        var second = await Run();
        Assert.Equal(1, second.FilesProcessed);
        Assert.Equal(0, second.ImagesMissing);
        Assert.Equal(2, (await Listing()).Images.Count);
    }

    [Fact]
    public async Task Image_that_is_still_being_uploaded_is_not_read_until_it_is_old_enough()
    {
        _opt.MinFileAgeSeconds = 60;
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", "a.jpg", null)));
        _source.Put("a.jpg", Jpeg(SKColors.Red), ageMinutes: null, ageSeconds: 5);
        var first = await Run();
        Assert.Empty((await Listing()).Images);
        Assert.Equal(1, first.ImagesMissing);

        _source.Put("a.jpg", Jpeg(SKColors.Red), ageMinutes: 5);
        await Run();
        Assert.Single((await Listing()).Images);
    }

    [Fact]
    public async Task Feed_file_that_is_too_young_is_skipped_and_counted()
    {
        _opt.MinFileAgeSeconds = 60;
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00"), ageMinutes: null, ageSeconds: 3);
        var run = await Run();
        Assert.Equal(1, run.FilesTooNew);
        Assert.Equal(0, await _db.Properties.CountAsync());
        Assert.Equal(0, await _db.ProcessedFiles.CountAsync());
    }

    [Fact]
    public async Task Url_image_replaced_in_place_is_refreshed_and_unchanged_one_is_not_downloaded_again()
    {
        const string url = "http://img.test/pic.jpg";
        _http.Set(url, Jpeg(SKColors.Red), "\"v1\"");
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", url, "2026-12-01-09:00:00")));
        await Run();
        var first = (await Listing()).Images.Single();
        Assert.Equal("\"v1\"", first.ETag);
        Assert.Equal(1, _http.Gets);

        // recheck is due, the server says 304: nothing is downloaded, the image stays
        _opt.RemoteImageRecheckMinutes = 0;
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", url, "2026-12-01-09:00:00")), ageMinutes: 5);
        await Run();
        Assert.Equal(first.Url, (await Listing()).Images.Single().Url);
        Assert.Equal(1, _http.Gets);

        // same URL, new picture, and the feed says so through the per-image modTime
        _http.Set(url, Jpeg(SKColors.Green), "\"v2\"");
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-02-09:00:00", "current", ("1", url, "2026-12-02-09:00:00")), ageMinutes: 10);
        await Run();
        var second = (await Listing()).Images.Single();
        Assert.NotEqual(first.Url, second.Url);
        Assert.Equal("\"v2\"", second.ETag);
        Assert.DoesNotContain(Path.GetFileName(first.Url), Directory.GetFiles(ImageFolder()).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Url_image_changed_without_a_feed_modtime_is_found_by_the_periodic_recheck()
    {
        const string url = "http://img.test/quiet.jpg";
        _http.Set(url, Jpeg(SKColors.Red), "\"v1\"");
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", url, null)));
        await Run();
        var first = (await Listing()).Images.Single();
        var row = await _db.ProcessedFiles.AsNoTracking().SingleAsync();
        Assert.NotNull(row.NextRecheckUtc);

        // not due yet: no request at all
        await Run();
        Assert.Equal(1, _http.Gets);

        // make it due and change the picture on the server
        await _db.ProcessedFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.NextRecheckUtc, DateTime.UtcNow.AddMinutes(-1)));
        _http.Set(url, Jpeg(SKColors.Blue), "\"v2\"");
        await Run();
        Assert.NotEqual(first.Url, (await Listing()).Images.Single().Url);
    }

    [Fact]
    public async Task Failed_download_is_retried_later_and_the_listing_still_shows_without_it()
    {
        const string url = "http://img.test/flaky.jpg";
        _http.Fail(url);
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", url, null)));
        var first = await Run();
        Assert.Equal(1, await _db.Properties.CountAsync());
        Assert.Empty((await Listing()).Images);
        Assert.Equal(1, first.ImagesMissing);
        var row = await _db.ProcessedFiles.AsNoTracking().SingleAsync();
        Assert.Equal(1, row.ImageRetries);
        Assert.NotNull(row.NextRecheckUtc);
        Assert.Equal(1, _http.Gets);

        // not yet time to retry
        await Run();
        Assert.Equal(1, _http.Gets);

        // the server recovers and the retry becomes due
        _http.Set(url, Jpeg(SKColors.Red), null);
        await _db.ProcessedFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.NextRecheckUtc, DateTime.UtcNow.AddMinutes(-1)));
        var retry = await Run();
        Assert.Equal(2, _http.Gets);
        Assert.Equal(0, retry.ImagesMissing);
        Assert.Single((await Listing()).Images);
        Assert.Equal(0, (await _db.ProcessedFiles.AsNoTracking().SingleAsync()).ImageRetries);
    }

    [Fact]
    public async Task Retries_stop_after_the_configured_maximum()
    {
        const string url = "http://img.test/dead.jpg";
        _opt.ImageRetryMax = 2;
        _http.Fail(url);
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", url, null)));
        await Run();
        for (var i = 0; i < 4; i++)
        {
            await _db.ProcessedFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.NextRecheckUtc, f => f.NextRecheckUtc == null ? null : (DateTime?)DateTime.UtcNow.AddMinutes(-1)));
            await Run();
        }
        Assert.Equal(3, _http.Gets); // first try + 2 retries
        Assert.Null((await _db.ProcessedFiles.AsNoTracking().SingleAsync()).NextRecheckUtc);
    }

    [Fact]
    public async Task Images_get_thumbnail_and_large_variants_no_bigger_than_configured()
    {
        _source.Put("a.jpg", Jpeg(SKColors.Red, 1000, 600));
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", "a.jpg", null)));
        await Run();
        var img = (await Listing()).Images.Single();
        Assert.NotNull(img.ThumbUrl);
        var large = SKBitmap.Decode(Path.Combine(_dir, img.Url.Replace("/media/", "").Replace('/', Path.DirectorySeparatorChar)));
        var thumb = SKBitmap.Decode(Path.Combine(_dir, img.ThumbUrl!.Replace("/media/", "").Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(200, large.Width);
        Assert.Equal(100, thumb.Width);
        Assert.Equal(200, img.Width);
    }

    [Fact]
    public async Task Hundred_images_are_all_stored()
    {
        var imgs = new List<(string, string, string?)>();
        for (var i = 1; i <= 100; i++)
        {
            _source.Put($"p{i}.jpg", Jpeg(new SKColor((byte)(i * 2), (byte)(255 - i), 128), 300 + i, 200));
            imgs.Add((i.ToString(), $"p{i}.jpg", null));
        }
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", imgs.ToArray()));
        var run = await Run();
        Assert.Equal(100, (await Listing()).Images.Count);
        Assert.Equal(100, run.ImagesStored);
        Assert.Equal(0, run.ImagesMissing);
    }

    [Fact]
    public async Task Failed_save_does_not_leave_database_rows_pointing_at_deleted_files()
    {
        _source.Put("a.jpg", Jpeg(SKColors.Red));
        _source.Put("L1.xml", Xml("L1", "900000", "2026-12-01-09:00:00", "current", ("1", "a.jpg", null)));
        await Run();
        var good = (await Listing()).Images.Single();

        // v2 replaces the image, but the commit fails: a trigger rejects the update of the property row
        _source.Put("b.jpg", Jpeg(SKColors.Blue));
        _source.Put("L1.xml", Xml("L1", "950000", "2026-12-02-09:00:00", "current", ("1", "b.jpg", null)), ageMinutes: 10);
        await _db.Database.ExecuteSqlRawAsync("CREATE TRIGGER block_update BEFORE UPDATE ON Properties BEGIN SELECT RAISE(ABORT, 'blocked'); END;");
        var run = await Run();
        await _db.Database.ExecuteSqlRawAsync("DROP TRIGGER block_update;");

        Assert.Equal(1, run.FilesFailed);
        var kept = (await Listing()).Images.Single();
        Assert.Equal(good.Url, kept.Url);
        Assert.True(File.Exists(Path.Combine(_dir, kept.Url.Replace("/media/", "").Replace('/', Path.DirectorySeparatorChar))));

        // and the next pass recovers
        var again = await Run();
        Assert.Equal(0, again.FilesFailed);
        Assert.Equal("b.jpg", (await Listing()).Images.Single().SourceKey);
    }

    [Theory]
    [InlineData("sold", ListingStatus.Sold)]
    [InlineData("leased", ListingStatus.Leased)]
    [InlineData("withdrawn", ListingStatus.Withdrawn)]
    public async Task Sold_leased_and_withdrawn_listings_leave_the_current_results(string feedStatus, ListingStatus expected)
    {
        _source.Put("a.xml", Xml("L1", "900000", "2026-12-01-09:00:00"));
        await Run();
        Assert.Equal(1, await _db.Properties.CountAsync(p => p.Status == ListingStatus.Current));
        _source.Put("b.xml", Xml("L1", "900000", "2026-12-02-09:00:00", feedStatus), ageMinutes: 10);
        await Run();
        _db.ChangeTracker.Clear();
        Assert.Equal(expected, (await _db.Properties.SingleAsync()).Status);
        Assert.Equal(0, await _db.Properties.CountAsync(p => p.Status == ListingStatus.Current));
    }

    private sealed class Stub<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    /// <summary>Files with modification times in the past; a later <c>ageMinutes</c> value means a newer file (the larger the number, the more recent).</summary>
    private sealed class FakeSource : IFeedSource, IFeedSession
    {
        private readonly Dictionary<string, (byte[] Data, DateTime Modified)> _files = new();
        private int _tick;
        public string Name => "Fake";

        public void Put(string name, byte[] data, int? ageMinutes = 0, int ageSeconds = 0)
        {
            var modified = ageMinutes == null
                ? DateTime.UtcNow.AddSeconds(-ageSeconds)
                : DateTime.UtcNow.AddDays(-1).AddMinutes((ageMinutes ?? 0) + ++_tick * 0.01);
            _files[name] = (data, modified);
        }

        public void Put(string name, string content, int? ageMinutes = 0, int ageSeconds = 0) => Put(name, System.Text.Encoding.UTF8.GetBytes(content), ageMinutes, ageSeconds);

        public Task<IFeedSession> OpenAsync(CancellationToken ct) => Task.FromResult<IFeedSession>(this);
        public Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FeedFileInfo>>(_files.Select(f => new FeedFileInfo(f.Key, f.Key, "", f.Value.Data.Length, f.Value.Modified)).ToList());
        public Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct) => Task.FromResult(_files[file.Path].Data);
        public Task DeleteAsync(FeedFileInfo file, CancellationToken ct) => throw new InvalidOperationException("Sync must be read-only by default");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Tiny image web server: honours If-None-Match, can be told to fail.</summary>
    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Dictionary<string, (byte[]? Data, string? ETag)> _urls = new();
        public int Gets;
        public void Set(string url, byte[] data, string? etag) => _urls[url] = (data, etag);
        public void Fail(string url) => _urls[url] = (null, null);
        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Interlocked.Increment(ref owner.Gets);
                if (!owner._urls.TryGetValue(request.RequestUri!.ToString(), out var entry) || entry.Data == null)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                if (entry.ETag != null && request.Headers.TryGetValues("If-None-Match", out var inm) && inm.Contains(entry.ETag))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
                var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(entry.Data) };
                resp.Content.Headers.ContentType = new("image/jpeg");
                if (entry.ETag != null) resp.Headers.TryAddWithoutValidation("ETag", entry.ETag);
                return Task.FromResult(resp);
            }
        }
    }
}
