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

namespace PropertySite.Tests;

public class SyncTests : IAsyncLifetime
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSource _source = new();
    private AppDbContext _db = null!;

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

    private FeedSyncService NewService()
    {
        var paths = new DataPaths(Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataPath = _dir }), new FakeEnv());
        var sync = new OptionsMonitorStub<SyncOptions>(new SyncOptions { DownloadRemoteImages = false });
        var feed = new OptionsMonitorStub<FeedOptions>(new FeedOptions());
        var images = new ImageStore(paths, sync, null!, NullLogger<ImageStore>.Instance);
        return new FeedSyncService(_db, _source, [new ReaxmlFeedParser(), new JsonFeedParser(), new CsvFeedParser()],
            images, paths, feed, sync, NullLogger<FeedSyncService>.Instance);
    }

    private static string Xml(string id, string price, string status = "current", string mod = "2026-12-01-09:00:00") => $"""
        <propertyList><residential modTime="{mod}" status="{status}"><uniqueID>{id}</uniqueID><price display="yes">{price}</price>
        <address><streetNumber>1</streetNumber><street>Test Street</street><suburb>Burwood</suburb><state>NSW</state><postcode>2134</postcode></address>
        <category name="House"/></residential></propertyList>
        """;

    [Fact]
    public async Task Sync_inserts_then_updates_by_external_id()
    {
        _source.Put("a.xml", Xml("L1", "900000"));
        await NewService().RunAsync("test", default);
        Assert.Equal(900000, (await _db.Properties.SingleAsync()).Price);

        _source.Put("a.xml", Xml("L1", "950000", mod: "2026-12-02-09:00:00"));
        await NewService().RunAsync("test", default);
        var p = await _db.Properties.SingleAsync();
        Assert.Equal(950000, p.Price);
    }

    [Fact]
    public async Task Sync_skips_unchanged_files_and_isolates_bad_files()
    {
        _source.Put("good.xml", Xml("G1", "500000"));
        _source.Put("bad.xml", "<propertyList><residential>");
        _source.Put("notes.txt", "ignored");

        var first = await NewService().RunAsync("test", default);
        Assert.Equal(1, await _db.Properties.CountAsync());
        Assert.Equal(1, first.FilesProcessed);
        Assert.Equal(1, first.FilesFailed);
        // a malformed REAXML file is a visible failure with a clear reason, not "no parser recognised it"
        var bad = await _db.ProcessedFiles.SingleAsync(f => f.Path == "bad.xml");
        Assert.Equal("Failed", bad.Status);
        Assert.Contains("Invalid REAXML", bad.Message);

        var second = await NewService().RunAsync("test", default);
        Assert.Equal(0, second.FilesProcessed);
    }

    [Fact]
    public async Task Dotfiles_server_files_and_unknown_extensions_in_the_drop_folder_are_ignored()
    {
        _source.Put(".htaccess", "Require all denied");
        _source.Put(".hidden.xml", "<propertyList><residential>");
        _source.Put("index.html", "<html></html>");
        _source.Put("web.config", "<configuration/>");
        _source.Put("feed.xml.bak", "<propertyList><residential>");
        _source.Put("good.xml", Xml("G1", "500000"));

        var run = await NewService().RunAsync("test", default);

        Assert.Equal(1, run.FilesFound);
        Assert.Equal(1, run.FilesProcessed);
        Assert.Equal(0, run.FilesFailed);
        Assert.Equal(["good.xml"], await _db.ProcessedFiles.Select(f => f.Path).ToListAsync());
    }

    [Fact]
    public async Task Sync_applies_sold_status_from_a_later_file()
    {
        _source.Put("a.xml", Xml("S1", "700000"));
        await NewService().RunAsync("test", default);
        _source.Put("a.xml", Xml("S1", "700000", "sold", "2026-12-03-09:00:00"));
        await NewService().RunAsync("test", default);
        Assert.Equal(ListingStatus.Sold, (await _db.Properties.SingleAsync()).Status);
    }

    private sealed class OptionsMonitorStub<T>(T value) : IOptionsMonitor<T>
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

    private sealed class FakeSource : IFeedSource, IFeedSession
    {
        private readonly Dictionary<string, (byte[] Data, DateTime Modified)> _files = new();
        private int _tick;
        public string Name => "Fake";
        public void Put(string name, string content) =>
            _files[name] = (System.Text.Encoding.UTF8.GetBytes(content), DateTime.UtcNow.AddDays(-1).AddMinutes(++_tick));
        public Task<IFeedSession> OpenAsync(CancellationToken ct) => Task.FromResult<IFeedSession>(this);
        public Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FeedFileInfo>>(_files.Select(f => new FeedFileInfo(f.Key, f.Key, "", f.Value.Data.Length, f.Value.Modified)).ToList());
        public Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct) => Task.FromResult(_files[file.Path].Data);
        public Task DeleteAsync(FeedFileInfo file, CancellationToken ct) => throw new InvalidOperationException("Sync must be read-only by default");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
