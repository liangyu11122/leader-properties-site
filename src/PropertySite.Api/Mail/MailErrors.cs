using System.Net.Sockets;
using System.Text;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace PropertySite.Api.Mail;

/// <summary>Turns a mail failure into a short message an administrator can act on, without ever echoing a secret.</summary>
public static class MailErrors
{
    public static string Describe(Exception ex, string? host, int port, string? secret)
    {
        var inner = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
        var text = inner switch
        {
            AuthenticationException a => "The server did not accept the username and password. " + a.Message,
            SslHandshakeException s => $"The secure connection failed. Check the security setting and port (587 usually uses STARTTLS, 465 uses SSL). {s.Message}",
            SocketException s => $"Could not connect to {host}:{port}. {s.Message}",
            OperationCanceledException or TimeoutException => $"The server {host}:{port} did not answer in time.",
            ServiceNotConnectedException or ServiceNotAuthenticatedException => inner.Message,
            SmtpCommandException c => $"The server refused the message ({(int)c.StatusCode}). {c.Message}",
            SmtpProtocolException p => "The server sent something unexpected. " + p.Message,
            IOException io => $"The connection to {host}:{port} was lost. {io.Message}",
            _ => inner.Message
        };
        return Redact(text, secret);
    }

    /// <summary>Removes control characters and the secret itself, and keeps the result short.</summary>
    public static string Redact(string text, string? secret)
    {
        if (!string.IsNullOrEmpty(secret) && secret.Length >= 3) text = text.Replace(secret, "***", StringComparison.Ordinal);
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(char.IsControl(c) ? ' ' : c);
        var clean = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= 300 ? clean : clean[..300] + "...";
    }
}
