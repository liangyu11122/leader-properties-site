namespace PropertySite.Api.Schools;

public static class SchoolKinds
{
    public const string School = "School";
    public const string Childcare = "Childcare";
}

/// <summary>A school or childcare centre with a location. Government schools come from the NSW Department of Education master dataset; private schools and childcare centres from OpenStreetMap.</summary>
public class School
{
    public int Id { get; set; }
    /// <summary>NSW Department of Education school code (government schools only); links to <see cref="SchoolCatchment.SchoolCode"/>.</summary>
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    /// <summary>School | Childcare</summary>
    public string Kind { get; set; } = SchoolKinds.School;
    /// <summary>Government | Private (null for childcare)</summary>
    public string? Sector { get; set; }
    /// <summary>Primary | Secondary | Combined (null when unknown)</summary>
    public string? Level { get; set; }
    /// <summary>For example K-6, 7-12, K-12 (null when unknown)</summary>
    public string? YearRange { get; set; }
    /// <summary>CoEd | Girls | Boys (null when unknown)</summary>
    public string? Gender { get; set; }
    public string? Suburb { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    /// <summary>Data source label used for attribution.</summary>
    public string Source { get; set; } = "";
}

/// <summary>NSW Department of Education intake zone (local enrolment area) polygon for one government school.</summary>
public class SchoolCatchment
{
    public int Id { get; set; }
    public string SchoolCode { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Raw CATCH_TYPE from the dataset: PRIMARY, CENTRAL_PRIMARY, INFANTS, HIGH_COED, HIGH_GIRLS, HIGH_BOYS, CENTRAL_HIGH</summary>
    public string CatchType { get; set; } = "";
    /// <summary>Primary | Secondary</summary>
    public string Level { get; set; } = "";
    public double MinLat { get; set; }
    public double MaxLat { get; set; }
    public double MinLng { get; set; }
    public double MaxLng { get; set; }
    /// <summary>Rings packed by <see cref="Geo.PackRings"/>.</summary>
    public byte[] Geometry { get; set; } = [];
}

/// <summary>Cached geocoder results, so an address is looked up once (including failed lookups, to avoid hammering the provider).</summary>
public class GeocodeResult
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string Provider { get; set; } = "";
    public DateTime AttemptedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Records each data import so the UI/admin can show data currency.</summary>
public class SchoolImportRun
{
    public int Id { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public bool Success { get; set; }
    public int GovernmentSchools { get; set; }
    public int PrivateSchools { get; set; }
    public int ChildcareCentres { get; set; }
    public int Catchments { get; set; }
    public string? Message { get; set; }
}
