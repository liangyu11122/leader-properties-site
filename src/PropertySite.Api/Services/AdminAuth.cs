using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

public static class PasswordHasher
{
    private const string Prefix = "PBKDF2-SHA256";
    private const int Iterations = 210_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[2]), iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}

/// <summary>
/// Resolves the single admin account. Password comes from Admin:PasswordHash or Admin:Password (user-secrets / env vars).
/// In Development only, when neither is set, a random password is generated once, printed to the log and kept in App_Data.
/// Outside Development with no password configured, login is disabled.
/// </summary>
public class AdminCredentials
{
    private readonly string? _hash;
    private readonly string? _plain;

    public string Username { get; }
    public bool Enabled => _hash != null || _plain != null;
    public bool IsGeneratedDevPassword { get; }

    public AdminCredentials(IOptions<AdminOptions> options, IHostEnvironment env, DataPaths paths, ILogger<AdminCredentials> log)
    {
        var o = options.Value;
        Username = string.IsNullOrWhiteSpace(o.Username) ? "admin" : o.Username.Trim();
        if (!string.IsNullOrEmpty(o.PasswordHash)) _hash = o.PasswordHash;
        else if (!string.IsNullOrEmpty(o.Password))
        {
            if (!env.IsDevelopment() && IsWeak(o.Password))
                log.LogWarning("Admin login is DISABLED: Admin:Password is too weak for a non-Development environment (min 10 characters, not a common password). Use Admin:PasswordHash or a stronger password.");
            else _plain = o.Password;
        }
        else if (env.IsDevelopment())
        {
            var file = Path.Combine(paths.Root, "dev-admin-password.txt");
            if (File.Exists(file)) _plain = File.ReadAllText(file).Trim();
            if (string.IsNullOrEmpty(_plain))
            {
                _plain = Convert.ToHexString(RandomNumberGenerator.GetBytes(9)).ToLowerInvariant();
                File.WriteAllText(file, _plain);
            }
            IsGeneratedDevPassword = true;
            log.LogWarning("DEV-ONLY admin login: username '{User}', password '{Password}' (stored in {File}). Set Admin:PasswordHash for real use.", Username, _plain, file);
        }
        else log.LogWarning("Admin login is DISABLED: set Admin:PasswordHash (or Admin:Password) to enable it.");
    }

    private static readonly string[] CommonPasswords = ["admin", "password", "changeme", "letmein", "123456", "qwerty"];

    public static bool IsWeak(string password) =>
        password.Length < 10 || CommonPasswords.Any(c => password.Contains(c, StringComparison.OrdinalIgnoreCase));

    public bool Verify(string? username, string? password)
    {
        if (!Enabled) return false;
        // Evaluate both checks so timing doesn't reveal which one failed.
        var userOk = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(username ?? ""), Encoding.UTF8.GetBytes(Username));
        var pwd = password ?? "";
        var passOk = _hash != null
            ? PasswordHasher.Verify(pwd, _hash)
            : CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(pwd)), SHA256.HashData(Encoding.UTF8.GetBytes(_plain!)));
        return userOk && passOk;
    }
}

/// <summary>In-memory failed-login lockout, keyed by client IP and by username.</summary>
public class LoginThrottle(IOptions<AdminOptions> options, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private sealed class Entry { public int Failures; public DateTimeOffset? LockedUntil; public DateTimeOffset Last; }

    /// <summary>Remaining lockout time for any of the keys, or null if login may proceed.</summary>
    public TimeSpan? RetryAfter(params string[] keys)
    {
        var now = _clock.GetUtcNow();
        TimeSpan? max = null;
        foreach (var k in keys)
            if (_entries.TryGetValue(k, out var e) && e.LockedUntil is { } until && until > now && (max is null || until - now > max)) max = until - now;
        return max;
    }

    public void Failure(params string[] keys)
    {
        var o = options.Value;
        var now = _clock.GetUtcNow();
        foreach (var k in keys)
        {
            var e = _entries.GetOrAdd(k, _ => new Entry());
            lock (e)
            {
                if (e.LockedUntil is { } u && u <= now) { e.LockedUntil = null; e.Failures = 0; }
                e.Failures++; e.Last = now;
                if (e.Failures >= Math.Max(1, o.MaxFailedAttempts)) e.LockedUntil = now.AddMinutes(Math.Max(1, o.LockoutMinutes));
            }
        }
    }

    public void Success(params string[] keys)
    {
        foreach (var k in keys) _entries.TryRemove(k, out _);
    }
}

/// <summary>Authenticates machine callers that send the configured X-Admin-Key header.</summary>
public class ApiKeyAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IOptions<AdminOptions> admin)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Admin-Key", out var provided)) return Task.FromResult(AuthenticateResult.NoResult());
        var key = admin.Value.ApiKey;
        if (string.IsNullOrEmpty(key)) return Task.FromResult(AuthenticateResult.Fail("API key access is not enabled."));
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(provided.ToString())), SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        if (!ok) return Task.FromResult(AuthenticateResult.Fail("Invalid X-Admin-Key."));
        var identity = new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.Name, "api-key"), new(System.Security.Claims.ClaimTypes.Role, AuthRoles.Admin)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new System.Security.Claims.ClaimsPrincipal(identity), SchemeName)));
    }
}

