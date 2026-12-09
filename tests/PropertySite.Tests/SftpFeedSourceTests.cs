using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace PropertySite.Tests;

/// <summary>State of a pretend SFTP server. Paths are absolute and case-sensitive, like a Linux host.</summary>
public sealed class FakeSftpServer
{
    public const string Home = "/home/ftpuser";
    public sealed record Node(bool IsDirectory, byte[] Data, DateTime Modified);

    public Dictionary<string, Node> Nodes { get; } = new();
    public List<string> Calls { get; } = [];
    public List<string> Mutations { get; } = [];
    public int ClientsCreated { get; set; }
    public int Connects { get; set; }
    public bool ConnectFails { get; set; }
    public bool Connected { get; set; }

    public void AddFile(string path, string content, DateTime? modified = null)
    {
        for (var dir = Path.GetDirectoryName(path)!.Replace('\\', '/'); dir.Length > 0; dir = Path.GetDirectoryName(dir)?.Replace('\\', '/') ?? "")
            Nodes.TryAdd(dir, new Node(true, [], DateTime.UtcNow));
        Nodes.TryAdd("/", new Node(true, [], DateTime.UtcNow));
        Nodes[path] = new Node(false, System.Text.Encoding.UTF8.GetBytes(content), modified ?? DateTime.UtcNow.AddHours(-1));
    }

    public string Resolve(string path)
    {
        if (path == "." || path.Length == 0) return Home;
        var abs = path.StartsWith('/') ? path : Home + "/" + path;
        return abs.Length > 1 ? abs.TrimEnd('/') : abs;
    }

    public ISftpClient CreateClient()
    {
        ClientsCreated++;
        var proxy = DispatchProxy.Create<ISftpClient, FakeSftpClient>();
        ((FakeSftpClient)(object)proxy).Server = this;
        return proxy;
    }
}

/// <summary>
/// Strict fake: only the read operations the feed source needs are implemented. Anything else (upload, delete, rename, mkdir...)
/// is recorded in Mutations and throws, so a test fails loudly if the app ever tries to change the remote server.
/// </summary>
public class FakeSftpClient : DispatchProxy
{
    public FakeSftpServer Server { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var s = Server;
        var name = targetMethod!.Name;
        s.Calls.Add(name);
        switch (name)
        {
            case "Connect":
                s.Connects++;
                if (s.ConnectFails) throw new Renci.SshNet.Common.SshConnectionException("Connection refused");
                s.Connected = true; return null;
            case "Disconnect": s.Connected = false; return null;
            case "Dispose": s.Connected = false; return null; // the real client disconnects on dispose
            case "get_IsConnected": return s.Connected;
            case "get_WorkingDirectory": return FakeSftpServer.Home;
            case "Exists": return s.Nodes.ContainsKey(s.Resolve((string)args![0]!));
            case "ListDirectory":
            {
                var dir = s.Resolve((string)args![0]!);
                if (!s.Nodes.TryGetValue(dir, out var d) || !d.IsDirectory) throw new Renci.SshNet.Common.SftpPathNotFoundException(dir);
                var prefix = dir == "/" ? "/" : dir + "/";
                return s.Nodes.Where(n => n.Key.StartsWith(prefix, StringComparison.Ordinal) && n.Key.Length > prefix.Length && !n.Key[prefix.Length..].Contains('/'))
                    .Select(n => FakeSftpFile.Create(n.Key, n.Value)).ToList();
            }
            case "DownloadFile":
            {
                var path = s.Resolve((string)args![0]!);
                if (!s.Nodes.TryGetValue(path, out var f) || f.IsDirectory) throw new Renci.SshNet.Common.SftpPathNotFoundException(path);
                ((Stream)args[1]!).Write(f.Data);
                return null;
            }
            default:
                s.Mutations.Add(name);
                throw new InvalidOperationException($"Unexpected SFTP operation '{name}' - the feed source must be read-only.");
        }
    }
}

public class FakeSftpFile : DispatchProxy
{
    public string FullName { get; set; } = "";
    public FakeSftpServer.Node Node { get; set; } = null!;

