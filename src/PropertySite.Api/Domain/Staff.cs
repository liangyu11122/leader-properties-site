namespace PropertySite.Api.Domain;

public static class StaffRoles
{
    public const string Admin = "Admin";
    public const string Agent = "Agent";
    public static readonly string[] All = [Admin, Agent];

    public static string? Normalize(string? role) =>
        All.FirstOrDefault(r => r.Equals(role?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>A person who can sign in to the staff area. Emails are stored lower-case and are the login name.</summary>
public class StaffUser
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = StaffRoles.Agent;
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    /// <summary>Rotated whenever the role, active flag or password changes; open sessions with an older stamp stop working on their next request.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginUtc { get; set; }
}

/// <summary>Who changed what. Records field names and outcomes, never secret values.</summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public string? Detail { get; set; }
}
