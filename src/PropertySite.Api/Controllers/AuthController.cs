using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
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

[ApiController]
[Route("api/auth")]
[CsrfProtect]
public class AuthController(AdminCredentials credentials, LoginThrottle throttle, IAntiforgery antiforgery, IOptions<AdminOptions> options) : ControllerBase
{
    /// <summary>Who am I? Guests get role "guest". Also hands out the CSRF token the SPA must send on POST/PUT/DELETE.</summary>
    [HttpGet("me")]
    public object Me() => Describe(User);

    [HttpPost("login")]
    public async Task<ActionResult> Login([FromBody] LoginRequest body)
    {
        if (!credentials.Enabled)
            return StatusCode(503, new { error = "Staff login is not configured on this server." });

        var ipKey = "ip:" + (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        var userKey = "user:" + (body.Username ?? "").Trim().ToLowerInvariant();
        if (throttle.RetryAfter(ipKey, userKey) is { } wait)
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
            return StatusCode(429, new { error = $"Too many failed attempts. Try again in {Math.Ceiling(wait.TotalMinutes)} minute(s)." });
        }

        if (!credentials.Verify(body.Username?.Trim(), body.Password))
        {
            throttle.Failure(ipKey, userKey);
            await Task.Delay(300);
            return Unauthorized(new { error = "Invalid username or password." });
        }

        throttle.Success(ipKey, userKey);
        var identity = new ClaimsIdentity(
            [new(ClaimTypes.Name, credentials.Username), new(ClaimTypes.Role, AuthRoles.Admin)], AuthRoles.CookieScheme);
        var principal = new ClaimsPrincipal(identity);
        await HttpContext.SignInAsync(AuthRoles.CookieScheme, principal,
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(Math.Max(1, options.Value.SessionHours)) });
        return Ok(Describe(principal));
    }

    [HttpPost("logout")]
    public async Task<ActionResult> Logout()
    {
        await HttpContext.SignOutAsync(AuthRoles.CookieScheme);
        return Ok(Describe(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private object Describe(ClaimsPrincipal user)
    {
        // Tokens are bound to the identity, so issue one for the principal we are about to report.
        HttpContext.User = user;
        var token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        var admin = user.Identity?.IsAuthenticated == true && user.IsInRole(AuthRoles.Admin);
        return new { isAuthenticated = admin, role = admin ? "admin" : "guest", username = admin ? user.Identity!.Name : null, csrfToken = token };
    }
}
