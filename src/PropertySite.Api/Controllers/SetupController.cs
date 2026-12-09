using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public record SetupRequest(string? Token, string? DisplayName, string? Email, string? Password);

/// <summary>
/// Creates the first administrator without any password living in chat, code or config. Works only while no active admin exists AND
/// Setup:Token is configured; the owner opens /setup#token=... (the fragment never reaches the server in a GET) and picks their own password.
/// </summary>
[ApiController]
[Route("api/setup")]
[CsrfProtect]
public class SetupController(StaffAccounts accounts, IOptions<SetupOptions> setup, LoginThrottle throttle, IAntiforgery antiforgery, IOptions<AdminOptions> admin) : ControllerBase
{
    private bool TokenConfigured => (setup.Value.Token ?? "").Length >= SetupOptions.MinTokenLength;

    [HttpGet("status")]
    public async Task<object> Status() => new { available = TokenConfigured && !await accounts.AnyActiveAdminAsync() };

    [HttpPost]
    public async Task<ActionResult> Create([FromBody] SetupRequest body)
    {
        if (!TokenConfigured || await accounts.AnyActiveAdminAsync()) return NotFound(new { error = "Not found." });

        var key = "setup:" + (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        if (throttle.RetryAfter(key) is { } wait)
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
            return StatusCode(429, new { error = $"Too many failed attempts. Try again in {Math.Ceiling(wait.TotalMinutes)} minute(s)." });
        }
        var tokenOk = CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(body.Token ?? "")), SHA256.HashData(Encoding.UTF8.GetBytes(setup.Value.Token)));
        if (!tokenOk)
        {
            throttle.Failure(key);
            await Task.Delay(300);
            return StatusCode(403, new { error = "This setup link is not valid. Use the link you were given, including everything after the #." });
        }

        var result = await accounts.CreateFirstAdminAsync(body.DisplayName, body.Email, body.Password ?? "");
        if (!result.Ok) return StatusCode(result.Status, new { error = result.Error });

        throttle.Success(key);
        var principal = AuthRoles.PrincipalFor(result.User!);
        await SessionDescription.SignInAsync(HttpContext, principal, admin.Value.SessionHours);
        return Ok(SessionDescription.Describe(HttpContext, antiforgery, principal));
    }
}
