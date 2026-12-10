using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using PropertySite.Api.Data;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;

namespace PropertySite.Tests;

/// <summary>Settings > Email: the real MailKit path against a loopback SMTP server, authorization, secrecy and immediate effect.</summary>
public class MailSettingsTests : IDisposable
{
    private const string LegacyPassword = "correct horse battery";
    private const string AdminPassword = "Tr0ub4dor&three-ish";
    private const string SmtpUser = "mailer@example.test";
    private const string SmtpPassword = "s3cret-smtp-pass-XYZ";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-mail-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];
    private readonly CapturingLogs _logs = new();

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private FakeSmtpServer StartSmtp(bool startTls = false, bool implicitTls = false, string password = SmtpPassword)
    {
        var s = new FakeSmtpServer(SmtpUser, password, startTls, implicitTls);
        _disposables.Add(s);
        return s;
    }

    private WebApplicationFactory<Program> NewFactory(string? dataPath = null)
    {
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Storage:DataPath", dataPath ?? Path.Combine(_dir, Guid.NewGuid().ToString("N")));
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Admin:Password", LegacyPassword);
            b.UseSetting("Admin:ApiKey", "scheduler-key");
            b.UseSetting("Mail:Mode", "Pickup");
            b.UseSetting("Mail:OutboxPath", Path.Combine(_dir, "outbox"));
            b.UseSetting("Mail:PollSeconds", "2");
            b.ConfigureLogging(l => l.AddProvider(_logs));
        });
        _disposables.Add(f);
        return f;
    }

    private record Me(bool IsAuthenticated, string Role, string? Email, string CsrfToken);
    private record Created(JsonElement User, string TemporaryPassword);

    private static HttpRequestMessage Req(HttpMethod m, string url, string csrf, object? body = null)
    {
        var req = new HttpRequestMessage(m, url);
        if (csrf != "") req.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<Me> LoginAsync(HttpClient c, string user, string password)
    {
        var guest = (await c.GetFromJsonAsync<Me>("/api/auth/me", Json))!;
        var res = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/login", guest.CsrfToken, new { username = user, password }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<Me>(Json))!;
    }

    private static async Task<(HttpClient client, Me me)> StaffAsync(WebApplicationFactory<Program> f, string role, string email)
    {
        var legacy = f.CreateClient();
        var lme = await LoginAsync(legacy, "admin", LegacyPassword);
        var res = await legacy.SendAsync(Req(HttpMethod.Post, "/api/admin/users", lme.CsrfToken, new { displayName = role + " Person", email, role }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<Created>(Json))!;
        var c = f.CreateClient();
        var me = await LoginAsync(c, email, created.TemporaryPassword);
        var change = await c.SendAsync(Req(HttpMethod.Post, "/api/auth/change-password", me.CsrfToken,
            new { currentPassword = created.TemporaryPassword, newPassword = AdminPassword }));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        return (c, (await change.Content.ReadFromJsonAsync<Me>(Json))!);
    }

    private static object Settings(FakeSmtpServer smtp, string security = "None", string mode = "Smtp", string? password = SmtpPassword, string? redirect = null, bool enquirerCopy = false) => new
    {
        mode, host = "127.0.0.1", port = smtp.Port, security, username = SmtpUser, password,
        fromAddress = "noreply@example.test", fromName = "Example Agency", defaultTo = "reception@example.test",
        cc = "", redirectAllTo = redirect ?? "", sendApplicantConfirmation = true, sendEnquirerConfirmation = enquirerCopy
    };

    private sealed class Monitor(MailOptions o) : IOptionsMonitor<MailOptions>
    {
        public MailOptions CurrentValue => o;
        public MailOptions Get(string? name) => o;
        public IDisposable? OnChange(Action<MailOptions, string?> listener) => null;
    }

    private sealed class TrustingSender(IOptionsMonitor<MailOptions> o) : SmtpEmailSender(o, Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpEmailSender>.Instance)
    {
        protected override void Configure(MailKit.Net.Smtp.SmtpClient client) => client.ServerCertificateValidationCallback = (_, _, _, _) => true;
    }

    private static MimeMessage MessageWithAttachment(byte[] pdf)
    {
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress("Example Agency", "noreply@example.test"));
        msg.To.Add(MailboxAddress.Parse("reception@example.test"));
        msg.Subject = "New rental application";
        var body = new BodyBuilder { TextBody = "Application attached.", HtmlBody = "<p>Application attached.</p>" };
        body.Attachments.Add("application.pdf", pdf, ContentType.Parse("application/pdf"));
        msg.Body = body.ToMessageBody();
        return msg;
    }

    private static MailOptions SmtpOptionsFor(FakeSmtpServer s, string security, string password = SmtpPassword) => new()
    {
        Mode = "Smtp",
        Smtp = { Host = "127.0.0.1", Port = s.Port, Security = security, Username = SmtpUser, Password = password, TimeoutSeconds = 10 }
    };

    [Theory]
    [InlineData("StartTls")]
    [InlineData("SslOnConnect")]
    public async Task MailKit_delivers_over_a_real_socket_with_tls_auth_and_attachment(string security)
    {
        using var smtp = StartSmtp(startTls: security == "StartTls", implicitTls: security == "SslOnConnect");
        var pdf = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        var sender = new TrustingSender(new Monitor(SmtpOptionsFor(smtp, security)));

        var response = await sender.SendAsync(MessageWithAttachment(pdf), CancellationToken.None);

        Assert.Contains("FAKE123", response);
        var got = Assert.Single(smtp.Messages);
        Assert.True(got.Encrypted, "credentials and message must travel inside TLS");
        Assert.Equal(SmtpUser, got.User);
        Assert.Equal(SmtpPassword, got.Password);
        Assert.Contains("noreply@example.test", got.From);
        Assert.Equal(["reception@example.test"], got.To);
        var parsed = MimeMessage.Load(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(got.Raw)));
        Assert.Equal("New rental application", parsed.Subject);
        var part = Assert.Single(parsed.Attachments.OfType<MimePart>());
        Assert.Equal("application.pdf", part.FileName);
        using var ms = new MemoryStream();
        part.Content!.DecodeTo(ms);
        Assert.Equal(pdf, ms.ToArray());
    }

    [Fact]
    public async Task A_wrong_smtp_password_fails_with_an_actionable_message_that_hides_the_password()
    {
        using var smtp = StartSmtp(password: "the-real-password");
        const string wrong = "wrong-password-123";
        var sender = new TrustingSender(new Monitor(SmtpOptionsFor(smtp, "None", wrong)));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => sender.SendAsync(MessageWithAttachment([1, 2, 3]), CancellationToken.None));

        var text = MailErrors.Describe(ex, "127.0.0.1", smtp.Port, wrong);
        Assert.Contains("username and password", text);
        Assert.DoesNotContain(wrong, text);
        Assert.Empty(smtp.Messages);
        Assert.Equal("***", MailErrors.Redact("bad " + wrong, wrong)[4..]);
        Assert.True(MailErrors.Redact(new string('x', 1000), null).Length <= 303);
    }

    [Fact]
    public async Task Only_signed_in_administrators_can_use_the_email_settings()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, adminMe) = await StaffAsync(f, "Admin", "admin@example.test");
        var (agent, agentMe) = await StaffAsync(f, "Agent", "agent@example.test");
        var guest = f.CreateClient();
        var guestMe = (await guest.GetFromJsonAsync<Me>("/api/auth/me", Json))!;
        var machine = f.CreateClient();
        machine.DefaultRequestHeaders.Add("X-Admin-Key", "scheduler-key");

        async Task<HttpStatusCode> Call(HttpClient c, string csrf, HttpMethod m, string url, object? body = null) => (await c.SendAsync(Req(m, url, csrf, body))).StatusCode;
        var cases = new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, "/api/admin/settings/mail", null),
            (HttpMethod.Put, "/api/admin/settings/mail", Settings(smtp)),
            (HttpMethod.Post, "/api/admin/settings/mail/test", new { to = "someone@example.test" }),
        };
        foreach (var (m, url, body) in cases)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Call(guest, guestMe.CsrfToken, m, url, body));
            Assert.Equal(HttpStatusCode.Forbidden, await Call(agent, agentMe.CsrfToken, m, url, body));
            Assert.True(await Call(machine, "", m, url, body) is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"X-Admin-Key must not open {url}");
        }
        Assert.Equal(HttpStatusCode.OK, await Call(admin, adminMe.CsrfToken, HttpMethod.Get, "/api/admin/settings/mail"));
        // Writing without the CSRF header is refused even for an administrator.
        Assert.NotEqual(HttpStatusCode.OK, await Call(admin, "", HttpMethod.Put, "/api/admin/settings/mail", Settings(smtp)));
    }

    [Fact]
    public async Task Saved_settings_apply_to_the_next_email_at_once_and_secrets_never_leak()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");

        var before = await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/mail");
        Assert.Equal("Pickup", before.GetProperty("mode").GetString());
        Assert.Equal("configuration", before.GetProperty("source").GetString());
        Assert.Equal("admin@example.test", before.GetProperty("testRecipient").GetString());

        var save = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)));
        var saved = await save.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Contains("\"passwordSet\":true", saved);
        Assert.Equal(SmtpUser, JsonDocument.Parse(saved).RootElement.GetProperty("username").GetString());

        // The very next consumers see it, without a restart.
        Assert.Equal("Smtp", f.Services.GetRequiredService<IOptionsMonitor<MailOptions>>().CurrentValue.Mode);

        // "Send test email" with no recipient goes to the signed-in administrator over the real SMTP path.
        var test = await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/mail/test", me.CsrfToken, new { }));
        var testBody = await test.Content.ReadAsStringAsync();
        Assert.True(JsonDocument.Parse(testBody).RootElement.GetProperty("ok").GetBoolean(), testBody);
        var got = Assert.Single(smtp.Messages);
        Assert.Equal(["admin@example.test"], got.To);
        Assert.Equal(SmtpPassword, got.Password);

        // Nothing an API returns, the audit trail or the logs ever contains the password or its ciphertext.
        var again = await admin.GetStringAsync("/api/admin/settings/mail");
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cipher = (await db.AppSettings.AsNoTracking().SingleAsync(s => s.Key == "mail")).Value;
        Assert.DoesNotContain(SmtpPassword, cipher);
        var cipherText = System.Text.Json.JsonDocument.Parse(cipher).RootElement.GetProperty("passwordProtected").GetString()!;
        var audit = string.Join('\n', (await db.AuditEntries.AsNoTracking().ToListAsync()).Select(a => a.Detail));
        var everything = string.Join('\n', saved, testBody, again, audit, string.Join('\n', _logs.Messages));
        Assert.DoesNotContain(SmtpPassword, everything);
        Assert.DoesNotContain(cipherText, everything);
        Assert.Contains("mail.settings", string.Join('\n', (await db.AuditEntries.AsNoTracking().ToListAsync()).Select(a => a.Action)));
        Assert.Contains("password changed", audit);

        // Switching to a redirect applies immediately too, and a blank password keeps the saved one.
        var redirect = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp, password: null, redirect: "qa@example.test")));
        Assert.Equal(HttpStatusCode.OK, redirect.StatusCode);
        var test2 = await (await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/mail/test", me.CsrfToken, new { to = "someone@example.test" }))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(test2.GetProperty("ok").GetBoolean());
        Assert.True(test2.GetProperty("redirected").GetBoolean());
        Assert.Equal(["qa@example.test"], smtp.Messages[^1].To);
        Assert.Equal(SmtpPassword, smtp.Messages[^1].Password);
    }

    [Fact]
    public async Task A_failed_test_email_reports_the_real_reason_without_the_password()
    {
        var f = NewFactory();
        using var smtp = StartSmtp(password: "different-password");
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)));

        var res = await (await admin.SendAsync(Req(HttpMethod.Post, "/api/admin/settings/mail/test", me.CsrfToken, new { }))).Content.ReadAsStringAsync();

        var json = JsonDocument.Parse(res).RootElement;
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Contains("username and password", json.GetProperty("error").GetString());
        Assert.DoesNotContain(SmtpPassword, res);
    }

    [Fact]
    public async Task Bad_values_are_rejected_field_by_field_and_nothing_is_saved()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        var bad = new { mode = "Carrier pigeon", host = "bad host/x", port = 70000, security = "Maybe", username = "", password = (string?)null,
            fromAddress = "nope", fromName = "", defaultTo = "also nope", cc = "", redirectAllTo = "x", sendApplicantConfirmation = false };

        var res = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, bad));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var field in new[] { "mode", "host", "port", "security", "fromAddress", "fromName", "defaultTo", "redirectAllTo" })
            Assert.True(errors.TryGetProperty(field, out _), field);
        var now = await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/mail");
        Assert.Equal("configuration", now.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Settings_and_the_encrypted_password_survive_a_restart_and_a_lost_key_ring_asks_for_re_entry()
    {
        var data = Path.Combine(_dir, "data");
        using var smtp = StartSmtp();
        var first = NewFactory(data);
        var (admin, me) = await StaffAsync(first, "Admin", "admin@example.test");
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)));
        first.Dispose();

        // Same key ring: still configured, password decrypts.
        var second = NewFactory(data);
        var opts = second.Services.GetRequiredService<IOptionsMonitor<MailOptions>>().CurrentValue;
        Assert.Equal("Smtp", opts.Mode);
        Assert.Equal(SmtpPassword, opts.Smtp.Password);
        second.Dispose();

        // Key ring lost: no crash, the password is treated as unset and the admin is told to re-enter it.
        Directory.Delete(Path.Combine(data, "keys"), true);
        var third = NewFactory(data);
        var lostOpts = third.Services.GetRequiredService<IOptionsMonitor<MailOptions>>().CurrentValue;
        Assert.Equal("Smtp", lostOpts.Mode);
        Assert.Equal("", lostOpts.Smtp.Password);
        var (admin3, me3) = await StaffAsync(third, "Admin", "second-admin@example.test");
        var view = await admin3.GetFromJsonAsync<JsonElement>("/api/admin/settings/mail");
        Assert.True(view.GetProperty("passwordNeedsReentry").GetBoolean());
        Assert.False(view.GetProperty("passwordSet").GetBoolean());
        Assert.Contains(view.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("could not be decrypted"));

        // Entering it again repairs it.
        var fix = await admin3.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me3.CsrfToken, Settings(smtp)));
        Assert.Equal(HttpStatusCode.OK, fix.StatusCode);
        Assert.Equal(SmtpPassword, third.Services.GetRequiredService<IOptionsMonitor<MailOptions>>().CurrentValue.Smtp.Password);
        Assert.False((await admin3.GetFromJsonAsync<JsonElement>("/api/admin/settings/mail")).GetProperty("passwordNeedsReentry").GetBoolean());
    }

    private static MultipartFormDataContent ApplicationForm(string applicantEmail)
    {
        var c = new MultipartFormDataContent
        {
            { new StringContent("Jo Smith"), "fullName" }, { new StringContent(applicantEmail), "email" }, { new StringContent("0400 000 000"), "mobile" },
            { new StringContent("2027-01-10"), "moveInDate" }, { new StringContent("2"), "adults" }, { new StringContent("true"), "privacyAccepted" }
        };
        var file = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\n%%EOF"));
        file.Headers.ContentType = new("application/pdf");
        c.Add(file, "documents", "id.pdf");
        return c;
    }

    private static async Task<IReadOnlyList<FakeSmtpServer.Received>> WaitForMailAsync(FakeSmtpServer smtp, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (smtp.Messages.Count < count && DateTime.UtcNow < deadline) await Task.Delay(200);
        return smtp.Messages;
    }

    [Fact]
    public async Task An_application_is_delivered_through_the_smtp_server_saved_in_settings()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        var propertyId = await SeedRentalAsync(f);

        // 1. An administrator points the site at the SMTP server in Settings (applicant confirmation on).
        var save = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        // 2. A visitor submits the real multipart form with a PDF. No test code sends or dispatches anything: the background outbox does.
        var visitor = f.CreateClient();
        var res = await visitor.PostAsync($"/api/properties/{propertyId}/applications", ApplicationForm("jo.applicant@example.test"));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var mail = await WaitForMailAsync(smtp, 2);
        Assert.Equal(2, mail.Count);

        var toAgent = Assert.Single(mail, m => m.To.Contains("ann.agent@example.test"));
        Assert.StartsWith("<noreply@example.test>", toAgent.From);
        Assert.Equal(SmtpPassword, toAgent.Password);
        var parsed = MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(toAgent.Raw)));
        Assert.Equal("jo.applicant@example.test", parsed.ReplyTo.Mailboxes.Single().Address);
        var pdf = Assert.Single(parsed.Attachments.OfType<MimePart>());
        Assert.Equal("id.pdf", pdf.FileName);
        using (var ms = new MemoryStream()) { pdf.Content!.DecodeTo(ms); Assert.StartsWith("%PDF-1.4", System.Text.Encoding.ASCII.GetString(ms.ToArray())); }

        var confirmation = Assert.Single(mail, m => m.To.Contains("jo.applicant@example.test"));
        Assert.Contains("Subject:", confirmation.Raw);

        // 3. The password is in neither the logs nor the outbox rows.
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.OutboxMessages.AsNoTracking().ToListAsync();
            Assert.All(rows, r => Assert.Equal(PropertySite.Api.Domain.OutboxStatus.Sent, r.Status));
            Assert.Equal(2, rows.Count);
            var dump = JsonSerializer.Serialize(rows);
            Assert.DoesNotContain(SmtpPassword, dump);
            Assert.All(rows, r => Assert.Equal("Smtp", r.DeliveredVia));
        }
        Assert.DoesNotContain(SmtpPassword, string.Join('\n', _logs.Messages));

        // 4. With test mode on (RedirectAllTo) the next application goes to the redirect address instead of the real agent and applicant.
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp, password: null, redirect: "qa@example.test")));
        var second = await visitor.PostAsync($"/api/properties/{propertyId}/applications", ApplicationForm("other.applicant@example.test"));
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var all = await WaitForMailAsync(smtp, 4);
        Assert.Equal(4, all.Count);
        foreach (var m in all.Skip(2)) Assert.Equal(["qa@example.test"], m.To);
        Assert.DoesNotContain(all.Skip(2), m => m.To.Contains("ann.agent@example.test") || m.To.Contains("other.applicant@example.test"));
        Assert.DoesNotContain(SmtpPassword, string.Join('\n', _logs.Messages));
    }

    private static object Enquiry(string email, string message = "Is the unit still available? Private note 4711.") =>
        new { kind = "property", propertyId = "R-SMTP", firstName = "Pat", lastName = "Buyer", email, message };

    [Fact]
    public async Task The_delivery_status_tells_admins_when_email_is_not_really_being_sent()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        var (agent, _) = await StaffAsync(f, "Agent", "agent@example.test");
        await SeedRentalAsync(f);

        // Only administrators see it; guests and agents do not.
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.CreateClient().GetAsync("/api/admin/mail/delivery")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/admin/mail/delivery")).StatusCode);

        // Pickup mode (the default here and on a fresh Fly machine): visitors' enquiries are only saved as files.
        Assert.Equal(HttpStatusCode.Accepted, (await f.CreateClient().PostAsJsonAsync("/api/enquiries", Enquiry("pat@example.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await f.CreateClient().PostAsJsonAsync("/api/enquiries", Enquiry("pat2@example.test"))).StatusCode);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        JsonElement d;
        do { d = await admin.GetFromJsonAsync<JsonElement>("/api/admin/mail/delivery"); if (d.GetProperty("unsent").GetInt32() >= 2) break; await Task.Delay(200); }
        while (DateTime.UtcNow < deadline);
        Assert.False(d.GetProperty("ok").GetBoolean());
        Assert.Equal(2, d.GetProperty("unsent").GetInt32());
        Assert.Contains(d.GetProperty("problems").EnumerateArray(), p => p.GetString()!.Contains("Pickup") && p.GetString()!.Contains("NOT being sent"));

        // Real SMTP with everything filled in: no warning.
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)))).StatusCode);
        d = await admin.GetFromJsonAsync<JsonElement>("/api/admin/mail/delivery");
        Assert.True(d.GetProperty("ok").GetBoolean(), d.ToString());
        Assert.Empty(d.GetProperty("problems").EnumerateArray());
        var view = await admin.GetFromJsonAsync<JsonElement>("/api/admin/settings/mail");
        Assert.True(view.GetProperty("delivery").GetProperty("ok").GetBoolean());

        // Incomplete SMTP and test redirect are called out too, and no secret appears.
        await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp, redirect: "qa@example.test", password: null)));
        var redirected = await admin.GetFromJsonAsync<JsonElement>("/api/admin/mail/delivery");
        Assert.False(redirected.GetProperty("ok").GetBoolean());
        Assert.Contains(redirected.GetProperty("problems").EnumerateArray(), p => p.GetString()!.Contains("Test mode"));
        Assert.DoesNotContain(SmtpPassword, redirected.ToString());
    }

    [Fact]
    public async Task A_failed_send_shows_up_in_the_delivery_status_with_the_error_and_no_password()
    {
        var f = NewFactory();
        using var smtp = StartSmtp(password: "a-different-password");
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        await SeedRentalAsync(f);

        // The server rejects the saved password, so the message cannot be delivered.
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp)))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await f.CreateClient().PostAsJsonAsync("/api/enquiries", Enquiry("pat@example.test"))).StatusCode);

        var deadline = DateTime.UtcNow.AddSeconds(40);
        JsonElement d;
        do { d = await admin.GetFromJsonAsync<JsonElement>("/api/admin/mail/delivery"); if (d.GetProperty("lastError").ValueKind == JsonValueKind.String) break; await Task.Delay(300); }
        while (DateTime.UtcNow < deadline);
        Assert.False(d.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.String, d.GetProperty("lastError").ValueKind);
        Assert.True(d.GetProperty("unsent").GetInt32() >= 1);
        Assert.Contains(d.GetProperty("problems").EnumerateArray(), p => p.GetString()!.Contains("last send failed"));
        Assert.DoesNotContain(SmtpPassword, d.ToString());
    }

    [Fact]
    public async Task The_enquirer_confirmation_is_off_by_default_generic_and_throttled()
    {
        var f = NewFactory();
        using var smtp = StartSmtp();
        var (admin, me) = await StaffAsync(f, "Admin", "admin@example.test");
        await SeedRentalAsync(f);
        var visitor = f.CreateClient();

        async Task<List<string>> Kinds()
        {
            using var scope = f.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages.AsNoTracking().OrderBy(m => m.Id).Select(m => m.Kind).ToListAsync();
        }

        // Off by default: only the message to the listing agent.
        Assert.Equal(HttpStatusCode.Accepted, (await visitor.PostAsJsonAsync("/api/enquiries", Enquiry("pat@example.test", "first one"))).StatusCode);
        Assert.Equal(["enquiry"], await Kinds());

        // Switch it on in Settings (it is part of the saved settings and shown back).
        var saved = await admin.SendAsync(Req(HttpMethod.Put, "/api/admin/settings/mail", me.CsrfToken, Settings(smtp, enquirerCopy: true)));
        Assert.True((await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sendEnquirerConfirmation").GetBoolean());

        Assert.Equal(HttpStatusCode.Accepted, (await visitor.PostAsJsonAsync("/api/enquiries", Enquiry("pat@example.test"))).StatusCode);
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (!smtp.Messages.Any(m => m.To.Contains("pat@example.test")) && DateTime.UtcNow < deadline) await Task.Delay(200);
        var mail = smtp.Messages;
        var copy = Assert.Single(mail, m => m.To.Contains("pat@example.test"));
        // Generic text: the visitor's own message is not echoed back to an address a stranger could have typed.
        Assert.DoesNotContain("4711", copy.Raw);
        Assert.Contains("thanks for your enquiry", copy.Raw);
        var toAgent = Assert.Single(mail, m => m.To.Contains("ann.agent@example.test") && m.Raw.Contains("4711"));
        Assert.Contains("pat@example.test", toAgent.Raw);

        // Throttled per address: a third request for the same address gets no further copy, nor does a case variant.
        await visitor.PostAsJsonAsync("/api/enquiries", Enquiry("pat@example.test"));
        await visitor.PostAsJsonAsync("/api/enquiries", Enquiry("PAT@example.test"));
        await visitor.PostAsJsonAsync("/api/enquiries", Enquiry("PAT@example.test"));
        var kinds = await Kinds();
        Assert.Equal(EnquiriesLimit, kinds.Count(k => k == "enquiry-confirmation"));
        Assert.Equal(5, kinds.Count(k => k == "enquiry"));
    }

    private const int EnquiriesLimit = PropertySite.Api.Controllers.EnquiriesController.MaxConfirmationsPerAddressPerHour;

    private static async Task<int> SeedRentalAsync(WebApplicationFactory<Program> f)
    {
        var p = new PropertySite.Api.Domain.Property { ExternalId = "R-SMTP", ListingType = PropertySite.Api.Domain.ListingType.Rent, Suburb = "Burwood", State = "NSW", Postcode = "2134", StreetNo = "1", StreetName = "Test", StreetType = "St", Price = 600 };
        p.Agents.Add(new PropertySite.Api.Domain.PropertyAgent { Name = "Ann Agent", Email = "ann.agent@example.test" });
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages { get { lock (_messages) return [.. _messages]; } }
        public ILogger CreateLogger(string categoryName) => new Capture(this);
        public void Dispose() { }

        private sealed class Capture(CapturingLogs owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._messages) owner._messages.Add(formatter(state, exception) + exception);
            }
        }
    }
}
