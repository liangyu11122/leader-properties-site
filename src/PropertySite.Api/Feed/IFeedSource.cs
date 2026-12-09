namespace PropertySite.Api.Feed;

public record FeedFileInfo(string Path, string Name, string Directory, long Size, DateTime ModifiedUtc);

/// <summary>Where feed files come from (SFTP in production, a local folder for demo/dev).</summary>
public interface IFeedSource
{
    string Name { get; }
    Task<IFeedSession> OpenAsync(CancellationToken ct);
}

/// <summary>One connection/session used for a single sync run.</summary>
public interface IFeedSession : IAsyncDisposable
{
    Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct);
    Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct);
    Task DeleteAsync(FeedFileInfo file, CancellationToken ct);
}
