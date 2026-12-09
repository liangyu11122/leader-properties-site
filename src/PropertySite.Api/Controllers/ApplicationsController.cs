using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Mail;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public class ApplicationForm
{
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? MoveInDate { get; set; }
    public string? LeaseTerm { get; set; }
    public int Adults { get; set; } = 1;
    public int Children { get; set; }
    public bool HasPets { get; set; }
    public string? PetDetails { get; set; }
    public string? CurrentAddress { get; set; }
    public string? EmploymentStatus { get; set; }
    public string? Employer { get; set; }
    public decimal? WeeklyIncome { get; set; }
    public bool? HasInspected { get; set; }
    public string? InspectedOn { get; set; }
    public string? Notes { get; set; }
    public bool PrivacyAccepted { get; set; }
    /// <summary>Honeypot: real users never see or fill this field.</summary>
    public string? Website { get; set; }
    public IFormFileCollection? Documents { get; set; }
}

[ApiController]
[Route("api/properties/{id:int}/applications")]
public class ApplicationsController(
    AppDbContext db, OutboxService outbox, IOptionsMonitor<MailOptions> mail, IOptions<ApplicationOptions> appOptions,
    IHttpClientFactory http, ILogger<ApplicationsController> log) : ControllerBase
{
    private const long BodyLimit = 40L * 1024 * 1024;

    [HttpPost]
    [EnableRateLimiting("applications")]
    [RequestSizeLimit(BodyLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = BodyLimit, ValueCountLimit = 80)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Create(int id, [FromForm] ApplicationForm f, CancellationToken ct)
    {
        var opt = appOptions.Value;
        var m = mail.CurrentValue;

        // bots fill the hidden field; pretend it worked and keep nothing
        if (!string.IsNullOrWhiteSpace(f.Website)) return Accepted(new { reference = "APP-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant() });

        var p = await db.Properties.Include(x => x.Agents).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p == null) return NotFound(new { error = "Property not found." });
        if (p.ListingType != ListingType.Rent || p.Status != ListingStatus.Current)
            return Conflict(new { error = "Applications are only accepted for current rental listings." });

        var errors = new Dictionary<string, string>();
        var name = (f.FullName ?? "").Trim();
        var email = (f.Email ?? "").Trim();
        var mobile = (f.Mobile ?? "").Trim();
        if (name.Length < 2 || name.Length > 120) errors["fullName"] = "Please enter your full name.";
        if (email.Length > 200 || !MimeKit.MailboxAddress.TryParse(email, out var parsed) || !email.Contains('@') || parsed.Address != email) errors["email"] = "Please enter a valid email address.";
        if (mobile.Length < 6 || mobile.Length > 30 || mobile.Any(c => !(char.IsDigit(c) || c is ' ' or '+' or '-' or '(' or ')'))) errors["mobile"] = "Please enter a valid mobile number.";
        if (!f.PrivacyAccepted) errors["privacyAccepted"] = "You must accept the privacy collection notice.";
        if (f.Adults is < 1 or > 20) errors["adults"] = "Adults must be between 1 and 20.";
        if (f.Children is < 0 or > 20) errors["children"] = "Children must be between 0 and 20.";
        var moveIn = ParseDate(f.MoveInDate, "moveInDate", errors);
        var inspected = ParseDate(f.InspectedOn, "inspectedOn", errors);
        foreach (var (k, v, max) in new[] { ("notes", f.Notes, 4000), ("petDetails", f.PetDetails, 500), ("currentAddress", f.CurrentAddress, 300), ("employer", f.Employer, 200), ("employmentStatus", f.EmploymentStatus, 100), ("leaseTerm", f.LeaseTerm, 50) })
            if (v != null && v.Length > max) errors[k] = $"Too long (max {max} characters).";
        if (f.WeeklyIncome is < 0 or > 10_000_000) errors["weeklyIncome"] = "Please enter a valid weekly income.";

        var files = f.Documents?.ToList() ?? new();
        if (files.Count > opt.MaxFiles) errors["documents"] = $"You can attach at most {opt.MaxFiles} files.";
        var uploads = new List<ValidatedUpload>();
        if (!errors.ContainsKey("documents"))
        {
            long total = 0;
            foreach (var file in files)
            {
                if (file.Length > opt.MaxFileBytes) { errors["documents"] = $"'{UploadValidator.SafeFileName(file.FileName)}' is larger than {opt.MaxFileBytes / 1024 / 1024} MB."; break; }
                total += file.Length;
                if (total > opt.MaxTotalBytes) { errors["documents"] = $"Files may total at most {opt.MaxTotalBytes / 1024 / 1024} MB."; break; }
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                var (ok, err) = UploadValidator.Validate(file.FileName, ms.ToArray(), opt);
                if (ok == null) { errors["documents"] = err!; break; }
                uploads.Add(ok);
            }
        }

        if (errors.Count > 0) return BadRequest(new { error = "Please check the highlighted fields.", errors });
        if (!await VerifyCaptchaAsync(opt, Request.Form["cf-turnstile-response"].ToString(), ct))
            return BadRequest(new { error = "CAPTCHA verification failed. Please try again.", errors = new Dictionary<string, string>() });

        // unique, hard to guess reference
        var reference = $"APP-{DateTime.UtcNow:yyyyMMdd}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3))}";
        var address = PropertyMapper.FullAddress(p);
        var app = new RentalApplication
        {
            Reference = reference, PropertyId = p.Id, PropertyAddress = address, FullName = name, Email = email, Mobile = mobile,
            MoveInDate = moveIn, LeaseTerm = Clean(f.LeaseTerm), Adults = f.Adults, Children = f.Children,
            HasPets = f.HasPets, PetDetails = f.HasPets ? Clean(f.PetDetails) : null, CurrentAddress = Clean(f.CurrentAddress),
            EmploymentStatus = Clean(f.EmploymentStatus), Employer = Clean(f.Employer), WeeklyIncome = f.WeeklyIncome,
            HasInspected = f.HasInspected, InspectedOn = inspected, Notes = Clean(f.Notes), PrivacyAccepted = true,
            AttachmentsJson = JsonSerializer.Serialize(uploads.Select(u => new { name = u.SafeName, size = u.Content.Length, sha256 = u.Sha256 }))
        };

        var listingUrl = $"{m.PublicSiteUrl.TrimEnd('/')}/property/{p.Id}";
        var to = MailRouting.ForProperty(p, m);
        var attachments = uploads.Select(u => new PendingAttachment(u.SafeName, u.ContentType, u.Content)).ToList();
        var meta = attachments.Select(a => new OutboxAttachment(a.FileName, "", a.ContentType, a.Content.LongLength));
        var (subject, text, html) = MailTemplates.Application(app, p, listingUrl, meta);
        app.Outbox = outbox.Add("application", reference, to, subject, text, html, replyTo: email, replyToName: name, cc: m.Cc, attachments: attachments);
        if (m.SendApplicantConfirmation)
        {
            var c = MailTemplates.ApplicantConfirmation(app);
            outbox.Add("application-confirmation", reference, email, c.subject, c.text, c.html);
        }
        db.RentalApplications.Add(app);
        await db.SaveChangesAsync(ct);

        log.LogInformation("Rental application {Reference} for property {PropertyId} queued ({Files} document(s))", reference, p.Id, uploads.Count);
        return Accepted(new { reference });
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static DateOnly? ParseDate(string? s, string key, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", out var d)) return d;
        errors[key] = "Please enter a valid date.";
        return null;
    }

    private async Task<bool> VerifyCaptchaAsync(ApplicationOptions opt, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opt.TurnstileSecret)) return true;
        if (string.IsNullOrWhiteSpace(token)) return false;
        try
        {
            using var resp = await http.CreateClient().PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["secret"] = opt.TurnstileSecret, ["response"] = token, ["remoteip"] = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "" }), ct);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("success", out var s) && s.GetBoolean();
        }
        catch (Exception ex) { log.LogWarning(ex, "Turnstile verification failed"); return false; }
    }
}

public static class MailRouting
{
    /// <summary>The listing agent's email from the feed, else the configured default.</summary>
    public static string ForProperty(Property p, MailOptions m) =>
        p.Agents.Select(a => a.Email).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e) && MimeKit.MailboxAddress.TryParse(e, out _)) ?? m.DefaultTo;
}
