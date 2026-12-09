using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;

namespace PropertySite.Api.Services;

public record AccountResult(bool Ok, string? Error = null, int Status = 400, StaffUser? User = null, string? TemporaryPassword = null)
{
    public static AccountResult Fail(string error, int status = 400) => new(false, error, status);
}

/// <summary>Staff accounts: creation, role/active changes, password handling and the audit trail. One writer at a time keeps the last-admin rule race free.</summary>
public class StaffAccounts(AppDbContext db)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Lazy<string> DummyHash = new(() => PasswordHasher.Hash("not-a-real-password-for-timing"));
    public const int MaxPasswordLength = 128;
    private const string TempAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static bool IsValidEmail(string email)
    {
        if (email.Length is < 3 or > 254) return false;
        try { return MailAddress.TryCreate(email, out var a) && a.Address == email && a.Host.Contains('.'); }
        catch (FormatException) { return false; }
    }

    /// <summary>Null when the password is acceptable.</summary>
    public static string? PasswordProblem(string? password, string? email = null)
    {
        if (string.IsNullOrEmpty(password)) return "Enter a password.";
        if (password.Length > MaxPasswordLength) return $"The password must be at most {MaxPasswordLength} characters.";
        if (AdminCredentials.IsWeak(password)) return "Choose a stronger password: at least 10 characters and nothing obvious such as \"password\".";
        if (!string.IsNullOrEmpty(email) && password.Contains(email, StringComparison.OrdinalIgnoreCase)) return "The password must not contain the email address.";
        return null;
    }

    public static string NewTemporaryPassword()
    {
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++) chars[i] = TempAlphabet[RandomNumberGenerator.GetInt32(TempAlphabet.Length)];
        return new string(chars);
    }

    /// <summary>Burns the same time as a real check so an unknown email is not distinguishable from a wrong password.</summary>
    public static void BurnPasswordCheck(string? password) => PasswordHasher.Verify(password ?? "", DummyHash.Value);

    public Task<bool> AnyActiveAdminAsync(CancellationToken ct = default) =>
        db.StaffUsers.AnyAsync(u => u.IsActive && u.Role == StaffRoles.Admin, ct);

    /// <summary>The shared Admin:* login works in Development and until the first real administrator exists (or when explicitly kept for tests).</summary>
    public static async Task<bool> SharedLoginAllowedAsync(Microsoft.Extensions.Hosting.IHostEnvironment env, PropertySite.Api.Options.AdminOptions options, StaffAccounts accounts) =>
        env.IsDevelopment() || options.SharedLoginAlongsideAccounts || !await accounts.AnyActiveAdminAsync();

    public Task<StaffUser?> FindByEmailAsync(string? email, CancellationToken ct = default)
    {
        var e = NormalizeEmail(email);
        return db.StaffUsers.FirstOrDefaultAsync(u => u.Email == e, ct);
    }

    public async Task AuditAsync(string actor, string action, string? target = null, string? detail = null, CancellationToken ct = default)
    {
        db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = action, Target = target, Detail = detail });
        await db.SaveChangesAsync(ct);
    }

    public async Task<AccountResult> CreateAsync(string actor, string? displayName, string? email, string? role, string password, bool mustChange, CancellationToken ct = default, bool onlyIfNoAdmin = false)
    {
        var name = (displayName ?? "").Trim();
        var mail = NormalizeEmail(email);
        var normalizedRole = StaffRoles.Normalize(role);
        if (name.Length is 0 or > 80) return AccountResult.Fail("Enter a name (up to 80 characters).");
        if (!IsValidEmail(mail)) return AccountResult.Fail("Enter a valid email address.");
        if (normalizedRole == null) return AccountResult.Fail("Role must be Admin or Agent.");
        if (PasswordProblem(password, mail) is { } problem) return AccountResult.Fail(problem);

        await Gate.WaitAsync(ct);
        try
        {
            if (onlyIfNoAdmin && await AnyActiveAdminAsync(ct)) return AccountResult.Fail("Not found.", 404);
            if (await db.StaffUsers.AnyAsync(u => u.Email == mail, ct)) return AccountResult.Fail("A user with that email already exists.", 409);
            var user = new StaffUser
            {
                Email = mail, DisplayName = name, Role = normalizedRole, IsActive = true, MustChangePassword = mustChange,
                PasswordHash = PasswordHasher.Hash(password)
            };
            db.StaffUsers.Add(user);
            db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = onlyIfNoAdmin ? "setup.first-admin" : "user.create", Target = mail, Detail = $"role={normalizedRole}" });
            await db.SaveChangesAsync(ct);
            return new AccountResult(true, User: user);
        }
        finally { Gate.Release(); }
    }

    /// <summary>The very first administrator. Succeeds only while no active admin exists.</summary>
    public Task<AccountResult> CreateFirstAdminAsync(string? displayName, string? email, string password, CancellationToken ct = default) =>
        CreateAsync("setup", displayName, email, StaffRoles.Admin, password, mustChange: false, ct, onlyIfNoAdmin: true);

    public async Task<AccountResult> UpdateAsync(string actor, int id, string? displayName, string? role, bool? isActive, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var user = await db.StaffUsers.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user == null) return AccountResult.Fail("User not found.", 404);
            var name = displayName == null ? user.DisplayName : displayName.Trim();
            var newRole = role == null ? user.Role : StaffRoles.Normalize(role);
            var active = isActive ?? user.IsActive;
            if (name.Length is 0 or > 80) return AccountResult.Fail("Enter a name (up to 80 characters).");
            if (newRole == null) return AccountResult.Fail("Role must be Admin or Agent.");

            var losesAdmin = user.IsActive && user.Role == StaffRoles.Admin && (!active || newRole != StaffRoles.Admin);
            if (losesAdmin && !await db.StaffUsers.AnyAsync(u => u.Id != id && u.IsActive && u.Role == StaffRoles.Admin, ct))
                return AccountResult.Fail("There must always be at least one active administrator.", 409);

            var changes = new List<string>();
            if (name != user.DisplayName) changes.Add("displayName");
            if (newRole != user.Role) changes.Add($"role={newRole}");
            if (active != user.IsActive) changes.Add(active ? "enabled" : "disabled");
            user.DisplayName = name; user.Role = newRole; user.IsActive = active;
            if (changes.Any(c => c.StartsWith("role") || c is "enabled" or "disabled")) user.SecurityStamp = Guid.NewGuid().ToString("N");
            if (changes.Count > 0)
                db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "user.update", Target = user.Email, Detail = string.Join(", ", changes) });
            await db.SaveChangesAsync(ct);
            return new AccountResult(true, User: user);
        }
        finally { Gate.Release(); }
    }

    public async Task<AccountResult> ResetPasswordAsync(string actor, int id, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var user = await db.StaffUsers.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user == null) return AccountResult.Fail("User not found.", 404);
            var temp = NewTemporaryPassword();
            user.PasswordHash = PasswordHasher.Hash(temp);
            user.MustChangePassword = true;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            db.AuditEntries.Add(new AuditEntry { Actor = actor, Action = "user.reset-password", Target = user.Email });
            await db.SaveChangesAsync(ct);
            return new AccountResult(true, User: user, TemporaryPassword: temp);
        }
        finally { Gate.Release(); }
    }

    public async Task<AccountResult> ChangeOwnPasswordAsync(StaffUser user, string newPassword, CancellationToken ct = default)
    {
        if (PasswordProblem(newPassword, user.Email) is { } problem) return AccountResult.Fail(problem);
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        db.AuditEntries.Add(new AuditEntry { Actor = user.Email, Action = "user.change-password", Target = user.Email });
        await db.SaveChangesAsync(ct);
        return new AccountResult(true, User: user);
    }
}
