using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PropertySite.Api.Domain;

namespace PropertySite.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<PropertyImage> PropertyImages => Set<PropertyImage>();
    public DbSet<Inspection> Inspections => Set<Inspection>();
    public DbSet<PropertyAgent> PropertyAgents => Set<PropertyAgent>();
    public DbSet<ProcessedFile> ProcessedFiles => Set<ProcessedFile>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<SuburbProfile> SuburbProfiles => Set<SuburbProfile>();
    public DbSet<Enquiry> Enquiries => Set<Enquiry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<RentalApplication> RentalApplications => Set<RentalApplication>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var listComparer = new ValueComparer<List<string>>(
            (a, c) => a != null && c != null && a.SequenceEqual(c),
            v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())),
            v => v.ToList());

        b.Entity<Property>(e =>
        {
            e.HasIndex(p => p.ExternalId).IsUnique();
            e.HasIndex(p => new { p.Suburb, p.State, p.Postcode });
            e.Property(p => p.ListingType).HasConversion<string>();
            e.Property(p => p.Status).HasConversion<string>();
            e.Property(p => p.Features)
                .HasConversion(v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                               v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
                               listComparer);
            e.HasMany(p => p.Images).WithOne().HasForeignKey(i => i.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Inspections).WithOne().HasForeignKey(i => i.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Agents).WithOne().HasForeignKey(i => i.PropertyId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StaffUser>().HasIndex(u => u.Email).IsUnique();
        b.Entity<AppSetting>().HasKey(s => s.Key);
        b.Entity<AuditEntry>().HasIndex(a => a.AtUtc);
        b.Entity<ProcessedFile>().HasIndex(f => f.Path).IsUnique();
        b.Entity<OutboxMessage>().HasIndex(m => new { m.Status, m.NextAttemptUtc });
        b.Entity<RentalApplication>().HasIndex(a => a.Reference).IsUnique();
        b.Entity<RentalApplication>().HasOne(a => a.Outbox).WithMany().HasForeignKey(a => a.OutboxMessageId).OnDelete(DeleteBehavior.SetNull);

        b.Entity<SuburbProfile>(e =>
        {
            e.HasIndex(s => s.Slug).IsUnique();
            e.Property(s => s.Highlights)
                .HasConversion(v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                               v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
                               listComparer);
        });
    }
}
