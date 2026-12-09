using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public record CreateUserRequest(string? DisplayName, string? Email, string? Role);
public record UpdateUserRequest(string? DisplayName, string? Role, bool? IsActive);

/// <summary>People who can sign in. Administrators only, as a signed-in person (the machine X-Admin-Key is not accepted here).</summary>
[ApiController]
[Authorize(Policy = AuthRoles.HumanAdmin)]
[CsrfProtect]
[Route("api/admin/users")]
public class AdminUsersController(AppDbContext db, StaffAccounts accounts) : ControllerBase
{
    private static object View(StaffUser u) => new
    {
        u.Id, u.Email, u.DisplayName, u.Role, u.IsActive, u.MustChangePassword, u.CreatedUtc, u.LastLoginUtc
    };

    [HttpGet]
    public async Task<object> List(CancellationToken ct) =>
        (await db.StaffUsers.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(ct)).Select(View);

    /// <summary>Creates a user with a temporary password, shown once in the response; they must change it at first sign-in.</summary>
    [HttpPost]
    public async Task<ActionResult> Create([FromBody] CreateUserRequest body, CancellationToken ct)
    {
        var temp = StaffAccounts.NewTemporaryPassword();
        var r = await accounts.CreateAsync(AuthRoles.Actor(User), body.DisplayName, body.Email, body.Role, temp, mustChange: true, ct);
        return r.Ok ? Ok(new { user = View(r.User!), temporaryPassword = temp }) : StatusCode(r.Status, new { error = r.Error });
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult> Update(int id, [FromBody] UpdateUserRequest body, CancellationToken ct)
    {
        var r = await accounts.UpdateAsync(AuthRoles.Actor(User), id, body.DisplayName, body.Role, body.IsActive, ct);
        return r.Ok ? Ok(View(r.User!)) : StatusCode(r.Status, new { error = r.Error });
    }

    [HttpPost("{id:int}/reset-password")]
    public async Task<ActionResult> ResetPassword(int id, CancellationToken ct)
    {
        var r = await accounts.ResetPasswordAsync(AuthRoles.Actor(User), id, ct);
        return r.Ok ? Ok(new { user = View(r.User!), temporaryPassword = r.TemporaryPassword }) : StatusCode(r.Status, new { error = r.Error });
    }
}
