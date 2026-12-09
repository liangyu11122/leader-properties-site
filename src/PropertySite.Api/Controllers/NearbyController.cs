using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PropertySite.Api.Nearby;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

[ApiController]
[Route("api/properties")]
public class NearbyController(NearbyService nearby) : ControllerBase
{
    /// <summary>
    /// "What's around" for a listing: schools (with intake-zone flag), childcare, transport, shopping, parks, health and lifestyle, grouped, with distance,
    /// approximate walking time and coordinates. Served from the local cache only. Hidden-address listings get zone schools without distances or coordinates.
    /// </summary>
    [HttpGet("{id:int}/nearby")]
    public async Task<ActionResult<NearbyDto>> Get(int id, [FromQuery] string? category, CancellationToken ct) =>
        await nearby.GetForPropertyAsync(id, category, ct) is { } r ? r : NotFound();
}

[ApiController]
[Authorize(Policy = AuthRoles.Policy)]
[CsrfProtect]
[Route("api/admin/nearby")]
public class AdminNearbyController(NearbyEnrichmentService enrichment, IServiceScopeFactory scopes) : ControllerBase
{
    /// <summary>Re-runs the enrichment in the background. force=true refetches every cell instead of only missing or stale ones.</summary>
    [HttpPost("enrich")]
    public ActionResult Enrich([FromQuery] bool force = false)
    {
        if (NearbyEnrichmentService.IsRunning) return Conflict(new { error = "An enrichment pass is already running." });
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<NearbyEnrichmentService>().RunPassAsync(force, CancellationToken.None);
        });
        return Accepted(new { started = true, force });
    }

    [HttpGet("status")]
    public Task<EnrichmentCounts> Status(CancellationToken ct) => enrichment.GetCountsAsync(ct);
}
