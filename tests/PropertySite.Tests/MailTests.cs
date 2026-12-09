using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using PropertySite.Api.Controllers;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;

namespace PropertySite.Tests;

public class MailTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-mail-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static readonly byte[] Pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\n%%EOF");

    // ---- upload validation ----

    [Theory]
    [InlineData("a.pdf", true)]
    [InlineData("a.PDF", true)]
    [InlineData("a.exe", false)]
    [InlineData("a.pdf.exe", false)]
    [InlineData("noext", false)]
    public void Only_allowed_extensions_pass(string name, bool ok) =>
        Assert.Equal(ok, UploadValidator.Validate(name, Pdf, new ApplicationOptions()).ok != null);

    [Fact]
    public void Magic_bytes_must_match_the_extension()
    {
        var o = new ApplicationOptions();
        Assert.NotNull(UploadValidator.Validate("a.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0], o).ok);
        Assert.NotNull(UploadValidator.Validate("a.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], o).ok);
        Assert.Null(UploadValidator.Validate("a.pdf", "MZ-not-a-pdf"u8.ToArray(), o).ok);
        Assert.Null(UploadValidator.Validate("a.png", Pdf, o).ok);
        Assert.Null(UploadValidator.Validate("a.pdf", [], o).ok);
    }

    [Fact]
    public void Oversized_files_are_rejected_and_names_are_sanitised()
    {
        var o = new ApplicationOptions { MaxFileBytes = 10 };
        Assert.Null(UploadValidator.Validate("a.pdf", Pdf, o).ok);
        Assert.Equal("passwd.pdf", UploadValidator.SafeFileName("../../etc/passwd.pdf"));
        Assert.DoesNotContain("<", UploadValidator.SafeFileName("<script>x.pdf"));
    }

    // ---- composition ----

    private static OutboxMessage Msg() => new()
    {
        To = "agent@example.com", Cc = "boss@example.com", ReplyTo = "applicant@example.com", ReplyToName = "Jo Smith",
        Subject = "Rental application\r\nBcc: evil@example.com", TextBody = "text", HtmlBody = "<p>html</p>"
    };

    [Fact]
    public void Composer_sets_recipients_reply_to_and_strips_header_injection()
    {
        var m = MailComposer.Build(Msg(), new MailOptions { FromAddress = "noreply@example.com" }, null);
        Assert.Equal("agent@example.com", m.To.Mailboxes.Single().Address);
        Assert.Equal("boss@example.com", m.Cc.Mailboxes.Single().Address);
        Assert.Equal("applicant@example.com", m.ReplyTo.Mailboxes.Single().Address);
        Assert.Empty(m.Bcc);
        Assert.DoesNotContain('\n', m.Subject ?? "");
    }

    [Fact]
    public void RedirectAllTo_sends_only_to_the_test_address_and_marks_the_message()
    {
        var m = MailComposer.Build(Msg(), new MailOptions { RedirectAllTo = "me@example.com" }, null);
        Assert.Equal("me@example.com", m.To.Mailboxes.Single().Address);
        Assert.Empty(m.Cc);
        Assert.StartsWith("[TEST]", m.Subject);
        Assert.Contains("agent@example.com", m.Headers["X-Original-To"]);
    }

    [Fact]
    public async Task Composer_attaches_files_from_the_outbox_folder()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "01.bin"), Pdf);
        var msg = Msg();
        msg.AttachmentsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new OutboxAttachment("id.pdf", "01.bin", "application/pdf", Pdf.Length) });
        var m = MailComposer.Build(msg, new MailOptions(), _dir);
        var att = Assert.Single(m.Attachments.OfType<MimePart>());
        Assert.Equal("id.pdf", att.FileName);
    }

    // ---- outbox retry / backoff ----

    private sealed class FlakySender(int failures) : IEmailSender
    {
        public string Name => "Smtp";
        public int Calls;
        public Task<string> SendAsync(MimeMessage message, CancellationToken ct)
        {
            if (++Calls <= failures) throw new IOException("smtp down");
            return Task.FromResult("250 OK");
        }
    }

    private sealed class Opts(MailOptions v) : IOptionsMonitor<MailOptions>
    {
        public MailOptions CurrentValue => v;
        public MailOptions Get(string? name) => v;
        public IDisposable? OnChange(Action<MailOptions, string?> listener) => null;
    }

    private (AppDbContext db, OutboxDispatcher dispatcher, OutboxService service, SqliteConnection conn) Outbox(IEmailSender sender, MailOptions o)
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        _disposables.Add(db); _disposables.Add(conn);
        var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = _dir };
        var data = new PropertySite.Api.Services.DataPaths(Options.Create(new StorageOptions { DataPath = _dir }), env);
        var paths = new OutboxPaths(Options.Create(o), env, data);
        return (db, new OutboxDispatcher(db, paths, [sender], new Opts(o), NullLogger<OutboxDispatcher>.Instance), new OutboxService(db, paths), conn);
    }

    [Fact]
    public async Task Failed_sends_back_off_then_succeed_and_attachments_are_deleted()
    {
        var sender = new FlakySender(failures: 1);
        var (db, dispatcher, service, _) = Outbox(sender, new MailOptions { Mode = "Smtp", RetryMinutes = [10], MaxAttempts = 3 });
        var m = service.Add("test", null, "a@example.com", "s", "t", "<p>t</p>", attachments: [new PendingAttachment("x.pdf", "application/pdf", Pdf)]);
        await db.SaveChangesAsync();
        var folder = Path.Combine(_dir, "outbox", "attachments", m.AttachmentFolder!);
        Assert.True(Directory.Exists(folder));

        await dispatcher.ProcessDueAsync(default);
        Assert.Equal(OutboxStatus.Pending, m.Status);
        Assert.Equal(1, m.Attempts);
        Assert.Equal("smtp down", m.LastError);
        Assert.True(m.NextAttemptUtc > DateTime.UtcNow.AddMinutes(9));

        await dispatcher.ProcessDueAsync(default); // not due yet: untouched
        Assert.Equal(1, sender.Calls);

        m.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await dispatcher.ProcessDueAsync(default);
        Assert.Equal(OutboxStatus.Sent, m.Status);
        Assert.Equal("Smtp", m.DeliveredVia);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Messages_fail_permanently_after_max_attempts_and_can_be_retried()
    {
        var (db, dispatcher, service, _) = Outbox(new FlakySender(failures: 99), new MailOptions { Mode = "Smtp", RetryMinutes = [0], MaxAttempts = 2 });
        var m = service.Add("test", null, "a@example.com", "s", "t", "<p>t</p>");
        await db.SaveChangesAsync();
        await dispatcher.ProcessDueAsync(default);
        m.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await dispatcher.ProcessDueAsync(default);
        Assert.Equal(OutboxStatus.Failed, m.Status);

        Assert.Equal(1, await dispatcher.RetryFailedAsync(default));
        Assert.Equal(OutboxStatus.Pending, m.Status);
        Assert.Equal(0, m.Attempts);
    }

    // ---- endpoint ----

    private async Task<(HttpClient client, int id, string outboxDir, IServiceProvider services)> AppWith(Action<Property>? tweak = null)
    {
        var data = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Storage:DataPath", data);
            b.UseSetting("Sync:Enabled", "false");
            b.UseSetting("Geocoding:Enabled", "false");
            b.UseSetting("Nearby:Enabled", "false");
            b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
            b.UseSetting("Mail:Mode", "Off");
            b.UseSetting("Mail:DefaultTo", "fallback@example.com");
        });
        _disposables.Add(f);
        var p = new Property { ExternalId = "R1", ListingType = ListingType.Rent, Suburb = "Burwood", State = "NSW", Postcode = "2134", StreetNo = "1", StreetName = "Test", StreetType = "St", Price = 600 };
        p.Agents.Add(new PropertyAgent { Name = "Ann Agent", Email = "ann@example.com" });
        tweak?.Invoke(p);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Properties.Add(p);
            await db.SaveChangesAsync();
        }
        return (f.CreateClient(), p.Id, Path.Combine(data, "outbox"), f.Services);
    }

    private static MultipartFormDataContent Form(bool privacy = true, string? website = null, string fileName = "id.pdf", byte[]? bytes = null)
    {
        var c = new MultipartFormDataContent
        {
            { new StringContent("Jo Smith"), "fullName" }, { new StringContent("jo@example.com"), "email" }, { new StringContent("0400 000 000"), "mobile" },
            { new StringContent("2027-01-10"), "moveInDate" }, { new StringContent("2"), "adults" }, { new StringContent(privacy ? "true" : "false"), "privacyAccepted" }
        };
        if (website != null) c.Add(new StringContent(website), "website");
        var file = new ByteArrayContent(bytes ?? Pdf);
        file.Headers.ContentType = new("application/pdf");
        c.Add(file, "documents", fileName);
        return c;
    }

    [Fact]
    public async Task Application_is_stored_and_queued_for_the_listing_agent_with_attachment()
    {
        var (client, id, outbox, services) = await AppWith();
        var res = await client.PostAsync($"/api/properties/{id}/applications", Form());
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var reference = (await res.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["reference"];
        Assert.StartsWith("APP-", reference);

        // mail mode is Off, so the message stays queued; its attachment is on disk outside the public media folder, not in the DB
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var app = await db.RentalApplications.Include(a => a.Outbox).SingleAsync();
        Assert.Equal(reference, app.Reference);
        Assert.Equal("ann@example.com", app.Outbox!.To);
        Assert.Equal("jo@example.com", app.Outbox.ReplyTo);
        Assert.Contains("id.pdf", app.Outbox.AttachmentsJson);
        Assert.DoesNotContain("JVBER", app.AttachmentsJson);
        Assert.Single(Directory.GetDirectories(Path.Combine(outbox, "attachments")));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/media/propertysite.db")).StatusCode);
    }

    [Fact]
    public async Task Application_validation_rejects_bad_input_and_non_rental_listings()
    {
        var (client, id, _, _) = await AppWith();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/properties/{id}/applications", Form(privacy: false))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/properties/{id}/applications", Form(fileName: "virus.exe"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/properties/{id}/applications", Form(bytes: "MZ-fake"u8.ToArray()))).StatusCode);

        var (sale, saleId, _, _) = await AppWith(p => p.ListingType = ListingType.Sale);
        Assert.Equal(HttpStatusCode.Conflict, (await sale.PostAsync($"/api/properties/{saleId}/applications", Form())).StatusCode);
    }

    [Fact]
    public async Task Honeypot_submissions_pretend_to_succeed_but_store_nothing()
    {
        var (client, id, outbox, _) = await AppWith();
        var res = await client.PostAsync($"/api/properties/{id}/applications", Form(website: "http://spam.example"));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        Assert.Empty(Directory.GetDirectories(Path.Combine(outbox, "attachments")));
    }

    [Fact]
    public async Task Admin_mail_endpoints_require_login()
    {
        var (client, _, _, _) = await AppWith();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/mail")).StatusCode);
    }
}
