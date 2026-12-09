using PropertySite.Api.Domain;

namespace PropertySite.Api.Parsing;

/// <summary>A file handed to a parser (a feed file, or an entry extracted from a zip).</summary>
public record FeedDocument(string Name, byte[] Content);

/// <summary>
/// Plug a new format in by implementing this and registering it in Program.cs.
/// Parsers are tried in registration order; the first whose CanParse returns true is used.
/// </summary>
public interface IFeedParser
{
    string Name { get; }
    bool CanParse(FeedDocument doc);
    IReadOnlyList<ParsedListing> Parse(FeedDocument doc);
}

/// <summary>Format-neutral listing produced by every parser and consumed by the sync pipeline.</summary>
public class ParsedListing
{
    public string ExternalId { get; set; } = "";
    public string? AgentOfficeId { get; set; }
    public ListingType ListingType { get; set; }
    public ListingStatus Status { get; set; } = ListingStatus.Current;
    public bool UnderOffer { get; set; }
    public string? PropertyType { get; set; }

    public string? UnitNo { get; set; }
    public string? StreetNo { get; set; }
    public string? StreetName { get; set; }
    public string? StreetType { get; set; }
    public string? Suburb { get; set; }
    public string? State { get; set; }
    public string? Postcode { get; set; }
    public bool DisplayAddress { get; set; } = true;
    public bool HideNearby { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public string? Headline { get; set; }
    public string? Description { get; set; }
    public double? Price { get; set; }
    /// <summary>Upper end when the displayed price is a range ("$950,000 - $980,000"); Price is then the lower end.</summary>
    public double? PriceMax { get; set; }
    public string? PriceText { get; set; }
    public double? Bond { get; set; }
    public DateTime? AvailableFrom { get; set; }
    public DateTime? AuctionDateTime { get; set; }
    public double? SoldPrice { get; set; }
    public DateTime? SoldDate { get; set; }

    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }
    public int? CarSpaces { get; set; }
    public double? LandAreaSqm { get; set; }
    public double? BuildingAreaSqm { get; set; }

    public List<string> Features { get; set; } = new();
    public List<ParsedImage> Images { get; set; } = new();
    public List<ParsedInspection> Inspections { get; set; } = new();
    public List<ParsedAgent> Agents { get; set; } = new();

    /// <summary>Last-modified time stated inside the feed (UTC), used to ignore stale re-deliveries.</summary>
    public DateTime? ModifiedUtc { get; set; }
}

/// <param name="Source">http(s) URL, or a file name that is delivered alongside the feed file.</param>
/// <param name="Version">Per-image change marker from the feed (REAXML img modTime). A different value means the image was replaced.</param>
public record ParsedImage(string Source, bool IsFloorplan = false, string? Format = null, string? Version = null);

public record ParsedInspection(DateTime Start, DateTime End);

public record ParsedAgent(string Name, string? Phone = null, string? Mobile = null, string? Email = null, string? PhotoUrl = null);
