using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Schools;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthRoles.Policy)]
[CsrfProtect]
[Route("api/admin/schools")]
public class AdminSchoolsController(SchoolDbContext db, IServiceScopeFactory scopes) : ControllerBase
{
    /// <summary>Re-download and reload the school datasets in the background (takes a few minutes).</summary>
    [HttpPost("refresh")]
    public ActionResult Refresh()
    {
        if (SchoolDataImporter.IsRunning) return Conflict(new { error = "A school data import is already running." });
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            try { await scope.ServiceProvider.GetRequiredService<SchoolDataImporter>().RunAsync(CancellationToken.None); }
            catch (InvalidOperationException) { /* another import won the race */ }
        });
        return Accepted(new { started = true });
    }

    [HttpGet("status")]
    public async Task<object> Status(CancellationToken ct) => new
    {
        running = SchoolDataImporter.IsRunning,
        schools = await db.Schools.CountAsync(ct),
        catchments = await db.Catchments.CountAsync(ct),
        geocoded = await db.GeocodeResults.CountAsync(g => g.Latitude != null, ct),
        recentImports = (await db.ImportRuns.OrderByDescending(r => r.Id).Take(5).ToListAsync(ct))
    };
}
