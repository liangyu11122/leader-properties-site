using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PropertySite.Api.Domain;
using PropertySite.Api.Dtos;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>Agency-local "now" (open-home times in the feed are wall-clock times in this zone).</summary>
public class SiteClock(IOptions<SiteOptions> options)
{
    private readonly TimeZoneInfo _tz = Find(options.Value.TimeZone);

    public virtual DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _tz);

    private static TimeZoneInfo Find(string id)
    {
        foreach (var candidate in new[] { id, "AUS Eastern Standard Time", "Australia/Sydney" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(candidate); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.Utc;
    }
}

public static partial class PropertyMapper
{
    public static string Slugify(string text) => Dashes().Replace(NonSlug().Replace(text.ToLowerInvariant(), "-"), "-").Trim('-');

    public static string SuburbSlug(string suburb, string state, string postcode) =>
        Slugify($"{suburb} {state} {postcode}");

    public static string? StreetAddress(Property p)
    {
        if (!p.DisplayAddress) return null;
        var street = string.Join(' ', new[] { p.StreetName, p.StreetType }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var number = string.IsNullOrWhiteSpace(p.UnitNo) ? p.StreetNo : $"{p.UnitNo}/{p.StreetNo}".TrimEnd('/');
        var line = string.Join(' ', new[] { number, street }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return line.Length == 0 ? null : line;
    }

    public static string FullAddress(Property p)
    {
        var tail = string.Join(' ', new[] { p.State, p.Postcode }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var area = string.Join(' ', new[] { p.Suburb, tail }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var street = StreetAddress(p);
        return street == null ? area : $"{street}, {area}";
    }

    public static string PriceText(Property p)
    {
        if (p.Status is ListingStatus.Sold or ListingStatus.Leased)
        {
            var verb = p.Status == ListingStatus.Sold ? "Sold" : "Leased";
            return p.SoldPrice is > 0 ? $"{verb} {Money(p.SoldPrice.Value)}" : verb;
        }
        if (!string.IsNullOrWhiteSpace(p.PriceText)) return p.PriceText!;
        if (p.Price is > 0)
            return p.ListingType == ListingType.Rent ? $"{Money(p.Price.Value)} per week" : Money(p.Price.Value);
        return "Contact Agent";
    }

    private static string Money(double v) => "$" + v.ToString("N0", CultureInfo.InvariantCulture);

    public static string SlugFor(Property p)
    {
        var street = StreetAddress(p);
        var slugBase = street != null
            ? $"{street} {p.Suburb} {p.State} {p.Postcode}"
            : $"{p.PropertyType} {p.Suburb} {p.State} {p.Postcode}";
        return Slugify(slugBase);
    }

    public static T ToSummary<T>(Property p, DateTime localNow) where T : PropertySummaryDto, new()
    {
        var next = p.Inspections.Where(i => i.End >= localNow).OrderBy(i => i.Start).FirstOrDefault();
        var street = StreetAddress(p);
        return new T
        {
            Id = p.Id,
            Slug = SlugFor(p),
            ExternalId = p.ExternalId,
            ListingType = p.ListingType.ToString().ToLowerInvariant(),
            Status = p.Status.ToString().ToLowerInvariant(),
            UnderOffer = p.UnderOffer,
            PropertyType = p.PropertyType,
            StreetAddress = street,
            Suburb = p.Suburb, State = p.State, Postcode = p.Postcode,
            SuburbSlug = SuburbSlug(p.Suburb, p.State, p.Postcode),
            FullAddress = FullAddress(p),
            PriceText = PriceText(p),
            Price = p.Price,
            Bedrooms = p.Bedrooms, Bathrooms = p.Bathrooms, CarSpaces = p.CarSpaces,
            LandAreaSqm = p.LandAreaSqm,
            Headline = p.Headline,
            ImageUrl = p.Images.Where(i => !i.IsFloorplan).OrderBy(i => i.SortOrder).Select(i => i.ThumbUrl ?? i.Url).FirstOrDefault(),
            NextInspectionStart = next?.Start,
            NextInspectionEnd = next?.End,
            AuctionDateTime = p.AuctionDateTime,
            AvailableFrom = p.AvailableFrom,
            IsNew = p.FirstSeenUtc > DateTime.UtcNow.AddDays(-7)
        };
    }

    public static PropertyDetailDto ToDetail(Property p, DateTime localNow)
    {
        var d = ToSummary<PropertyDetailDto>(p, localNow);
        d.Description = p.Description;
        d.Features = p.Features;
        var photos = p.Images.Where(i => !i.IsFloorplan).OrderBy(i => i.SortOrder).ToList();
        d.Images = photos.Select(i => i.Url).ToList();
        d.ImageThumbs = photos.Select(i => i.ThumbUrl ?? i.Url).ToList();
        d.Floorplans = p.Images.Where(i => i.IsFloorplan).OrderBy(i => i.SortOrder).Select(i => i.Url).ToList();
        d.Inspections = p.Inspections.Where(i => i.End >= localNow).OrderBy(i => i.Start).Select(i => new InspectionDto(i.Start, i.End)).ToList();
        d.Agents = p.Agents.Select(a => new AgentDto(a.Name, a.Phone, a.Mobile, a.Email, a.PhotoUrl)).ToList();
        // hidden-address listings must not leak an exact pin
        if (p.DisplayAddress) { d.Latitude = p.Latitude; d.Longitude = p.Longitude; }
        d.Bond = p.Bond;
        d.BuildingAreaSqm = p.BuildingAreaSqm;
        d.SoldPrice = p.SoldPrice; d.SoldDate = p.SoldDate;
        d.LastUpdatedUtc = p.LastSyncedUtc;
        return d;
    }

    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonSlug();
    [GeneratedRegex(@"-{2,}")] private static partial Regex Dashes();
}
