using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;
using PropertySite.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace PropertySite.Api.Controllers;

public class EnquiryRequest
{
    [Required] public string Kind { get; set; } = "contact";
    public string? PropertyId { get; set; }
    public string? AgentId { get; set; }
    [Required, StringLength(100)] public string FirstName { get; set; } = "";
    [StringLength(100)] public string LastName { get; set; } = "";
    [Required, EmailAddress, StringLength(200)] public string Email { get; set; } = "";
    [StringLength(50)] public string? Phone { get; set; }
    [Required, StringLength(4000)] public string Message { get; set; } = "";
}

[ApiController]
[Route("api")]
public class EnquiriesController(AppDbContext db, OutboxService outbox, IOptionsMonitor<MailOptions> mail, AgentDirectory agents, ILogger<EnquiriesController> log) : ControllerBase
{
    [HttpPost("enquiries")]
    public async Task<IActionResult> Create(EnquiryRequest r, CancellationToken ct)
    {
        var kind = r.Kind.ToLowerInvariant() is "property" or "agent" ? r.Kind.ToLowerInvariant() : "contact";
        var enquiry = new Enquiry
        {
            Kind = kind, PropertyExternalId = r.PropertyId, AgentRef = r.AgentId,
            FirstName = r.FirstName.Trim(), LastName = r.LastName.Trim(), Email = r.Email.Trim(),
            Phone = r.Phone?.Trim(), Message = r.Message.Trim()
        };
        db.Enquiries.Add(enquiry);

        // route to the listing agent (property enquiry) or the named agent, else the agency default address
        var m = mail.CurrentValue;
        string to = m.DefaultTo;
        string? address = null, agentName = null;
        if (kind == "property" && !string.IsNullOrWhiteSpace(r.PropertyId))
        {
            var p = await db.Properties.Include(x => x.Agents).FirstOrDefaultAsync(x => x.ExternalId == r.PropertyId, ct);
            if (p != null) { to = MailRouting.ForProperty(p, m); address = PropertyMapper.FullAddress(p); agentName = p.Agents.FirstOrDefault()?.Name; }
        }
        else if (kind == "agent" && !string.IsNullOrWhiteSpace(r.AgentId))
        {
            var a = await agents.FindAsync(r.AgentId, ct);
            if (a != null && MimeKit.MailboxAddress.TryParse(a.Email, out _)) { to = a.Email; agentName = a.Name; }
        }
        var mt = MailTemplates.Enquiry(enquiry, address, null, agentName);
        outbox.Add("enquiry", null, to, mt.subject, mt.text, mt.html, replyTo: enquiry.Email, replyToName: $"{enquiry.FirstName} {enquiry.LastName}".Trim(), cc: m.Cc);
        if (m.SendEnquirerConfirmation && await MayConfirmAsync(enquiry.Email, ct))
        {
            var c = MailTemplates.EnquiryConfirmation(enquiry, address);
            outbox.Add("enquiry-confirmation", null, enquiry.Email, c.subject, c.text, c.html);
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("New {Kind} enquiry from {Email}", kind, r.Email);
        return Accepted(new { ok = true });
    }

    /// <summary>The confirmation goes to an address a stranger typed, so it is throttled: a few per address and a cap per hour overall.</summary>
    private async Task<bool> MayConfirmAsync(string email, CancellationToken ct)
    {
        if (!MimeKit.MailboxAddress.TryParse(email, out var parsed) || !parsed.Address.Contains('@')) return false;
        var since = DateTime.UtcNow.AddHours(-1);
        var recent = db.OutboxMessages.Where(x => x.Kind == "enquiry-confirmation" && x.CreatedUtc >= since);
        if (await recent.CountAsync(ct) >= MaxConfirmationsPerHour) return false;
        var lower = email.Trim().ToLowerInvariant();
        return await recent.CountAsync(x => x.To.ToLower() == lower, ct) < MaxConfirmationsPerAddressPerHour;
    }

    public const int MaxConfirmationsPerHour = 60;
    public const int MaxConfirmationsPerAddressPerHour = 2;
}

[ApiController]
[Route("api/site")]
public class SiteController(IOptions<SiteOptions> site, AgentDirectory agents) : ControllerBase
{
    /// <summary>Site content: agency name, contact details and the agent directory (derived from the feed, see AgentDirectory).</summary>
    [HttpGet]
    public async Task<object> Get(CancellationToken ct) => new { site.Value.Name, site.Value.Contact, Team = await agents.BuildAsync(ct), site.Value.PreviewReadOnly };
}
