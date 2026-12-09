using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Mail;

/// <summary>Delivers a composed message. <see cref="Name"/> matches Mail:Mode.</summary>
public interface IEmailSender
{
    string Name { get; }
    /// <summary>Returns a short detail string (file name or server response). Throws on failure.</summary>
    Task<string> SendAsync(MimeMessage message, CancellationToken ct);
}

/// <summary>Writes the real MIME message (with attachments) to App_Data/outbox/sent as an .eml file. Nothing leaves the machine.</summary>
public class PickupEmailSender(OutboxPaths paths) : IEmailSender
{
    public string Name => "Pickup";

    public async Task<string> SendAsync(MimeMessage message, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.Sent);
        var file = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] + ".eml";
        await using var fs = File.Create(Path.Combine(paths.Sent, file));
        await message.WriteToAsync(fs, ct);
        return file;
    }
}

public class SmtpEmailSender(IOptionsMonitor<MailOptions> options, ILogger<SmtpEmailSender> log) : IEmailSender
{
    public string Name => "Smtp";

    /// <summary>Hook for tests (for example to trust a throw-away certificate). Production uses MailKit's normal certificate validation.</summary>
    protected virtual void Configure(SmtpClient client) { }

    public async Task<string> SendAsync(MimeMessage message, CancellationToken ct)
    {
        var o = options.CurrentValue.Smtp;
        if (!o.IsConfigured) throw new InvalidOperationException("SMTP is not configured (Mail:Smtp:Host/Username/Password).");
        var secure = o.Security.ToLowerInvariant() switch
        {
            "ssl" or "sslonconnect" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls
        };
        using var client = new SmtpClient { Timeout = Math.Max(5, o.TimeoutSeconds) * 1000 };
        Configure(client);
        await client.ConnectAsync(o.Host, o.Port, secure, ct);
        await client.AuthenticateAsync(o.Username, o.Password, ct);
        var response = await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
        log.LogInformation("SMTP message accepted by {Host}", o.Host);
        return response;
    }
}

/// <summary>Resolves the outbox folders. They live outside the public /media folder.</summary>
public class OutboxPaths
{
    public string Root { get; }
    public string Attachments => Path.Combine(Root, "attachments");
    public string Sent => Path.Combine(Root, "sent");

    public OutboxPaths(IOptions<MailOptions> options, IHostEnvironment env, DataPaths data)
    {
        var p = options.Value.OutboxPath;
        Root = string.IsNullOrWhiteSpace(p) ? Path.Combine(data.Root, "outbox") : Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(env.ContentRootPath, p));
        Directory.CreateDirectory(Attachments);
        Directory.CreateDirectory(Sent);
    }
}
