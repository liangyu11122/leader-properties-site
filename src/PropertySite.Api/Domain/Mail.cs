namespace PropertySite.Api.Domain;

public static class OutboxStatus
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
}

/// <summary>An email waiting to be (or already) sent. Attachment bytes live on disk under App_Data/outbox/attachments (never in the DB or wwwroot).</summary>
public class OutboxMessage
{
    public int Id { get; set; }
    /// <summary>enquiry | application | test</summary>
    public string Kind { get; set; } = "enquiry";
    public string? RelatedReference { get; set; }
    /// <summary>Semicolon separated intended recipients.</summary>
    public string To { get; set; } = "";
    public string? Cc { get; set; }
    public string? ReplyTo { get; set; }
    public string? ReplyToName { get; set; }
    public string Subject { get; set; } = "";
    public string TextBody { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    /// <summary>JSON list of <see cref="OutboxAttachment"/>.</summary>
    public string AttachmentsJson { get; set; } = "[]";
    /// <summary>Sub-folder of the attachment store that holds this message's files.</summary>
    public string? AttachmentFolder { get; set; }
    public string Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? SentUtc { get; set; }
    /// <summary>How the message was delivered: Smtp or Pickup.</summary>
    public string? DeliveredVia { get; set; }
}

public record OutboxAttachment(string FileName, string StoredName, string ContentType, long Size);

/// <summary>A rental application submitted from the website. Documents are only emailed; just their metadata is kept here.</summary>
public class RentalApplication
{
    public int Id { get; set; }
    public string Reference { get; set; } = "";
    public int PropertyId { get; set; }
    public string PropertyAddress { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Mobile { get; set; } = "";
    public DateOnly? MoveInDate { get; set; }
    public string? LeaseTerm { get; set; }
    public int Adults { get; set; }
    public int Children { get; set; }
    public bool HasPets { get; set; }
    public string? PetDetails { get; set; }
    public string? CurrentAddress { get; set; }
    public string? EmploymentStatus { get; set; }
    public string? Employer { get; set; }
    public decimal? WeeklyIncome { get; set; }
    public bool? HasInspected { get; set; }
    public DateOnly? InspectedOn { get; set; }
    public string? Notes { get; set; }
    public bool PrivacyAccepted { get; set; }
    /// <summary>JSON list of {name,size,sha256}.</summary>
    public string AttachmentsJson { get; set; } = "[]";
    public int? OutboxMessageId { get; set; }
    public OutboxMessage? Outbox { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
