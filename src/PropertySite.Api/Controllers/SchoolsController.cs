using Microsoft.AspNetCore.Mvc;
using PropertySite.Api.Schools;

namespace PropertySite.Api.Controllers;

[ApiController]
[Route("api/properties")]
public class SchoolsController(SchoolService schools) : ControllerBase
{
    /// <summary>
    /// Catchment (intake zone) schools plus nearby private schools and childcare centres for a listing.
    /// Hidden-address listings get zone school names only: no distances and no coordinates.
    /// </summary>
    [HttpGet("{id:int}/schools")]
    public async Task<ActionResult<SchoolsDto>> Get(int id, CancellationToken ct) =>
        await schools.GetForPropertyAsync(id, ct) is { } r ? r : NotFound();
}
