using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using PropertySite.Api.Parsing;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;

namespace PropertySite.Tests;

/// <summary>Options monitor whose value tests can swap at any time.</summary>
public sealed class MutableOptions<T>(T value) : IOptionsMonitor<T>
{
    public T Value { get; set; } = value;
    public T CurrentValue => Value;
    public T Get(string? name) => Value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

public sealed class TestEnv : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "Test";
    public string ContentRootPath { get; set; } = Path.GetTempPath();
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
}

/// <summary>
/// The real sync pipeline (parsers, DB, image store) on an in-memory SQLite DB and a temp folder, fed by any IFeedSource.
/// Sync options default to "no waiting": young-file protection off, no remote image downloads.
/// </summary>
public sealed class SyncHarness : IAsyncDisposable
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-harness-" + Guid.NewGuid().ToString("N"));
    public MutableOptions<SyncOptions> Sync { get; } = new(new SyncOptions { MinFileAgeSeconds = 0, DownloadRemoteImages = false, InitialDelaySeconds = 3, IntervalMinutes = 5 });
    public MutableOptions<FeedOptions> Feed { get; } = new(new FeedOptions());
    public ServiceProvider Services { get; }
    public string DataDir => _dir;
    public List<string> LogLines { get; } = [];

    private sealed class LinesProvider(List<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Lines(lines);
        public void Dispose() { }
        private sealed class Lines(List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            { lock (lines) lines.Add($"{logLevel}: {formatter(state, exception)} {exception}"); }
        }
    }

    public SyncHarness(IFeedSource source)
    {
        _conn.Open();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new LinesProvider(LogLines)));
        services.AddSingleton(source);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddSingleton<IOptionsMonitor<SyncOptions>>(Sync);
        services.AddSingleton<IOptionsMonitor<FeedOptions>>(Feed);
        services.AddSingleton(sp => new DataPaths(Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataPath = _dir }), new TestEnv()));
        services.AddSingleton(sp => new ImageStore(sp.GetRequiredService<DataPaths>(), Sync, null!, NullLogger<ImageStore>.Instance));
        services.AddSingleton<IFeedParser, ReaxmlFeedParser>();
        services.AddSingleton<IFeedParser, JsonFeedParser>();
        services.AddSingleton<IFeedParser, CsvFeedParser>();
        services.AddScoped<FeedSyncService>();
        Services = services.BuildServiceProvider();
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    /// <summary>Runs one sync in a fresh scope and returns the stored run plus a DB snapshot reader.</summary>
    public async Task<PropertySite.Api.Domain.SyncRun> RunAsync(string trigger = "test")
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FeedSyncService>().RunAsync(trigger, default);
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await _conn.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }
}

/// <summary>In-memory feed source: files can be added/changed between runs, opening can be made to fail or block.</summary>
public sealed class MemoryFeedSource : IFeedSource, IFeedSession
{
    private readonly Dictionary<string, (byte[] Data, DateTime Modified)> _files = new();
    public string Name => "Memory";
    public int Opens { get; private set; }
    public Exception? FailOpen { get; set; }
    public Task? BlockOpenUntil { get; set; }

    public void Put(string name, string content, DateTime? modified = null) =>
        PutBytes(name, System.Text.Encoding.UTF8.GetBytes(content), modified);

    public void PutBytes(string name, byte[] data, DateTime? modified = null) =>
        _files[name] = (data, modified ?? DateTime.UtcNow.AddHours(-1));

    public async Task<IFeedSession> OpenAsync(CancellationToken ct)
    {
        Opens++;
        if (BlockOpenUntil != null) await BlockOpenUntil;
        if (FailOpen != null) throw FailOpen;
        return this;
    }

    public Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FeedFileInfo>>(_files.Select(f => new FeedFileInfo(f.Key, f.Key, "", f.Value.Data.Length, f.Value.Modified)).ToList());
    public Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct) => Task.FromResult(_files[file.Path].Data);
    public Task DeleteAsync(FeedFileInfo file, CancellationToken ct) => throw new InvalidOperationException("Sync must be read-only by default");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Collects log lines so a failing test can show what the service logged.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Add($"{logLevel}: {formatter(state, exception)} {exception}");
}

public static class Reaxml
{
    /// <summary>A minimal valid REAXML residential listing.</summary>
    public static string Listing(string id, string suburb = "Burwood", string price = "900000", string status = "current") => $"""
        <residential modTime="2026-12-01-09:00:00" status="{status}"><uniqueID>{id}</uniqueID><price display="yes">{price}</price>
        <address display="yes"><streetNumber>1</streetNumber><street>Test Street</street><suburb>{suburb}</suburb><state>NSW</state><postcode>2134</postcode></address>
        <category name="House"/></residential>
        """;

    public static string List(params string[] listings) => "<propertyList>" + string.Join("", listings) + "</propertyList>";
}
