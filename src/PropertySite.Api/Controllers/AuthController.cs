using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

/// <summary>
/// CSRF protection for unsafe methods: the SPA echoes the token from /api/auth/me in the X-CSRF-TOKEN header
/// (the matching cookie is HttpOnly + SameSite=Strict). Machine callers authenticated by X-Admin-Key are exempt.
/// </summary>
public class CsrfProtectAttribute : ActionFilterAttribute
{
    public override async Task OnActionExecutionAsync(ActionExecutingContext ctx, ActionExecutionDelegate next)
    {
        var http = ctx.HttpContext;
        var safe = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method);
        if (!safe && !http.User.Identities.Any(i => i.AuthenticationType == ApiKeyAuthHandler.SchemeName))
        {
            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException)
            {
                ctx.Result = new ObjectResult(new { error = "Invalid or missing CSRF token. Reload the page and try again." }) { StatusCode = 400 };
                return;
            }
        }
        await next();
    }
}

public record LoginRequest(string? Username, string? Password);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public static class SessionDescription
{
    /// <summary>What the SPA needs to know about the signed-in person. Guests get role "guest".</summary>
    public static object Describe(HttpContext http, IAntiforgery antiforgery, ClaimsPrincipal user)
    {
        // Tokens are bound to the identity, so issue one for the principal we are about to report.
        http.User = user;
        var token = antiforgery.GetAndStoreTokens(http).RequestToken;
        var admin = user.Identity?.IsAuthenticated == true && user.IsInRole(AuthRoles.Admin);
        var agent = user.Identity?.IsAuthenticated == true && user.IsInRole(AuthRoles.Agent);
        var signedIn = admin || agent;
        return new
        {
            isAuthenticated = signedIn,
            role = admin ? "admin" : agent ? "agent" : "guest",
            username = signedIn ? user.Identity!.Name : null,
            displayName = signedIn ? user.Identity!.Name : null,
            email = signedIn ? user.FindFirst(AuthRoles.EmailClaim)?.Value : null,
            mustChangePassword = signedIn && AuthRoles.MustChangePassword(user),
            csrfToken = token
        };
    }

    public static Task SignInAsync(HttpContext http, ClaimsPrincipal principal, int sessionHours) =>
        http.SignInAsync(AuthRoles.CookieScheme, principal,
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(Math.Max(1, sessionHours)) });
}

[ApiController]
[Route("api/auth")]
[CsrfProtect]
public class AuthController(AdminCredentials credentials, StaffAccounts accounts, AppDbContext db, IHostEnvironment env,
    LoginThrottle throttle, IAntiforgery antiforgery, IOptions<AdminOptions> options) : ControllerBase
{
    /// <summary>Who am I? Guests get role "guest". Also hands out the CSRF token the SPA must send on POST/PUT/DELETE.</summary>
    [HttpGet("me")]
    public object Me() => SessionDescription.Describe(HttpContext, antiforgery, User);

    [HttpPost("login")]
    public async Task<ActionResult> Login([FromBody] LoginRequest body)
    {
        var identifier = (body.Username ?? "").Trim();
        if (!credentials.Enabled && !await db.StaffUsers.AnyAsync())
            return StatusCode(503, new { error = "Staff login is not configured on this server." });

        var ipKey = "ip:" + (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        var userKey = "user:" + identifier.ToLowerInvariant();
        if (throttle.RetryAfter(ipKey, userKey) is { } wait)
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
            return StatusCode(429, new { error = $"Too many failed attempts. Try again in {Math.Ceiling(wait.TotalMinutes)} minute(s)." });
        }

        ClaimsPrincipal? principal = null;
        var user = await accounts.FindByEmailAsync(identifier);
        if (user != null)
        {
            if (PasswordHasher.Verify(body.Password ?? "", user.PasswordHash) && user.IsActive)
            {
                user.LastLoginUtc = DateTime.UtcNow;
                await db.SaveChangesAsync();
                principal = AuthRoles.PrincipalFor(user);
            }
        }
        else
        {
            StaffAccounts.BurnPasswordCheck(body.Password);
            // The shared config admin keeps working in Development and until the first real administrator exists.
            if (credentials.Verify(identifier, body.Password) && await StaffAccounts.SharedLoginAllowedAsync(env, options.Value, accounts))
                principal = AuthRoles.LegacyPrincipal(credentials.Username);
        }

        if (principal == null)
        {
            throttle.Failure(ipKey, userKey);
            await Task.Delay(300);
            return Unauthorized(new { error = "Invalid email or password." });
        }

        throttle.Success(ipKey, userKey);
        await SessionDescription.SignInAsync(HttpContext, principal, options.Value.SessionHours);
        return Ok(SessionDescription.Describe(HttpContext, antiforgery, principal));
    }

    [HttpPost("logout")]
    public async Task<ActionResult> Logout()
    {
        await HttpContext.SignOutAsync(AuthRoles.CookieScheme);
        return Ok(SessionDescription.Describe(HttpContext, antiforgery, new ClaimsPrincipal(new ClaimsIdentity())));
    }

    /// <summary>Signed-in people change their own password; also the only call allowed while a temporary password is still in use.</summary>
    [HttpPost("change-password")]
    [Authorize(AuthenticationSchemes = AuthRoles.CookieScheme)]
    public async Task<ActionResult> ChangePassword([FromBody] ChangePasswordRequest body)
    {
        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) || await db.StaffUsers.FindAsync(id) is not { } user)
            return BadRequest(new { error = "This account's password is managed by the server configuration." });

        var key = "pw:" + id;
        if (throttle.RetryAfter(key) is { } wait)
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
            return StatusCode(429, new { error = $"Too many failed attempts. Try again in {Math.Ceiling(wait.TotalMinutes)} minute(s)." });
        }
        if (!PasswordHasher.Verify(body.CurrentPassword ?? "", user.PasswordHash))
        {
            throttle.Failure(key);
            await Task.Delay(300);
            return BadRequest(new { error = "The current password is not correct." });
        }
        throttle.Success(key);
        if (body.NewPassword == body.CurrentPassword) return BadRequest(new { error = "Choose a password you have not used just now." });

        var result = await accounts.ChangeOwnPasswordAsync(user, body.NewPassword ?? "");
        if (!result.Ok) return BadRequest(new { error = result.Error });

        var principal = AuthRoles.PrincipalFor(user);
        await SessionDescription.SignInAsync(HttpContext, principal, options.Value.SessionHours);
        return Ok(SessionDescription.Describe(HttpContext, antiforgery, principal));
    }
}
