using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;

namespace PropertySite.Api.Mail;

public record PendingAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>Queues emails. Attachment bytes go to the non-public outbox folder; the DB only holds metadata.</summary>
public class OutboxService(AppDbContext db, OutboxPaths paths)
{
    public static List<OutboxAttachment> ReadAttachments(OutboxMessage m) =>
        JsonSerializer.Deserialize<List<OutboxAttachment>>(m.AttachmentsJson) ?? new();

    /// <summary>Adds the message to the DB context. The caller saves, so it can be committed together with related rows.</summary>
    public OutboxMessage Add(string kind, string? reference, string to, string subject, string text, string html,
        string? replyTo = null, string? replyToName = null, string? cc = null, IEnumerable<PendingAttachment>? attachments = null)
    {
        var m = new OutboxMessage
        {
            Kind = kind, RelatedReference = reference, To = to, Cc = cc, ReplyTo = replyTo, ReplyToName = replyToName,
            Subject = MailComposer.OneLine(subject), TextBody = text, HtmlBody = html
        };
        var list = attachments?.ToList() ?? new();
        if (list.Count > 0)
        {
            m.AttachmentFolder = Guid.NewGuid().ToString("N");
            var dir = Path.Combine(paths.Attachments, m.AttachmentFolder);
            Directory.CreateDirectory(dir);
            var meta = new List<OutboxAttachment>();
            var n = 0;
            foreach (var a in list)
            {
                var stored = $"{++n:00}.bin";
                File.WriteAllBytes(Path.Combine(dir, stored), a.Content);
                meta.Add(new OutboxAttachment(a.FileName, stored, a.ContentType, a.Content.LongLength));
            }
            m.AttachmentsJson = JsonSerializer.Serialize(meta);
        }
        db.OutboxMessages.Add(m);
        return m;
    }
}

/// <summary>Sends due messages with retry/backoff. Used by the background loop, the admin "send test" button and tests.</summary>
public class OutboxDispatcher(AppDbContext db, OutboxPaths paths, IEnumerable<IEmailSender> senders, IOptionsMonitor<MailOptions> options, ILogger<OutboxDispatcher> log)
{
    public async Task<int> ProcessDueAsync(CancellationToken ct, int batch = 20)
    {
        var o = options.CurrentValue;
        if (o.Mode.Equals("Off", StringComparison.OrdinalIgnoreCase)) return 0;
        var sender = senders.FirstOrDefault(s => s.Name.Equals(o.Mode, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"Unknown Mail:Mode '{o.Mode}'. Use Pickup, Smtp or Off.");

        var now = DateTime.UtcNow;
        var due = await db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptUtc <= now)
            .OrderBy(m => m.Id).Take(batch).ToListAsync(ct);

        foreach (var m in due)
        {
            m.Attempts++;
            try
            {
                var folder = m.AttachmentFolder == null ? null : Path.Combine(paths.Attachments, m.AttachmentFolder);
                var message = MailComposer.Build(m, o, folder);
                await sender.SendAsync(message, ct);
                m.Status = OutboxStatus.Sent;
                m.SentUtc = DateTime.UtcNow;
                m.DeliveredVia = sender.Name;
                m.LastError = null;
                DeleteFolder(m);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                m.LastError = Truncate(ex.Message, 500);
                if (m.Attempts >= o.MaxAttempts)
                {
                    m.Status = OutboxStatus.Failed;
                    log.LogError("Email {Id} ({Kind}) failed permanently after {Attempts} attempts: {Error}", m.Id, m.Kind, m.Attempts, m.LastError);
                }
                else
                {
                    var steps = o.RetryMinutes.Length == 0 ? [5] : o.RetryMinutes;
                    m.NextAttemptUtc = DateTime.UtcNow.AddMinutes(steps[Math.Min(m.Attempts - 1, steps.Length - 1)]);
                    log.LogWarning("Email {Id} ({Kind}) attempt {Attempts} failed, retry at {Next:u}: {Error}", m.Id, m.Kind, m.Attempts, m.NextAttemptUtc, m.LastError);
                }
            }
            await db.SaveChangesAsync(ct);
        }

        await CleanupFailedAsync(o, ct);
        return due.Count;
    }

    public async Task<int> RetryFailedAsync(CancellationToken ct)
    {
        var failed = await db.OutboxMessages.Where(m => m.Status == OutboxStatus.Failed).ToListAsync(ct);
        foreach (var m in failed) { m.Status = OutboxStatus.Pending; m.Attempts = 0; m.NextAttemptUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        return failed.Count;
    }

    private async Task CleanupFailedAsync(MailOptions o, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, o.FailedRetentionDays));
        var old = await db.OutboxMessages.Where(m => m.Status == OutboxStatus.Failed && m.AttachmentFolder != null && m.CreatedUtc < cutoff).ToListAsync(ct);
        foreach (var m in old) DeleteFolder(m);
        if (old.Count > 0) await db.SaveChangesAsync(ct);
    }

    private void DeleteFolder(OutboxMessage m)
    {
        if (m.AttachmentFolder == null) return;
        try
        {
            var dir = Path.Combine(paths.Attachments, m.AttachmentFolder);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) { log.LogWarning(ex, "Could not delete outbox attachments for message {Id}", m.Id); }
        m.AttachmentFolder = null;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}