    public static ISftpFile Create(string path, FakeSftpServer.Node node)
    {
        var proxy = DispatchProxy.Create<ISftpFile, FakeSftpFile>();
        var f = (FakeSftpFile)(object)proxy;
        f.FullName = path; f.Node = node;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
    {
        "get_Name" => FullName[(FullName.LastIndexOf('/') + 1)..],
        "get_FullName" => FullName,
        "get_IsDirectory" => Node.IsDirectory,
        "get_IsRegularFile" => !Node.IsDirectory,
        "get_Length" => (long)Node.Data.Length,
        "get_LastWriteTimeUtc" => Node.Modified,
        _ => throw new NotSupportedException(targetMethod.Name)
    };
}

public class SftpFeedSourceTests : IAsyncLifetime
{
    private readonly FakeSftpServer _server = new();
    private readonly MutableOptions<FeedOptions> _options = new(new FeedOptions
    {
        Source = "Sftp",
        Sftp = new SftpOptions { Host = "sftp.test", Username = "user", Password = "not-a-real-password", RemotePath = "/www/in" }
    });
    private SyncHarness _harness = null!;
    private SftpFeedSource _source = null!;

    public Task InitializeAsync()
    {
        _source = new SftpFeedSource(_options, NullLogger<SftpFeedSource>.Instance, _ => _server.CreateClient());
        _harness = new SyncHarness(_source);
        _harness.Feed.Value = _options.Value;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Theory]
    [InlineData("/www/in")]      // as written in the Agentbox hand-over
    [InlineData("www/In")]       // what the server really has: relative to the login dir and case-sensitive
    [InlineData("/home/ftpuser/www/In")]
    public async Task Remote_path_is_found_whatever_its_form_or_case(string configured)
    {
        _server.AddFile("/home/ftpuser/www/In/a.xml", Reaxml.List(Reaxml.Listing("L1")));
        _options.Value.Sftp.RemotePath = configured;

        await using var session = await _source.OpenAsync(default);
        var files = await session.ListAsync(default);

        Assert.Equal(["a.xml"], files.Select(f => f.Name));
        Assert.Equal("/home/ftpuser/www/In/a.xml", files[0].Path);
        Assert.Equal(Reaxml.List(Reaxml.Listing("L1")), System.Text.Encoding.UTF8.GetString(await session.ReadAsync(files[0], default)));
    }

    [Fact]
    public async Task Missing_remote_directory_gives_a_clear_error()
    {
        _server.AddFile("/home/ftpuser/other/a.xml", "x");
        var ex = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _source.OpenAsync(default));
        Assert.Contains("/www/in", ex.Message);
        Assert.False(_server.Connected, "the connection must be closed after a failed open");
    }

    [Fact]
    public async Task Subfolders_are_only_walked_when_recursive_is_enabled()
    {
        _server.AddFile("/home/ftpuser/www/In/top.xml", "x");
        _server.AddFile("/home/ftpuser/www/In/sub/deep.xml", "x");

        await using (var flat = await _source.OpenAsync(default))
            Assert.Equal(["top.xml"], (await flat.ListAsync(default)).Select(f => f.Name));

        _options.Value.Sftp.Recursive = true;
        await using var deep = await _source.OpenAsync(default);
        Assert.Equal(["deep.xml", "top.xml"], (await deep.ListAsync(default)).Select(f => f.Name).OrderBy(x => x));
    }

