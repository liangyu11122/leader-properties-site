using Microsoft.EntityFrameworkCore;

namespace PropertySite.Api.Schools;

/// <summary>Reference data (schools, catchments, geocode cache) kept in its own SQLite file so it can be re-imported without touching listings.</summary>
public class SchoolDbContext(DbContextOptions<SchoolDbContext> options) : DbContext(options)
{
    public DbSet<School> Schools => Set<School>();
    public DbSet<SchoolCatchment> Catchments => Set<SchoolCatchment>();
    public DbSet<GeocodeResult> GeocodeResults => Set<GeocodeResult>();
    public DbSet<SchoolImportRun> ImportRuns => Set<SchoolImportRun>();
    public DbSet<PropertySite.Api.Nearby.NearbyPlace> NearbyPlaces => Set<PropertySite.Api.Nearby.NearbyPlace>();
    public DbSet<PropertySite.Api.Nearby.NearbyCell> NearbyCells => Set<PropertySite.Api.Nearby.NearbyCell>();
    public DbSet<PropertySite.Api.Nearby.PropertyEnrichment> Enrichments => Set<PropertySite.Api.Nearby.PropertyEnrichment>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<PropertySite.Api.Nearby.NearbyPlace>(e =>
        {
            e.HasIndex(p => p.Uid).IsUnique();
            e.HasIndex(p => new { p.Subcategory, p.Latitude, p.Longitude });
            e.HasIndex(p => p.CellKey);
        });
        b.Entity<PropertySite.Api.Nearby.NearbyCell>().HasIndex(c => c.Key).IsUnique();
        b.Entity<PropertySite.Api.Nearby.PropertyEnrichment>().HasIndex(x => x.PropertyId).IsUnique();
        b.Entity<School>(e =>
        {
            e.HasIndex(s => new { s.Latitude, s.Longitude });
            e.HasIndex(s => s.Code);
        });
        b.Entity<SchoolCatchment>(e =>
        {
            e.HasIndex(c => new { c.MinLat, c.MaxLat });
            e.HasIndex(c => c.SchoolCode);
        });
        b.Entity<GeocodeResult>().HasIndex(g => g.Key).IsUnique();
    }
}
