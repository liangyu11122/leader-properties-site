namespace PropertySite.Api.Domain;

/// <summary>Website enquiry (property / agent / contact form). Stored for follow-up; hook email/CRM forwarding in EnquiriesController.</summary>
public class Enquiry
{
    public int Id { get; set; }
    /// <summary>property | agent | contact</summary>
    public string Kind { get; set; } = "contact";
    public string? PropertyExternalId { get; set; }
    public string? AgentRef { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Phone { get; set; }
    public string Message { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