    [Fact]
    public async Task Missing_credentials_fail_before_any_connection()
    {
        _options.Value.Sftp.Password = "";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _source.OpenAsync(default));
        Assert.Equal(0, _server.ClientsCreated);
    }

    [Fact]
    public async Task A_full_sync_never_modifies_the_remote_server()
    {
        _server.AddFile("/home/ftpuser/www/In/a.xml", Reaxml.List(Reaxml.Listing("L1"), Reaxml.Listing("L2", "Croydon")));
        _server.AddFile("/home/ftpuser/www/In/a.jpg", "not really a jpeg");
        var before = _server.Nodes.ToDictionary(n => n.Key, n => n.Value);

        var run = await _harness.RunAsync();

        Assert.True(run.Success, run.Message);
        Assert.Equal(2, await _harness.QueryAsync(db => db.Properties.CountAsync()));
        Assert.Empty(_server.Mutations);
        Assert.Equal(before.Keys.OrderBy(x => x), _server.Nodes.Keys.OrderBy(x => x));
        Assert.All(before, kv => Assert.Same(kv.Value, _server.Nodes[kv.Key]));
        Assert.False(_server.Connected, "the session must be disconnected after the run");
    }

    [Fact]
    public async Task Delete_is_refused_unless_explicitly_enabled()
    {
        _server.AddFile("/home/ftpuser/www/In/a.xml", "x");
        await using var session = await _source.OpenAsync(default);
        var file = (await session.ListAsync(default)).Single();

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAsync(file, default));
        Assert.Empty(_server.Mutations);
        Assert.True(_server.Nodes.ContainsKey("/home/ftpuser/www/In/a.xml"));
    }

    [Fact]
    public async Task Connection_failure_is_recorded_and_the_next_run_recovers()
    {
        _server.AddFile("/home/ftpuser/www/In/a.xml", Reaxml.List(Reaxml.Listing("L1")));
        _server.ConnectFails = true;

        var failed = await _harness.RunAsync("schedule");
        Assert.False(failed.Success);
        Assert.Contains("refused", failed.Message);
        Assert.Equal(0, await _harness.QueryAsync(db => db.Properties.CountAsync()));
        var stored = await _harness.QueryAsync(db => db.SyncRuns.SingleAsync());
        Assert.False(stored.Success);
        Assert.NotNull(stored.FinishedUtc);

        _server.ConnectFails = false;
        var ok = await _harness.RunAsync("schedule");
        Assert.True(ok.Success, ok.Message);
        Assert.Equal(1, await _harness.QueryAsync(db => db.Properties.CountAsync()));
        Assert.Equal(2, await _harness.QueryAsync(db => db.SyncRuns.CountAsync()));
    }

    [Fact]
    public async Task Files_still_being_uploaded_are_left_for_the_next_run()
    {
        _harness.Sync.Value.MinFileAgeSeconds = 30;
        var xml = Reaxml.List(Reaxml.Listing("L1"));
        _server.AddFile("/home/ftpuser/www/In/old.xml", Reaxml.List(Reaxml.Listing("OLD")), DateTime.UtcNow.AddHours(-1));
        _server.AddFile("/home/ftpuser/www/In/young.xml", xml, DateTime.UtcNow.AddSeconds(-5));

        var first = await _harness.RunAsync();
        Assert.Equal((1, 1), (first.FilesProcessed, first.FilesTooNew));
        Assert.Equal(["OLD"], await _harness.QueryAsync(db => db.Properties.Select(p => p.ExternalId).ToListAsync()));

        _server.AddFile("/home/ftpuser/www/In/young.xml", xml, DateTime.UtcNow.AddMinutes(-2));
        var second = await _harness.RunAsync();
        Assert.Equal((1, 0), (second.FilesProcessed, second.FilesTooNew));
        Assert.Equal(2, await _harness.QueryAsync(db => db.Properties.CountAsync()));
    }

    [Fact]
    public async Task A_burst_of_one_listing_files_is_one_connection_and_one_directory_listing()
    {
        for (var i = 1; i <= 60; i++)
            _server.AddFile($"/home/ftpuser/www/In/LP-2318_2026-12-09-12-00-{i:D2}.xml", Reaxml.List(Reaxml.Listing($"B{i:D3}")));

        var run = await _harness.RunAsync();

        Assert.True(run.Success, run.Message);
        Assert.Equal(60, run.FilesProcessed);
        Assert.Equal(1, _server.Connects);                                   // OVH throttles SSH bursts: never one login per file
        Assert.Equal(60, _server.Calls.Count(c => c == "DownloadFile"));
        Assert.Equal(60, await _harness.QueryAsync(db => db.Properties.CountAsync()));
        Assert.Empty(_server.Mutations);
    }

    [Fact]
    public async Task Unchanged_remote_files_are_not_downloaded_again()
    {
        _server.AddFile("/home/ftpuser/www/In/a.xml", Reaxml.List(Reaxml.Listing("L1")));
        await _harness.RunAsync();
        _server.Calls.Clear();

        var again = await _harness.RunAsync();

        Assert.Equal(0, again.FilesProcessed);
        Assert.DoesNotContain("DownloadFile", _server.Calls);
    }
}
