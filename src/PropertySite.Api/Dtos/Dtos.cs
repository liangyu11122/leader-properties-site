namespace PropertySite.Api.Dtos;

public class PropertySummaryDto
{
    public int Id { get; set; }
    public string Slug { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string ListingType { get; set; } = "";
    public string Status { get; set; } = "";
    public bool UnderOffer { get; set; }
    public string PropertyType { get; set; } = "";
    /// <summary>"203/39 Cooper Street" or null when the agency hides the street address.</summary>
    public string? StreetAddress { get; set; }
    public string Suburb { get; set; } = "";
    public string State { get; set; } = "";
    public string Postcode { get; set; } = "";
    public string SuburbSlug { get; set; } = "";
    public string FullAddress { get; set; } = "";
    public string PriceText { get; set; } = "";
    public double? Price { get; set; }
    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }
    public int? CarSpaces { get; set; }
    public double? LandAreaSqm { get; set; }
    public string? Headline { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime? NextInspectionStart { get; set; }
    public DateTime? NextInspectionEnd { get; set; }
    public DateTime? AuctionDateTime { get; set; }
    public DateTime? AvailableFrom { get; set; }
    public bool IsNew { get; set; }
}

public class PropertyDetailDto : PropertySummaryDto
{
    public string? Description { get; set; }
    public List<string> Features { get; set; } = new();
    /// <summary>Full-size (~1600 px) variants, for the hero and the viewer.</summary>
    public List<string> Images { get; set; } = new();
    /// <summary>~400 px variants, same order as Images, for the gallery strip.</summary>
    public List<string> ImageThumbs { get; set; } = new();
    public List<string> Floorplans { get; set; } = new();
    public List<InspectionDto> Inspections { get; set; } = new();
    public List<AgentDto> Agents { get; set; } = new();
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? Bond { get; set; }
    public double? BuildingAreaSqm { get; set; }
    public double? SoldPrice { get; set; }
    public DateTime? SoldDate { get; set; }
    public DateTime LastUpdatedUtc { get; set; }
}

public record InspectionDto(DateTime Start, DateTime End);

public record AgentDto(string Name, string? Phone, string? Mobile, string? Email, string? PhotoUrl);

public class PagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public class SuburbSummaryDto
{
    public string Slug { get; set; } = "";
    public string Suburb { get; set; } = "";
    public string State { get; set; } = "";
    public string Postcode { get; set; } = "";
    public int ForSale { get; set; }
    public int ForRent { get; set; }
}

public class SuburbDetailDto : SuburbSummaryDto
{
    public SuburbProfileDto? Profile { get; set; }
    public SuburbStatsDto Stats { get; set; } = new();
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public List<PropertySummaryDto> Listings { get; set; } = new();
}

public record SuburbProfileDto(string? Summary, int? Population, double? MedianAge, double? OwnerOccupiedPercent, double? RentersPercent, List<string> Highlights);

public class SuburbStatsDto
{
    public int SoldCount { get; set; }
    public double? MedianSalePrice { get; set; }
    public double? MinSalePrice { get; set; }
    public double? MaxSalePrice { get; set; }
    public double? MedianWeeklyRent { get; set; }
    public double? MedianSoldPrice { get; set; }
    public double? AverageBedrooms { get; set; }
    public List<MixItem> PropertyTypes { get; set; } = new();
    public List<MixItem> Bedrooms { get; set; } = new();
}

public record MixItem(string Label, int Count, double Percent);

public record SuggestionDto(string Type, string Label, string Value, string? Slug);
