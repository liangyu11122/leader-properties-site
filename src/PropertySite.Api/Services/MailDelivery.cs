using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>
/// Answers one question for administrators: is email really reaching people? "Pickup" and "Off" never send, an incomplete SMTP setup
/// leaves mail waiting in the outbox, and a failed send is easy to miss, so Settings shows a banner and the staff bar a warning marker.
/// </summary>
public static class MailDelivery
{
    public record Status(bool Ok, string Mode, List<string> Problems, int Unsent, int Pending, int Failed, int SavedAsFiles, string? LastError, DateTime? LastErrorUtc);

    public static async Task<Status> AssessAsync(AppDbContext db, MailOptions o, bool passwordLost, CancellationToken ct)
    {
        var counts = await db.OutboxMessages.AsNoTracking()
            .GroupBy(m => new { m.Status, Pickup = m.DeliveredVia == "Pickup" })
            .Select(g => new { g.Key.Status, g.Key.Pickup, N = g.Count() }).ToListAsync(ct);
        int N(string status, bool? pickup = null) => counts.Where(c => c.Status == status && (pickup == null || c.Pickup == pickup)).Sum(c => c.N);
        var pending = N(OutboxStatus.Pending);
        var failed = N(OutboxStatus.Failed);
        var saved = N(OutboxStatus.Sent, true);

        // An error only counts while a message it belongs to is still waiting or failed.
        var latest = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.LastError != null && m.Status != OutboxStatus.Sent)
            .OrderByDescending(m => m.Id).Select(m => new { m.LastError, m.CreatedUtc, m.SentUtc }).FirstOrDefaultAsync(ct);
        var lastError = latest?.LastError == null ? null : MailErrors.Redact(latest.LastError, o.Smtp.Password);

        var mode = o.Mode;
        var problems = new List<string>();
        if (mode.Equals("Pickup", StringComparison.OrdinalIgnoreCase))
            problems.Add("Email is NOT being sent: the mode is Pickup, so every enquiry and application is only saved as a file on the server. Choose SMTP below and save.");
        else if (mode.Equals("Off", StringComparison.OrdinalIgnoreCase))
            problems.Add("Email is NOT being sent: the mode is Off, so messages wait in the outbox. Choose SMTP below and save.");
        else if (!o.Smtp.IsConfigured)
            problems.Add("Email is NOT being sent: SMTP is selected but the server, username or password is missing, so messages wait in the outbox.");
        if (passwordLost) problems.Add("The saved SMTP password could not be read after a server change. Enter it again and save.");
        if (failed > 0 || (pending > 0 && lastError != null))
            problems.Add($"The last send failed{(lastError == null ? "." : ": " + lastError)}");
        if (!string.IsNullOrWhiteSpace(o.RedirectAllTo))
            problems.Add("Test mode is on: every email goes only to the test address, not to the real recipients. Clear it to go live.");

        var pickupMode = mode.Equals("Pickup", StringComparison.OrdinalIgnoreCase);
        var unsent = pending + failed + (pickupMode ? saved : 0);
        return new Status(problems.Count == 0, mode, problems, unsent, pending, failed, saved, lastError, latest?.CreatedUtc);
    }
}
