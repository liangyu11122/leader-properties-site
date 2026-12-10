using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public class MailSettingsRequest
{
    public string? Mode { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? Security { get; set; }
    public string? Username { get; set; }
    /// <summary>Write-only. Null or absent keeps the saved password.</summary>
    public string? Password { get; set; }
    public bool ClearPassword { get; set; }
    public string? FromAddress { get; set; }
    public string? FromName { get; set; }
    public string? DefaultTo { get; set; }
    public string? Cc { get; set; }
    public string? RedirectAllTo { get; set; }
    public bool SendApplicantConfirmation { get; set; }
    public bool SendEnquirerConfirmation { get; set; }
}

/// <summary>Email settings. Administrators signed in as a person only (the machine X-Admin-Key is not accepted).</summary>
[ApiController]
[Authorize(Policy = AuthRoles.HumanAdmin)]
[CsrfProtect]
[Route("api/admin/settings/mail")]
public class AdminMailSettingsController(AppDbContext db, MailSettingsStore store, IOptionsMonitor<MailOptions> mail,
    IEnumerable<IEmailSender> senders, ILogger<AdminMailSettingsController> log) : ControllerBase
{
    private static readonly string[] Modes = ["Smtp", "Pickup", "Off"];
    private static readonly string[] Securities = ["StartTls", "SslOnConnect", "None"];

    [HttpGet]
    public async Task<object> Get(CancellationToken ct) => await ViewAsync(ct);

    private async Task<object> ViewAsync(CancellationToken ct)
    {
        var o = mail.CurrentValue;
        var s = store.Current;
        var recent = await db.AuditEntries.AsNoTracking().Where(a => a.Action.StartsWith("mail.")).OrderByDescending(a => a.Id).Take(10)
            .Select(a => new { a.AtUtc, a.Actor, a.Action, a.Detail }).ToListAsync(ct);
        return new
        {
            mode = o.Mode,
            host = o.Smtp.Host,
            port = o.Smtp.Port,
            security = o.Smtp.Security,
            username = o.Smtp.Username,
            passwordSet = !string.IsNullOrEmpty(o.Smtp.Password),
            passwordNeedsReentry = s.PasswordLost,
            fromAddress = o.FromAddress,
            fromName = o.FromName,
            defaultTo = o.DefaultTo,
            cc = o.Cc,
            redirectAllTo = o.RedirectAllTo,
            sendApplicantConfirmation = o.SendApplicantConfirmation,
            sendEnquirerConfirmation = o.SendEnquirerConfirmation,
            delivery = await MailDelivery.AssessAsync(db, o, s.PasswordLost, ct),
            source = s.Stored == null ? "configuration" : "settings",
            updatedUtc = s.UpdatedUtc,
            updatedBy = s.UpdatedBy,
            testRecipient = User.FindFirst(AuthRoles.EmailClaim)?.Value,
            warnings = Warnings(o, s.PasswordLost),
            recentChanges = recent
        };
    }

    private static List<string> Warnings(MailOptions o, bool passwordLost)
    {
        var w = new List<string>();
        if (o.Mode.Equals("Pickup", StringComparison.OrdinalIgnoreCase)) w.Add("Mode is Pickup: emails are saved as files on the server and are NOT sent. Choose SMTP to really send them.");
        if (o.Mode.Equals("Off", StringComparison.OrdinalIgnoreCase)) w.Add("Mode is Off: emails are queued but never delivered.");
        if (o.Mode.Equals("Smtp", StringComparison.OrdinalIgnoreCase) && !o.Smtp.IsConfigured) w.Add("SMTP is selected but the host, username or password is missing, so emails will wait in the outbox.");
        if (passwordLost) w.Add("The saved SMTP password could not be decrypted (the server's key ring changed). Enter it again and save.");
        if (!string.IsNullOrWhiteSpace(o.RedirectAllTo)) w.Add("Test redirect is ON: every email goes only to the redirect address. Clear it to send to the real recipients.");
        if (o.Smtp.Port == 25) w.Add("Port 25 is blocked on most hosts (including Fly.io). Use 587 (STARTTLS) or 465 (SSL).");
        return w;
    }

    [HttpPut]
    public async Task<ActionResult> Put([FromBody] MailSettingsRequest body, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var mode = Modes.FirstOrDefault(m => m.Equals(body.Mode?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (mode == null) errors["mode"] = "Choose Smtp, Pickup or Off.";
        var security = Securities.FirstOrDefault(m => m.Equals(body.Security?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (security == null) errors["security"] = "Choose StartTls, SslOnConnect or None.";
        var host = (body.Host ?? "").Trim();
        if (host.Length > 253 || host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '/' || c == '\\')) errors["host"] = "Enter a host name such as smtp.example.com.";
        else if (mode == "Smtp" && host.Length == 0) errors["host"] = "The SMTP server is required when the mode is Smtp.";
        var port = body.Port ?? 587;
        if (port is < 1 or > 65535) errors["port"] = "Port must be between 1 and 65535.";
        var username = (body.Username ?? "").Trim();
        if (username.Length > 254 || username.Any(char.IsControl)) errors["username"] = "That username is not valid.";
        if (body.Password != null && (body.Password.Length > 512 || body.Password.Any(char.IsControl))) errors["password"] = "That password is not valid.";

        var from = (body.FromAddress ?? "").Trim();
        if (!IsSingleAddress(from)) errors["fromAddress"] = "Enter one valid email address.";
        var fromName = MailComposer.OneLine(body.FromName);
        if (fromName.Length is 0 or > 100) errors["fromName"] = "Enter a sender name (up to 100 characters).";
        var defaultTo = (body.DefaultTo ?? "").Trim();
        if (!IsAddressList(defaultTo, required: true)) errors["defaultTo"] = "Enter one or more valid email addresses (separated by ; or ,).";
        var cc = (body.Cc ?? "").Trim();
        if (!IsAddressList(cc, required: false)) errors["cc"] = "Enter valid email addresses (separated by ; or ,) or leave empty.";
        var redirect = (body.RedirectAllTo ?? "").Trim();
        if (!IsAddressList(redirect, required: false)) errors["redirectAllTo"] = "Enter valid email addresses or leave empty.";
        if (errors.Count > 0) return BadRequest(new { error = "Please fix the highlighted fields.", errors });

        var before = mail.CurrentValue;
        var changed = new List<string>();
        void Diff(string name, string? a, string? b) { if (!string.Equals(a ?? "", b ?? "", StringComparison.Ordinal)) changed.Add(name); }
        Diff("mode", before.Mode, mode); Diff("host", before.Smtp.Host, host); Diff("port", before.Smtp.Port.ToString(), port.ToString());
        Diff("security", before.Smtp.Security, security); Diff("username", before.Smtp.Username, username);
        Diff("fromAddress", before.FromAddress, from); Diff("fromName", before.FromName, fromName); Diff("defaultTo", before.DefaultTo, defaultTo);
        Diff("cc", before.Cc, cc); Diff("redirectAllTo", before.RedirectAllTo, redirect);
        if (before.SendApplicantConfirmation != body.SendApplicantConfirmation) changed.Add("sendApplicantConfirmation");
        if (before.SendEnquirerConfirmation != body.SendEnquirerConfirmation) changed.Add("sendEnquirerConfirmation");
        if (body.ClearPassword) changed.Add("password cleared");
        else if (!string.IsNullOrEmpty(body.Password)) changed.Add("password changed");

        var actor = AuthRoles.Actor(User);
        var values = new StoredMailSettings(mode!, host, port, security!, username, from, fromName, defaultTo,
            cc.Length == 0 ? null : cc, redirect.Length == 0 ? null : redirect, body.SendApplicantConfirmation, null, body.SendEnquirerConfirmation);
        await store.SaveAsync(db, values, body.ClearPassword ? null : body.Password, body.ClearPassword, actor, ct);

        db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "mail.settings", Target = "email", Detail = changed.Count == 0 ? "saved without changes" : "changed: " + string.Join(", ", changed) });
        await db.SaveChangesAsync(ct);
        return Ok(await ViewAsync(ct));
    }

    public class SendTestRequest { public string? To { get; set; } }

    /// <summary>Sends one real message right now with the saved settings and reports the real (sanitised) outcome.</summary>
    [HttpPost("test")]
    public async Task<ActionResult> Test([FromBody] SendTestRequest? body, CancellationToken ct)
    {
        var o = mail.CurrentValue;
        var to = (body?.To ?? "").Trim();
        if (to.Length == 0) to = User.FindFirst(AuthRoles.EmailClaim)?.Value ?? "";
        if (!IsSingleAddress(to)) return BadRequest(new { error = "Enter a valid recipient address for the test email." });

        var actor = AuthRoles.Actor(User);
        var t = MailTemplates.Test(User.Identity?.Name ?? actor);
        var message = new OutboxMessage { Kind = "test", To = to, Subject = t.subject, TextBody = t.text, HtmlBody = t.html };
        string? error = null, detail = null;
        string[] actualTo = [to];
        var sender = senders.FirstOrDefault(s => s.Name.Equals(o.Mode, StringComparison.OrdinalIgnoreCase));
        if (o.Mode.Equals("Off", StringComparison.OrdinalIgnoreCase)) error = "The mode is Off, so no email is delivered. Choose SMTP and save first.";
        else if (sender == null) error = $"Unknown mode '{o.Mode}'.";
        else
        {
            try
            {
                var mime = MailComposer.Build(message, o, null);
                actualTo = mime.To.Mailboxes.Select(m => m.Address).ToArray();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, o.Smtp.TimeoutSeconds) + 10));
                detail = MailErrors.Redact(await sender.SendAsync(mime, timeout.Token), o.Smtp.Password);
            }
            catch (Exception ex)
            {
                error = MailErrors.Describe(ex, o.Smtp.Host, o.Smtp.Port, o.Smtp.Password);
                log.LogWarning("Test email via {Mode} failed: {Error}", o.Mode, error);
            }
        }

        db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "mail.test", Target = to, Detail = error == null ? $"sent via {o.Mode}" : "failed: " + error });
        await db.SaveChangesAsync(CancellationToken.None);
        return Ok(new
        {
            ok = error == null,
            mode = o.Mode,
            to = actualTo,
            redirected = !string.IsNullOrWhiteSpace(o.RedirectAllTo),
            detail,
            error,
            note = error == null && o.Mode.Equals("Pickup", StringComparison.OrdinalIgnoreCase) ? "Pickup mode: the message was saved as a file on the server, not sent." : null
        });
    }

    private static bool IsSingleAddress(string s) =>
        s.Length is > 0 and <= 254 && !s.Any(char.IsControl) && !s.Contains(';') && !s.Contains(',') && MailboxAddress.TryParse(s, out var a) && a.Address.Contains('@');

    private static bool IsAddressList(string s, bool required)
    {
        if (s.Length == 0) return !required;
        if (s.Length > 1000 || s.Any(char.IsControl)) return false;
        var parts = MailComposer.SplitAddresses(s).ToList();
        return parts.Count > 0 && parts.All(IsSingleAddress);
    }
}
