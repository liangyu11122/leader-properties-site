using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PropertySite.Tests;

/// <summary>
/// A small but real SMTP server on a loopback socket (EHLO, STARTTLS or implicit TLS, AUTH PLAIN/LOGIN, MAIL/RCPT/DATA) so the
/// MailKit sending path is exercised end to end. It only records what it receives.
/// </summary>
public sealed class FakeSmtpServer : IDisposable
{
    public sealed record Received(string From, List<string> To, string Raw, string? User, string? Password, bool Encrypted);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _cert;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly string _user;
    private readonly string _password;
    private readonly bool _advertiseStartTls;
    private readonly bool _implicitTls;
    private readonly List<Received> _messages = [];
    private readonly List<string> _transcript = [];

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public IReadOnlyList<Received> Messages { get { lock (_messages) return [.. _messages]; } }
    /// <summary>Everything the client sent (commands only; the message body is not included).</summary>
    public IReadOnlyList<string> Commands { get { lock (_transcript) return [.. _transcript]; } }

    public FakeSmtpServer(string user, string password, bool startTls = false, bool implicitTls = false)
    {
        _user = user;
        _password = password;
        _advertiseStartTls = startTls;
        _implicitTls = implicitTls;
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var self = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _cert = X509CertificateLoader.LoadPkcs12(self.Export(X509ContentType.Pfx), null);
        _listener.Start();
        _loop = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(() => Serve(client));
        }
    }

    private static async Task<string?> ReadLine(Stream s)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            if (await s.ReadAsync(one) == 0) return sb.Length == 0 ? null : sb.ToString();
            if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)one[0]);
        }
    }

    private static async Task Write(Stream s, string line)
    {
        await s.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"));
        await s.FlushAsync();
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                var encrypted = false;
                if (_implicitTls)
                {
                    var tls = new SslStream(stream);
                    await tls.AuthenticateAsServerAsync(_cert);
                    stream = tls; encrypted = true;
                }
                await Write(stream, "220 localhost fake-smtp ready");
                string? user = null, pass = null, from = null;
                var to = new List<string>();
                var authed = false;
                while (await ReadLine(stream) is { } line)
                {
                    var upper = line.ToUpperInvariant();
                    var isAuth = upper.StartsWith("AUTH ");
                    lock (_transcript) _transcript.Add(isAuth ? "AUTH ***" : line);
                    if (upper.StartsWith("EHLO") || upper.StartsWith("HELO"))
                    {
                        var lines = new List<string> { "localhost", "SIZE 20971520", "8BITMIME" };
                        if (_advertiseStartTls && !encrypted) lines.Add("STARTTLS");
                        if (encrypted || !_advertiseStartTls) lines.Add("AUTH PLAIN LOGIN");
                        for (var i = 0; i < lines.Count; i++) await Write(stream, (i == lines.Count - 1 ? "250 " : "250-") + lines[i]);
                    }
                    else if (upper == "STARTTLS" && _advertiseStartTls && !encrypted)
                    {
                        await Write(stream, "220 Ready to start TLS");
                        var tls = new SslStream(stream);
                        await tls.AuthenticateAsServerAsync(_cert);
                        stream = tls; encrypted = true;
                    }
                    else if (isAuth)
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts[1].Equals("PLAIN", StringComparison.OrdinalIgnoreCase))
                        {
                            var b64 = parts.Length > 2 ? parts[2] : await Challenge(stream, "");
                            var f = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split('\0');
                            user = f[^2]; pass = f[^1];
                        }
                        else
                        {
                            user = Encoding.UTF8.GetString(Convert.FromBase64String(await Challenge(stream, "VXNlcm5hbWU6")));
                            pass = Encoding.UTF8.GetString(Convert.FromBase64String(await Challenge(stream, "UGFzc3dvcmQ6")));
                        }
                        authed = user == _user && pass == _password;
                        await Write(stream, authed ? "235 2.7.0 Authentication successful" : "535 5.7.8 Authentication credentials invalid");
                    }
                    else if (upper.StartsWith("MAIL FROM:"))
                    {
                        if (!authed) { await Write(stream, "530 5.7.0 Authentication required"); continue; }
                        from = line[10..].Trim(); to = [];
                        await Write(stream, "250 2.1.0 OK");
                    }
                    else if (upper.StartsWith("RCPT TO:")) { to.Add(line[8..].Trim().Split(' ')[0].Trim('<', '>')); await Write(stream, "250 2.1.5 OK"); }
                    else if (upper == "DATA")
                    {
                        await Write(stream, "354 End data with <CR><LF>.<CR><LF>");
                        var body = new StringBuilder();
                        while (await ReadLine(stream) is { } l && l != ".") body.Append(l.StartsWith("..") ? l[1..] : l).Append("\r\n");
                        lock (_messages) _messages.Add(new Received(from ?? "", to, body.ToString(), user, pass, encrypted));
                        await Write(stream, "250 2.0.0 OK queued as FAKE123");
                    }
                    else if (upper == "RSET" || upper == "NOOP") await Write(stream, "250 OK");
                    else if (upper == "QUIT") { await Write(stream, "221 2.0.0 Bye"); break; }
                    else await Write(stream, "502 5.5.2 Command not recognised");
                }
            }
            catch { /* the client hung up or failed the handshake: nothing to record */ }
        }
    }

    private static async Task<string> Challenge(Stream s, string prompt)
    {
        await Write(s, "334 " + prompt);
        return await ReadLine(s) ?? "";
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _listener.Stop();
        try { _loop.Wait(1000); } catch { /* shutting down */ }
        _cert.Dispose();
        _stop.Dispose();
    }
}
