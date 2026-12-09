using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Services;
using PropertySite.Api.Sync;

namespace PropertySite.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthRoles.Policy)]
[CsrfProtect]
[Route("api/admin")]
public class AdminController(AppDbContext db, FeedSyncService sync) : ControllerBase
{
    /// <summary>Run a sync now. force=true re-reads every feed file even if unchanged.</summary>
    [HttpPost("sync")]
    public async Task<ActionResult<SyncRun>> SyncNow([FromQuery] bool force, CancellationToken ct)
    {
        const string busy = "A sync is already running. Try again in a moment.";
        if (FeedSyncService.IsRunning) return Conflict(new { error = busy });
        if (force)
        {
            await db.ProcessedFiles.ExecuteDeleteAsync(ct);
            db.ChangeTracker.Clear();
        }
        var run = await sync.RunAsync(force ? "manual-force" : "manual", ct);
        // Id 0 means the run never started because another one grabbed the gate first.
        return run.Id == 0 ? Conflict(new { error = busy }) : run;
    }

    [HttpGet("sync/status")]
    public async Task<object> Status(CancellationToken ct) => new
    {
        running = FeedSyncService.IsRunning,
        listings = await db.Properties.CountAsync(ct),
        currentListings = await db.Properties.CountAsync(p => p.Status == ListingStatus.Current, ct),
        imagesMissing = await db.ProcessedFiles.SumAsync(f => f.MissingImages, ct),
        recentRuns = await db.SyncRuns.OrderByDescending(r => r.Id).Take(10).ToListAsync(ct),
        files = await db.ProcessedFiles.OrderByDescending(f => f.ProcessedUtc).Take(50).ToListAsync(ct)
    };

    /// <summary>Create or replace the editorial profile shown on a suburb page.</summary>
    [HttpPut("suburbs/{slug}/profile")]
    public async Task<ActionResult> SetProfile(string slug, [FromBody] SuburbProfile body, CancellationToken ct)
    {
        var p = await db.SuburbProfiles.FirstOrDefaultAsync(s => s.Slug == slug, ct);
        if (p == null) { p = new SuburbProfile { Slug = slug }; db.SuburbProfiles.Add(p); }
        p.Suburb = body.Suburb; p.State = body.State; p.Postcode = body.Postcode;
        p.Summary = body.Summary; p.Population = body.Population; p.MedianAge = body.MedianAge;
        p.OwnerOccupiedPercent = body.OwnerOccupiedPercent; p.RentersPercent = body.RentersPercent;
        p.Highlights = body.Highlights;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
