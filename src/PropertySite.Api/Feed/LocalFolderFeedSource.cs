using Microsoft.Extensions.Options;
using PropertySite.Api.Options;

namespace PropertySite.Api.Feed;

public class LocalFolderFeedSource(IOptionsMonitor<FeedOptions> options, IHostEnvironment env) : IFeedSource
{
    public string Name => "Local folder";

    public Task<IFeedSession> OpenAsync(CancellationToken ct)
    {
        var cfg = options.CurrentValue.Local;
        var root = Path.GetFullPath(Path.IsPathRooted(cfg.Path) ? cfg.Path : Path.Combine(env.ContentRootPath, cfg.Path));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Local feed folder not found: {root}");
        return Task.FromResult<IFeedSession>(new Session(root, cfg.Recursive));
    }

    private sealed class Session(string root, bool recursive) : IFeedSession
    {
        public Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct)
        {
            var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            IReadOnlyList<FeedFileInfo> list = Directory.EnumerateFiles(root, "*", opt)
                .Select(p => new FileInfo(p))
                .Select(f => new FeedFileInfo(f.FullName, f.Name, f.DirectoryName ?? root, f.Length, f.LastWriteTimeUtc))
                .ToList();
            return Task.FromResult(list);
        }

        public Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct) => File.ReadAllBytesAsync(file.Path, ct);

        public Task DeleteAsync(FeedFileInfo file, CancellationToken ct)
        {
            File.Delete(file.Path);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
