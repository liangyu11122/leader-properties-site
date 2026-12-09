namespace PropertySite.Api.Nearby;

/// <summary>A point of interest (station, supermarket, park, ...) cached locally so pages never call an external API.</summary>
public class NearbyPlace
{
    public int Id { get; set; }
    /// <summary>"{Source}:{SourceId}", unique, used for idempotent upserts across overlapping cells.</summary>
    public string Uid { get; set; } = "";
    public string Category { get; set; } = "";
    public string Subcategory { get; set; } = "";
    public string Name { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string Source { get; set; } = "";
    public string SourceId { get; set; } = "";
    /// <summary>Small JSON object of extra tags (operator, network, opening hours ...).</summary>
    public string? Attributes { get; set; }
    public DateTime FetchedUtc { get; set; }
    /// <summary>Cell that last refreshed this row; rows vanish from the cache when their cell no longer returns them.</summary>
    public string CellKey { get; set; } = "";
}

/// <summary>One fetched grid cell (per category group). The cache unit: a cell is refreshed at most every Nearby:RefreshDays.</summary>
public class NearbyCell
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Group { get; set; } = "";
    /// <summary>ok | failed</summary>
    public string Status { get; set; } = "ok";
    public DateTime FetchedUtc { get; set; }
    public int PlaceCount { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public string? Error { get; set; }
}

public static class EnrichmentStatus
{
    public const string Pending = "pending";
    public const string Enriched = "enriched";
    public const string Failed = "failed";
    public const string NoCoordinates = "no-coordinates";
}

/// <summary>Per listing bookkeeping of the background enrichment step (keyed by property id; no foreign key as it lives in the reference-data database).</summary>
public class PropertyEnrichment
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public string Status { get; set; } = EnrichmentStatus.Pending;
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public DateTime? EnrichedUtc { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? CellKeys { get; set; }
}
