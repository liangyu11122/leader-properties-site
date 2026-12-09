namespace PropertySite.Api.Domain;

public enum ListingType { Sale, Rent }

public enum ListingStatus { Current, Sold, Leased, Withdrawn }

public class Property
{
    public int Id { get; set; }

    /// <summary>Agentbox listing id / REAXML uniqueID, e.g. "1P10948". Unique key for upserts.</summary>
    public string ExternalId { get; set; } = "";
    public string? AgentOfficeId { get; set; }

    public ListingType ListingType { get; set; }
    public ListingStatus Status { get; set; } = ListingStatus.Current;
    public bool UnderOffer { get; set; }
    public string PropertyType { get; set; } = "Property";

    public string? UnitNo { get; set; }
    public string? StreetNo { get; set; }
    public string? StreetName { get; set; }
    public string? StreetType { get; set; }
    public string Suburb { get; set; } = "";
    public string State { get; set; } = "";
    public string Postcode { get; set; } = "";
    /// <summary>When false the street address is hidden in public output (Agentbox "Hide Address in Portal Exports").</summary>
    public bool DisplayAddress { get; set; } = true;
    /// <summary>Agentbox-style "hide what's around" flag: no nearby schools, transport or map for this listing.</summary>
    public bool HideNearby { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public string? Headline { get; set; }
    public string? Description { get; set; }

    /// <summary>Sale price for sales, weekly rent for rentals. Null when not disclosed.</summary>
    public double? Price { get; set; }
    /// <summary>Upper end when the displayed price is a range; Price is then the lower end (used for sorting). A range matches a price filter when it overlaps it.</summary>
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

    public string? SourceFile { get; set; }
    public DateTime? SourceModifiedUtc { get; set; }
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSyncedUtc { get; set; } = DateTime.UtcNow;

    public List<PropertyImage> Images { get; set; } = new();
    public List<Inspection> Inspections { get; set; } = new();
    public List<PropertyAgent> Agents { get; set; } = new();
}

public class PropertyImage
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    /// <summary>The reference in the feed (URL or file name); used to avoid re-downloading unchanged images.</summary>
    public string SourceKey { get; set; } = "";
    /// <summary>Public URL: either "/media/..." (stored locally) or the original remote URL.</summary>
    public string Url { get; set; } = "";
    public bool IsFloorplan { get; set; }
    public int SortOrder { get; set; }
    /// <summary>~400 px variant for cards and the gallery strip. Null when no variant exists (then Url is used everywhere).</summary>
    public string? ThumbUrl { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    /// <summary>SHA-256 prefix of the source bytes; identical bytes are never re-encoded.</summary>
    public string? ContentHash { get; set; }
    /// <summary>What the feed told us about this image's version: REAXML per-image modTime, or "size|modified" of a delivered file.</summary>
    public string? SourceVersion { get; set; }
    /// <summary>Validators of a downloaded URL, used for conditional GETs.</summary>
    public string? ETag { get; set; }
    public string? RemoteLastModified { get; set; }
}

/// <summary>Open-home time. Stored as local (agency time zone) wall-clock time, no offset.</summary>
public class Inspection
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
}

public class PropertyAgent
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Mobile { get; set; }
    public string? Email { get; set; }
    public string? PhotoUrl { get; set; }
}

public class ProcessedFile
{
    public int Id { get; set; }
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public string Hash { get; set; } = "";
    /// <summary>Processed | Failed | Unrecognised</summary>
    public string Status { get; set; } = "Processed";
    public string? Message { get; set; }
    public int ListingCount { get; set; }
    public DateTime ProcessedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Image references that could not be resolved the last time this file was processed.</summary>
    public int MissingImages { get; set; }
    /// <summary>Names of the side files (images next to the feed file) this file refers to, "|"-separated.</summary>
    public string? SideRefs { get; set; }
    /// <summary>Name/size/modified of those side files when the file was processed. A different value means an image arrived, changed or vanished.</summary>
    public string? SideSignature { get; set; }
    /// <summary>When set, the file is processed again at this time even if unchanged (retry of missing images, recheck of URL images).</summary>
    public DateTime? NextRecheckUtc { get; set; }
    public int ImageRetries { get; set; }
}

public class SyncRun
{
    public int Id { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string Trigger { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Success { get; set; }
    public int FilesFound { get; set; }
    public int FilesProcessed { get; set; }
    public int FilesFailed { get; set; }
    public int ListingsUpserted { get; set; }
    /// <summary>Listings ignored because the file carried an older modTime than what we already hold.</summary>
    public int ListingsSkippedStale { get; set; }
    /// <summary>Feed files left alone this pass because they were modified moments ago (possibly still uploading).</summary>
    public int FilesTooNew { get; set; }
    /// <summary>Images newly downloaded/encoded in this run.</summary>
    public int ImagesStored { get; set; }
    /// <summary>Image references still unresolved across all feed files at the end of the run.</summary>
    public int ImagesMissing { get; set; }
    public string? Message { get; set; }
}

/// <summary>Optional editorial/third-party suburb data that cannot be derived from the feed. Placeholder for richer profiles.</summary>
public class SuburbProfile
{
    public int Id { get; set; }
    public string Slug { get; set; } = "";
    public string Suburb { get; set; } = "";
    public string State { get; set; } = "";
    public string Postcode { get; set; } = "";
    public string? Summary { get; set; }
    public int? Population { get; set; }
    public double? MedianAge { get; set; }
    public double? OwnerOccupiedPercent { get; set; }
    public double? RentersPercent { get; set; }
    public List<string> Highlights { get; set; } = new();
}