public class OutboxBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<MailOptions> options, ILogger<OutboxBackgroundService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().ProcessDueAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Outbox processing failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, options.CurrentValue.PollSeconds)), stop); }
            catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>Plain-text and HTML bodies. All user input is HTML-encoded.</summary>
public static class MailTemplates
{
    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static (string text, string html) Table(string intro, IEnumerable<(string k, string? v)> rows, string? footer = null)
    {
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.v)).ToList();
        var t = new StringBuilder(intro).Append("\n\n");
        var h = new StringBuilder($"<p>{E(intro)}</p><table cellpadding=\"6\" style=\"border-collapse:collapse;font-family:Arial,sans-serif;font-size:14px\">");
        foreach (var (k, v) in list)
        {
            t.Append(k).Append(": ").Append(v).Append('\n');
            h.Append($"<tr><td style=\"border-bottom:1px solid #e3e3e3;color:#555;vertical-align:top\"><b>{E(k)}</b></td><td style=\"border-bottom:1px solid #e3e3e3;white-space:pre-wrap\">{E(v)}</td></tr>");
        }
        h.Append("</table>");
        if (footer != null) { t.Append('\n').Append(footer); h.Append($"<p style=\"color:#777;font-size:12px\">{E(footer)}</p>"); }
        return (t.ToString(), h.ToString());
    }

    public static (string subject, string text, string html) Enquiry(Enquiry e, string? propertyAddress, string? propertyUrl, string? agentName)
    {
        var who = $"{e.FirstName} {e.LastName}".Trim();
        var (t, h) = Table($"New website {e.Kind} enquiry from {who}.", new (string, string?)[]
        {
            ("Name", who), ("Email", e.Email), ("Phone", e.Phone), ("Property", propertyAddress), ("Listing link", propertyUrl),
            ("Agent", agentName), ("Message", e.Message)
        }, "Reply to this email to answer the enquirer directly.");
        var subject = propertyAddress != null ? $"Website enquiry - {propertyAddress} - {who}" : $"Website enquiry - {who}";
        return (subject, t, h);
    }

    public static (string subject, string text, string html) Application(RentalApplication a, Property p, string listingUrl, IEnumerable<OutboxAttachment> files)
    {
        var docs = files.Select(f => $"{f.FileName} ({f.Size / 1024.0:0.#} KB)").ToList();
        var (t, h) = Table($"New rental application {a.Reference} from {a.FullName}.", new (string, string?)[]
        {
            ("Reference", a.Reference), ("Property", a.PropertyAddress), ("Listing link", listingUrl),
            ("Rent", p.Price != null ? $"${p.Price:0.##} per week" : p.PriceText),
            ("Applicant", a.FullName), ("Email", a.Email), ("Mobile", a.Mobile),
            ("Move-in date", a.MoveInDate?.ToString("d MMM yyyy")), ("Lease term", a.LeaseTerm),
            ("Adults", a.Adults.ToString()), ("Children", a.Children.ToString()),
            ("Pets", a.HasPets ? (string.IsNullOrWhiteSpace(a.PetDetails) ? "Yes" : "Yes - " + a.PetDetails) : "No"),
            ("Current address", a.CurrentAddress), ("Employment", a.EmploymentStatus), ("Employer", a.Employer),
            ("Weekly income", a.WeeklyIncome != null ? $"${a.WeeklyIncome:0.##}" : null),
            ("Inspected the property", a.HasInspected == null ? null : a.HasInspected.Value ? "Yes" + (a.InspectedOn != null ? " on " + a.InspectedOn.Value.ToString("d MMM yyyy") : "") : "No"),
            ("Notes", a.Notes), ("Privacy notice accepted", a.PrivacyAccepted ? "Yes" : "No"),
            ("Documents", docs.Count == 0 ? "None attached" : string.Join("\n", docs))
        }, "Reply to this email to contact the applicant directly. Documents are attached to this message and are not stored on the website.");
        return ($"Rental application - {a.PropertyAddress} - {a.FullName}", t, h);
    }

    public static (string subject, string text, string html) ApplicantConfirmation(RentalApplication a)
    {
        var (t, h) = Table($"Hi {a.FullName}, we have received your application for {a.PropertyAddress}.", new (string, string?)[] { ("Reference", a.Reference) },
            "The Leader Properties team will review it and contact you. Please quote the reference if you get in touch.");
        return ($"We received your application - {a.PropertyAddress}", t, h);
    }

    public static (string subject, string text, string html) EnquiryConfirmation(Enquiry e, string? propertyAddress)
    {
        var about = propertyAddress != null ? $" about {propertyAddress}" : "";
        var (t, h) = Table($"Hi {e.FirstName}, thanks for your enquiry{about}. We have passed it to the team and someone will be in touch.", [],
            "This is an automatic confirmation. If you did not make this enquiry you can ignore this email.");
        return (propertyAddress != null ? $"We received your enquiry - {propertyAddress}" : "We received your enquiry", t, h);
    }

    public static (string subject, string text, string html) Test(string by) =>
        ("Leader Properties website - test email", $"This is a test email triggered by {by}.\nIf you can read this, outgoing email works.",
         $"<p>This is a test email triggered by {E(by)}.</p><p>If you can read this, outgoing email works.</p>");
}
