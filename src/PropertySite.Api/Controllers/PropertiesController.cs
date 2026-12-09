using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Dtos;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

public class PropertySearchQuery
{
    /// <summary>Free text: suburb, postcode, street, headline, listing id... Words are AND-ed.</summary>
    public string? Q { get; set; }
    /// <summary>sale | rent (omit for both)</summary>
    public string? ListingType { get; set; }
    /// <summary>current (default) | sold (sold + leased) | all</summary>
    public string? Status { get; set; }
    public string? Suburb { get; set; }
    public string? PropertyType { get; set; }
    public double? MinPrice { get; set; }
    public double? MaxPrice { get; set; }
    public int? MinBeds { get; set; }
    public int? MinBaths { get; set; }
    public int? MinCars { get; set; }
    /// <summary>Only listings with an upcoming open home.</summary>
    public bool OpenHomes { get; set; }
    /// <summary>Only listings with an upcoming auction.</summary>
    public bool Auction { get; set; }
    /// <summary>newest (default) | priceAsc | priceDesc</summary>
    public string? Sort { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 12;
}

[ApiController]
[Route("api/properties")]
public class PropertiesController(AppDbContext db, SiteClock clock) : ControllerBase
{
    private IQueryable<Property> Base() => db.Properties.AsNoTracking()
        .Include(p => p.Images).Include(p => p.Inspections);

    [HttpGet]
    public async Task<ActionResult<PagedResult<PropertySummaryDto>>>     Search([FromQuery] PropertySearchQuery search, CancellationToken ct)
    {
            // The parameter must not be called "q": MVC would treat ?q= as the prefix of the whole model.
            var q = search;
        var query = Base();

        query = (q.Status ?? "current").ToLowerInvariant() switch
        {
            "sold" => query.Where(p => p.Status == ListingStatus.Sold || p.Status == ListingStatus.Leased),
            "all" => query.Where(p => p.Status != ListingStatus.Withdrawn),
            _ => query.Where(p => p.Status == ListingStatus.Current)
        };

        if (!string.IsNullOrWhiteSpace(q.ListingType))
        {
            var t = q.ListingType.StartsWith("r", StringComparison.OrdinalIgnoreCase) || q.ListingType.StartsWith("l", StringComparison.OrdinalIgnoreCase)
                ? ListingType.Rent : ListingType.Sale;
            query = query.Where(p => p.ListingType == t);
        }

        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            foreach (var token in q.Q.Split([' ', ',', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var t = token;
                var esc = t.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
                var like = "%" + esc + "%";
                query = query.Where(p => EF.Functions.Like(p.Suburb, like, "\\") || EF.Functions.Like(p.State, esc, "\\") || p.Postcode == t
                    || EF.Functions.Like(p.PropertyType, like, "\\") || EF.Functions.Like(p.ExternalId, esc, "\\")
                    || (p.Headline != null && EF.Functions.Like(p.Headline, like, "\\"))
                    || (p.DisplayAddress && p.StreetName != null && EF.Functions.Like(p.StreetName, like, "\\"))
                    || (p.DisplayAddress && ((p.UnitNo != null && EF.Functions.Like(p.UnitNo, esc + "%", "\\")) || (p.StreetNo != null && EF.Functions.Like(p.StreetNo, esc + "%", "\\")))));
            }
        }

        if (!string.IsNullOrWhiteSpace(q.Suburb))
            query = query.Where(p => p.Suburb == q.Suburb);
        if (!string.IsNullOrWhiteSpace(q.PropertyType))
            query = query.Where(p => p.PropertyType == q.PropertyType);
        if (q.MinPrice is > 0) query = query.Where(p => (p.PriceMax ?? p.Price) >= q.MinPrice);
        if (q.MaxPrice is > 0) query = query.Where(p => p.Price != null && p.Price <= q.MaxPrice);
        if (q.MinBeds is > 0) query = query.Where(p => p.Bedrooms >= q.MinBeds);
        if (q.MinBaths is > 0) query = query.Where(p => p.Bathrooms >= q.MinBaths);
        if (q.MinCars is > 0) query = query.Where(p => p.CarSpaces >= q.MinCars);
        var localNow = clock.LocalNow;
        if (q.OpenHomes) query = query.Where(p => p.Inspections.Any(i => i.End >= localNow));
        if (q.Auction) query = query.Where(p => p.AuctionDateTime != null && p.AuctionDateTime >= localNow.Date);

        query = q.Sort switch
        {
            "priceAsc" => query.OrderBy(p => p.Price == null).ThenBy(p => p.Price),
            "priceDesc" => query.OrderBy(p => p.Price == null).ThenByDescending(p => p.Price),
            _ => query.OrderByDescending(p => p.FirstSeenUtc).ThenByDescending(p => p.Id)
        };

        var pageSize = Math.Clamp(q.PageSize, 1, 60);
        var page = Math.Max(1, q.Page);
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var now = clock.LocalNow;
        return new PagedResult<PropertySummaryDto>
        {
            Items = items.Select(p => PropertyMapper.ToSummary<PropertySummaryDto>(p, now)).ToList(),
            Total = total, Page = page, PageSize = pageSize
        };
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<PropertyDetailDto>> Get(int id, CancellationToken ct)
    {
        var p = await Base().Include(x => x.Agents).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p == null || p.Status == ListingStatus.Withdrawn) return NotFound();
        return PropertyMapper.ToDetail(p, clock.LocalNow);
    }

    /// <summary>Distinct values for the search form drop-downs.</summary>
    [HttpGet("filters")]
    public async Task<object> Filters(CancellationToken ct)
    {
        var rows = await db.Properties.AsNoTracking().Where(p => p.Status != ListingStatus.Withdrawn)
            .Select(p => new { p.Suburb, p.State, p.Postcode, p.PropertyType }).ToListAsync(ct);
        return new
        {
            suburbs = rows.Select(r => new { r.Suburb, r.State, r.Postcode }).Distinct().OrderBy(s => s.Suburb).ToList(),
            propertyTypes = rows.Select(r => r.PropertyType).Distinct().OrderBy(s => s).ToList()
        };
    }

    [HttpGet("suggest")]
    public async Task<List<SuggestionDto>> Suggest([FromQuery] string? q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length < 2) return [];
        q = q.Trim();
        var like = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var rows = await db.Properties.AsNoTracking()
            .Where(p => p.Status != ListingStatus.Withdrawn && (EF.Functions.Like(p.Suburb, like, "\\") || p.Postcode.StartsWith(q)))
            .Select(p => new { p.Suburb, p.State, p.Postcode }).Distinct().Take(8).ToListAsync(ct);
        return rows.Select(r => new SuggestionDto("suburb", $"{r.Suburb} {r.State} {r.Postcode}", r.Suburb, PropertyMapper.SuburbSlug(r.Suburb, r.State, r.Postcode))).ToList();
    }
}
