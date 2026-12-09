using System.Net.Sockets;
using Microsoft.Extensions.Options;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;
using Renci.SshNet;

namespace PropertySite.Api.Feed;

/// <summary>Chooses the local-folder or the SFTP source on every call, so a change of source in Settings applies without a restart.</summary>
public class ConfiguredFeedSource(IOptionsMonitor<FeedOptions> options, LocalFolderFeedSource local, SftpFeedSource sftp) : IFeedSource
{
    private IFeedSource Current => options.CurrentValue.Source.Equals("Sftp", StringComparison.OrdinalIgnoreCase) ? sftp : local;
    public string Name => Current.Name;
    public Task<IFeedSession> OpenAsync(CancellationToken ct) => Current.OpenAsync(ct);
}

public sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

/// <summary>Short, actionable messages for feed connection failures. Never contains the password.</summary>
public static class FeedErrors
{
    public static string Describe(Exception ex, string? host, int port, string? secret)
    {
        var inner = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
        var text = inner switch
        {
            Renci.SshNet.Common.SshAuthenticationException => "The server refused the username or password.",
            Renci.SshNet.Common.SshOperationTimeoutException or TimeoutException or OperationCanceledException => $"The server {host}:{port} did not answer in time.",
            Renci.SshNet.Common.SshConnectionException c => $"Could not connect to {host}:{port}. {c.Message}",
            SocketException s => $"Could not reach {host}:{port}. {s.Message}",
            Renci.SshNet.Common.SftpPermissionDeniedException => "The server denied access to that folder.",
            Renci.SshNet.Common.SftpPathNotFoundException => inner.Message,
            DirectoryNotFoundException => inner.Message,
            InvalidOperationException i => i.Message,
            _ => $"Unexpected {inner.GetType().Name}: {inner.Message}"
        };
        return MailErrors.Redact(text, secret);
    }
}
