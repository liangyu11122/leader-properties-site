using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public class TestEmailRequest { public string? To { get; set; } }

[ApiController]
[Authorize(Policy = AuthRoles.Policy)]
[CsrfProtect]
[Route("api/admin/mail")]
public class AdminMailController(AppDbContext db, OutboxService outbox, OutboxDispatcher dispatcher, IOptionsMonitor<MailOptions> mail) : ControllerBase
{
    /// <summary>Mode, configuration state (never any secret), queue counts and recent messages.</summary>
    [HttpGet]
    public async Task<object> Status(CancellationToken ct)
    {
        var m = mail.CurrentValue;
        var counts = await db.OutboxMessages.GroupBy(x => x.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        int Count(string s) => counts.FirstOrDefault(c => c.Key == s)?.N ?? 0;
        return new
        {
            mode = m.Mode,
            smtpConfigured = m.Smtp.IsConfigured,
            smtpHost = m.Smtp.Host,
            smtpPort = m.Smtp.Port,
            from = m.FromAddress,
            defaultTo = m.DefaultTo,
            redirectAllTo = string.IsNullOrWhiteSpace(m.RedirectAllTo) ? null : Mask(m.RedirectAllTo),
            applicantConfirmation = m.SendApplicantConfirmation,
            enquirerConfirmation = m.SendEnquirerConfirmation,
            pending = Count(OutboxStatus.Pending), sent = Count(OutboxStatus.Sent), failed = Count(OutboxStatus.Failed),
            messages = await db.OutboxMessages.OrderByDescending(x => x.Id).Take(20)
                .Select(x => new { x.Id, x.Kind, x.RelatedReference, x.To, x.Subject, x.Status, x.Attempts, x.LastError, x.DeliveredVia, x.CreatedUtc, x.SentUtc }).ToListAsync(ct),
            enquiries = await db.Enquiries.OrderByDescending(x => x.Id).Take(10)
                .Select(x => new { x.Id, x.Kind, Name = x.FirstName + " " + x.LastName, x.Email, x.CreatedUtc }).ToListAsync(ct),
            applications = await db.RentalApplications.OrderByDescending(x => x.Id).Take(10)
                .Select(x => new { x.Id, x.Reference, x.PropertyAddress, x.FullName, x.CreatedUtc }).ToListAsync(ct)
        };
    }

    /// <summary>Is email really being delivered? Used by the staff bar's warning marker and the banner on Settings > Email. Never returns a secret.</summary>
    [HttpGet("delivery")]
    public async Task<MailDelivery.Status> Delivery([FromServices] MailSettingsStore store, CancellationToken ct) =>
        await MailDelivery.AssessAsync(db, mail.CurrentValue, store.Current.PasswordLost, ct);

    [HttpPost("test")]
    public async Task<IActionResult> SendTest([FromBody] TestEmailRequest? body, CancellationToken ct)
    {
        var m = mail.CurrentValue;
        var to = !string.IsNullOrWhiteSpace(body?.To) ? body!.To!.Trim() : (!string.IsNullOrWhiteSpace(m.RedirectAllTo) ? m.RedirectAllTo : m.DefaultTo);
        if (!MimeKit.MailboxAddress.TryParse(to, out _)) return BadRequest(new { error = "Please enter a valid recipient address." });
        var t = MailTemplates.Test(User.Identity?.Name ?? "an administrator");
        var msg = outbox.Add("test", null, to, t.subject, t.text, t.html);
        await db.SaveChangesAsync(ct);
        await dispatcher.ProcessDueAsync(ct);
        await db.Entry(msg).ReloadAsync(ct);
        return Ok(new { msg.Id, msg.Status, msg.LastError, msg.DeliveredVia });
    }

    [HttpPost("retry-failed")]
    public async Task<object> RetryFailed(CancellationToken ct)
    {
        var n = await dispatcher.RetryFailedAsync(ct);
        await dispatcher.ProcessDueAsync(ct);
        return new { retried = n };
    }

    private static string Mask(string s)
    {
        var at = s.IndexOf('@');
        return at <= 1 ? "***" : s[0] + "***" + s[at..];
    }
}
