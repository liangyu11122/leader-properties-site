using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace PropertySite.Api.Feed;

/// <summary>Read-only SFTP feed source (SSH.NET). Only deletes remote files when DeleteRemoteAfterProcessing is explicitly enabled.</summary>
public class SftpFeedSource : IFeedSource
{
    private readonly IOptionsMonitor<FeedOptions> options;
    private readonly ILogger<SftpFeedSource> log;
    private readonly Func<Renci.SshNet.ConnectionInfo, ISftpClient> clientFactory;

    public SftpFeedSource(IOptionsMonitor<FeedOptions> options, ILogger<SftpFeedSource> log)
        : this(options, log, info => new SftpClient(info)) { }

    /// <summary>The client factory exists so tests can substitute a fake server.</summary>
    public SftpFeedSource(IOptionsMonitor<FeedOptions> options, ILogger<SftpFeedSource> log, Func<Renci.SshNet.ConnectionInfo, ISftpClient> clientFactory)
    {
        this.options = options; this.log = log; this.clientFactory = clientFactory;
    }

    public string Name => "SFTP";

    public async Task<IFeedSession> OpenAsync(CancellationToken ct)
    {
        var cfg = options.CurrentValue.Sftp;
        if (string.IsNullOrWhiteSpace(cfg.Host) || string.IsNullOrWhiteSpace(cfg.Username))
            throw new InvalidOperationException("Feed:Sftp:Host / Username are not configured.");

        var auth = new List<AuthenticationMethod>();
        if (!string.IsNullOrEmpty(cfg.PrivateKeyPath))
            auth.Add(new PrivateKeyAuthenticationMethod(cfg.Username, new PrivateKeyFile(cfg.PrivateKeyPath, string.IsNullOrEmpty(cfg.Password) ? null : cfg.Password)));
        if (!string.IsNullOrEmpty(cfg.Password) && string.IsNullOrEmpty(cfg.PrivateKeyPath))
            auth.Add(new PasswordAuthenticationMethod(cfg.Username, cfg.Password));
        if (auth.Count == 0)
            throw new InvalidOperationException("No SFTP credentials configured. Set Feed:Sftp:Password via user-secrets or the Feed__Sftp__Password environment variable.");

        var info = new Renci.SshNet.ConnectionInfo(cfg.Host, cfg.Port, cfg.Username, auth.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(cfg.TimeoutSeconds)
        };
        var client = clientFactory(info);
        await Task.Run(client.Connect, ct);
        try
        {
            var path = ResolvePath(client, cfg.RemotePath);
            log.LogDebug("SFTP connected, feed directory resolved to {Path}", path);
            return new Session(client, path, cfg);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>The configured path may be absolute or relative to the login dir and may differ in case (e.g. /www/in vs www/In).</summary>
    internal static string ResolvePath(ISftpClient client, string configured)
    {
        var candidates = new List<string> { configured };
        if (configured.StartsWith('/')) candidates.Add(configured.TrimStart('/'));
        foreach (var c in candidates)
        {
            try { if (client.Exists(c)) return c; } catch (Renci.SshNet.Common.SftpPermissionDeniedException) { }
        }
        foreach (var c in candidates)
        {
            var current = c.StartsWith('/') ? "/" : ".";
            var ok = true;
            foreach (var seg in c.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                ISftpFile? match;
                try
                {
                    match = client.ListDirectory(current)
                        .FirstOrDefault(f => f.IsDirectory && string.Equals(f.Name, seg, StringComparison.OrdinalIgnoreCase));
                }
                catch (Renci.SshNet.Common.SftpPermissionDeniedException) { match = null; }
                if (match == null) { ok = false; break; }
                current = match.FullName;
            }
            if (ok) return current;
        }
        throw new DirectoryNotFoundException($"SFTP directory '{configured}' not found (login dir: {client.WorkingDirectory}).");
    }

    private sealed class Session(ISftpClient client, string root, SftpOptions cfg) : IFeedSession
    {
        public Task<IReadOnlyList<FeedFileInfo>> ListAsync(CancellationToken ct)
        {
            var result = new List<FeedFileInfo>();
            Walk(root, result, ct);
            return Task.FromResult<IReadOnlyList<FeedFileInfo>>(result);
        }

        private void Walk(string dir, List<FeedFileInfo> acc, CancellationToken ct)
        {
            foreach (var f in client.ListDirectory(dir))
            {
                ct.ThrowIfCancellationRequested();
                if (f.Name is "." or "..") continue;
                if (f.IsDirectory) { if (cfg.Recursive) Walk(f.FullName, acc, ct); continue; }
                if (!f.IsRegularFile) continue;
                acc.Add(new FeedFileInfo(f.FullName, f.Name, dir, f.Length, f.LastWriteTimeUtc));
            }
        }

        public Task<byte[]> ReadAsync(FeedFileInfo file, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            client.DownloadFile(file.Path, ms);
            return Task.FromResult(ms.ToArray());
        }

        public Task DeleteAsync(FeedFileInfo file, CancellationToken ct)
        {
            if (!cfg.DeleteRemoteAfterProcessing)
                throw new InvalidOperationException("Remote deletion is disabled (Feed:Sftp:DeleteRemoteAfterProcessing=false).");
            client.DeleteFile(file.Path);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (client.IsConnected) client.Disconnect();
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