public static class AuthRoles
{
    public const string Admin = "Admin";
    public const string Agent = "Agent";
    /// <summary>Administrators, signed in with the cookie or the machine X-Admin-Key.</summary>
    public const string Policy = "Admin";
    /// <summary>Administrators and agents (cookie or X-Admin-Key): the day-to-day tools, e.g. Sync now.</summary>
    public const string Staff = "Staff";
    /// <summary>Administrators signed in as a person. The X-Admin-Key is never accepted (Settings, Users).</summary>
    public const string HumanAdmin = "HumanAdmin";
    public const string CookieScheme = "Cookies";

    public const string StampClaim = "ps_stamp";
    public const string LegacyClaim = "ps_legacy";
    public const string MustChangeClaim = "ps_pwd_change";
    public const string EmailClaim = System.Security.Claims.ClaimTypes.Email;

    public static bool MustChangePassword(System.Security.Claims.ClaimsPrincipal user) => user.HasClaim(MustChangeClaim, "1");

    public static void AddPolicies(Microsoft.AspNetCore.Authorization.AuthorizationOptions o)
    {
        static bool NoPendingPasswordChange(Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext c) => !MustChangePassword(c.User);
        o.AddPolicy(Policy, p => p.AddAuthenticationSchemes(CookieScheme, ApiKeyAuthHandler.SchemeName).RequireRole(Admin).RequireAssertion(NoPendingPasswordChange));
        o.AddPolicy(Staff, p => p.AddAuthenticationSchemes(CookieScheme, ApiKeyAuthHandler.SchemeName).RequireRole(Admin, Agent).RequireAssertion(NoPendingPasswordChange));
        o.AddPolicy(HumanAdmin, p => p.AddAuthenticationSchemes(CookieScheme).RequireRole(Admin).RequireAssertion(NoPendingPasswordChange));
    }

    public static System.Security.Claims.ClaimsPrincipal PrincipalFor(PropertySite.Api.Domain.StaffUser user)
    {
        var claims = new List<System.Security.Claims.Claim>
        {
            new(System.Security.Claims.ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(System.Security.Claims.ClaimTypes.Name, user.DisplayName),
            new(EmailClaim, user.Email),
            new(System.Security.Claims.ClaimTypes.Role, user.Role),
            new(StampClaim, user.SecurityStamp)
        };
        if (user.MustChangePassword) claims.Add(new(MustChangeClaim, "1"));
        return new(new System.Security.Claims.ClaimsIdentity(claims, CookieScheme));
    }

    public static System.Security.Claims.ClaimsPrincipal LegacyPrincipal(string username) =>
        new(new System.Security.Claims.ClaimsIdentity(
        [
            new(System.Security.Claims.ClaimTypes.NameIdentifier, "legacy"),
            new(System.Security.Claims.ClaimTypes.Name, username),
            new(System.Security.Claims.ClaimTypes.Role, Admin),
            new(LegacyClaim, "1")
        ], CookieScheme));

    /// <summary>Name to record in the audit log for the signed-in person.</summary>
    public static string Actor(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst(EmailClaim)?.Value ?? user.Identity?.Name ?? "unknown";
}

/// <summary>
/// Runs on every request that carries the staff cookie: a disabled user, a changed role/password (new security stamp) or a removed
/// account ends the session immediately instead of at cookie expiry. The shared config admin stops working in non-Development
/// environments as soon as a real administrator account exists.
/// </summary>
public static class StaffCookieValidator
{
    public static async Task ValidateAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext ctx)
    {
        var sp = ctx.HttpContext.RequestServices;
        var accounts = sp.GetRequiredService<StaffAccounts>();
        var identity = ctx.Principal?.Identity as System.Security.Claims.ClaimsIdentity;
        var valid = false;

        if (identity != null && ctx.Principal!.HasClaim(AuthRoles.LegacyClaim, "1"))
        {
            valid = sp.GetRequiredService<AdminCredentials>().Enabled
                && await StaffAccounts.SharedLoginAllowedAsync(sp.GetRequiredService<IHostEnvironment>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PropertySite.Api.Options.AdminOptions>>().Value, accounts);
        }
        else if (identity != null && int.TryParse(ctx.Principal!.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id))
        {
            var user = await sp.GetRequiredService<PropertySite.Api.Data.AppDbContext>().StaffUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (user is { IsActive: true } && user.SecurityStamp == ctx.Principal.FindFirst(AuthRoles.StampClaim)?.Value)
            {
                valid = true;
                if (identity.FindFirst(System.Security.Claims.ClaimTypes.Name) is { } n && n.Value != user.DisplayName)
                {
                    identity.RemoveClaim(n);
                    identity.AddClaim(new(System.Security.Claims.ClaimTypes.Name, user.DisplayName));
                }
                if (user.MustChangePassword && !identity.HasClaim(AuthRoles.MustChangeClaim, "1")) identity.AddClaim(new(AuthRoles.MustChangeClaim, "1"));
            }
        }

        if (!valid)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(AuthRoles.CookieScheme);
        }
    }
}

