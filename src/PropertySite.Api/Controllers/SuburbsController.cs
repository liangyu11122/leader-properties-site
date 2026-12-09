using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Dtos;
using PropertySite.Api.Services;

namespace PropertySite.Api.Controllers;

[ApiController]
[Route("api/suburbs")]
public class SuburbsController(AppDbContext db, SiteClock clock) : ControllerBase
{
    [HttpGet]
    public async Task<List<SuburbSummaryDto>> List(CancellationToken ct)
    {
        var rows = await db.Properties.AsNoTracking().Where(p => p.Status == ListingStatus.Current)
            .Select(p => new { p.Suburb, p.State, p.Postcode, p.ListingType }).ToListAsync(ct);
        return rows.GroupBy(r => new { r.Suburb, r.State, r.Postcode })
            .Select(g => new SuburbSummaryDto
            {
                Slug = PropertyMapper.SuburbSlug(g.Key.Suburb, g.Key.State, g.Key.Postcode),
                Suburb = g.Key.Suburb, State = g.Key.State, Postcode = g.Key.Postcode,
                ForSale = g.Count(x => x.ListingType == ListingType.Sale),
                ForRent = g.Count(x => x.ListingType == ListingType.Rent)
            })
            .OrderBy(s => s.Suburb).ToList();
    }

    [HttpGet("{slug}")]
    public async Task<ActionResult<SuburbDetailDto>> Get(string slug, CancellationToken ct)
    {
        var triples = await db.Properties.AsNoTracking()
            .Select(p => new { p.Suburb, p.State, p.Postcode }).Distinct().ToListAsync(ct);
        var match = triples.FirstOrDefault(t => PropertyMapper.SuburbSlug(t.Suburb, t.State, t.Postcode) == slug);
        var profile = await db.SuburbProfiles.AsNoTracking().FirstOrDefaultAsync(s => s.Slug == slug, ct);
        if (match == null && profile == null) return NotFound();

        var suburb = match?.Suburb ?? profile!.Suburb;
        var state = match?.State ?? profile!.State;
        var postcode = match?.Postcode ?? profile!.Postcode;

        var props = await db.Properties.AsNoTracking().Include(p => p.Images).Include(p => p.Inspections)
            .Where(p => p.Suburb == suburb && p.State == state && p.Postcode == postcode && p.Status != ListingStatus.Withdrawn)
            .ToListAsync(ct);

        var current = props.Where(p => p.Status == ListingStatus.Current).ToList();
        var sale = current.Where(p => p.ListingType == ListingType.Sale).ToList();
        var rent = current.Where(p => p.ListingType == ListingType.Rent).ToList();
        var sold = props.Where(p => p.Status == ListingStatus.Sold && p.SoldPrice > 0).ToList();
        var salePrices = sale.Where(p => p.Price > 0).Select(p => p.Price!.Value).ToList();

        var stats = new SuburbStatsDto
        {
            SoldCount = props.Count(p => p.Status is ListingStatus.Sold or ListingStatus.Leased),
            MedianSalePrice = Median(salePrices),
            MinSalePrice = salePrices.Count > 0 ? salePrices.Min() : null,
            MaxSalePrice = salePrices.Count > 0 ? salePrices.Max() : null,
            MedianWeeklyRent = Median(rent.Where(p => p.Price > 0).Select(p => p.Price!.Value).ToList()),
            MedianSoldPrice = Median(sold.Select(p => p.SoldPrice!.Value).ToList()),
            AverageBedrooms = AvgBeds(current),
            PropertyTypes = Mix(current.Select(p => p.PropertyType)),
            Bedrooms = Mix(current.Where(p => p.Bedrooms != null).Select(p => p.Bedrooms == 0 ? "Studio" : $"{p.Bedrooms} bed"))
        };

        var withCoords = current.Where(p => p.DisplayAddress && p.Latitude != null && p.Longitude != null).ToList();
        var now = clock.LocalNow;
        return new SuburbDetailDto
        {
            Slug = slug, Suburb = suburb, State = state, Postcode = postcode,
            ForSale = sale.Count, ForRent = rent.Count,
            Profile = profile == null ? null : new SuburbProfileDto(profile.Summary, profile.Population, profile.MedianAge, profile.OwnerOccupiedPercent, profile.RentersPercent, profile.Highlights),
            Stats = stats,
            Latitude = withCoords.Count > 0 ? withCoords.Average(p => p.Latitude) : null,
            Longitude = withCoords.Count > 0 ? withCoords.Average(p => p.Longitude) : null,
            Listings = current.OrderByDescending(p => p.FirstSeenUtc).Take(8).Select(p => PropertyMapper.ToSummary<PropertySummaryDto>(p, now)).ToList()
        };
    }

    private static double? AvgBeds(List<Property> props)
    {
        var beds = props.Where(p => p.Bedrooms != null).Select(p => (double)p.Bedrooms!.Value).ToList();
        return beds.Count == 0 ? null : Math.Round(beds.Average(), 1);
    }

    private static double? Median(List<double> v)
    {
        if (v.Count == 0) return null;
        v.Sort();
        var m = v.Count / 2;
        return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
    }

    private static List<MixItem> Mix(IEnumerable<string> labels)
    {
        var list = labels.ToList();
        return list.GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => new MixItem(g.Key, g.Count(), Math.Round(100.0 * g.Count() / list.Count, 0))).ToList();
    }
}
