using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Parsing;

namespace PropertySite.Api.Sync;

public enum UpsertOutcome { Inserted, Updated, SkippedStale, SkippedInvalid }

/// <summary>Writes ParsedListings into the database (insert or update by ExternalId). Does not call SaveChanges.</summary>
public class ListingUpserter(AppDbContext db)
{
    public bool IsValid(ParsedListing l) => !string.IsNullOrWhiteSpace(l.ExternalId) && !string.IsNullOrWhiteSpace(l.Suburb);

    /// <summary>True if we already hold a newer version of this listing (by the modTime stated inside the feed), so this one must be ignored entirely.</summary>
    public async Task<bool> IsStaleAsync(ParsedListing l, CancellationToken ct)
    {
        if (l.ModifiedUtc == null) return false;
        var held = await db.Properties.Where(x => x.ExternalId == l.ExternalId).Select(x => x.SourceModifiedUtc).FirstOrDefaultAsync(ct);
        return held != null && l.ModifiedUtc < held;
    }

    public async Task<UpsertOutcome> UpsertAsync(ParsedListing l, IReadOnlyList<ResolvedImage> images, string sourceFile, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(l.ExternalId) || string.IsNullOrWhiteSpace(l.Suburb)) return UpsertOutcome.SkippedInvalid;

        var p = await db.Properties
            .Include(x => x.Images).Include(x => x.Inspections).Include(x => x.Agents)
            .FirstOrDefaultAsync(x => x.ExternalId == l.ExternalId, ct);
        var isNew = p == null;

        if (p != null && p.SourceModifiedUtc != null && l.ModifiedUtc != null && l.ModifiedUtc < p.SourceModifiedUtc)
            return UpsertOutcome.SkippedStale;

        if (p == null)
        {
            p = new Property { ExternalId = l.ExternalId, FirstSeenUtc = DateTime.UtcNow };
            db.Properties.Add(p);
        }

        p.AgentOfficeId = l.AgentOfficeId;
        p.ListingType = l.ListingType;
        p.Status = l.Status;
        p.UnderOffer = l.UnderOffer;
        p.PropertyType = l.PropertyType ?? "Property";
        p.UnitNo = l.UnitNo; p.StreetNo = l.StreetNo; p.StreetName = l.StreetName; p.StreetType = l.StreetType;
        p.Suburb = l.Suburb!; p.State = l.State ?? ""; p.Postcode = l.Postcode ?? "";
        p.DisplayAddress = l.DisplayAddress; p.HideNearby = l.HideNearby;
        p.Latitude = l.Latitude; p.Longitude = l.Longitude;
        p.Headline = l.Headline; p.Description = l.Description;
        p.Price = l.Price; p.PriceMax = l.PriceMax; p.PriceText = l.PriceText; p.Bond = l.Bond;
        p.AvailableFrom = l.AvailableFrom; p.AuctionDateTime = l.AuctionDateTime;
        p.SoldPrice = l.SoldPrice; p.SoldDate = l.SoldDate;
        p.Bedrooms = l.Bedrooms; p.Bathrooms = l.Bathrooms; p.CarSpaces = l.CarSpaces;
        p.LandAreaSqm = l.LandAreaSqm; p.BuildingAreaSqm = l.BuildingAreaSqm;
        p.Features = l.Features.ToList();
        p.SourceFile = sourceFile;
        p.SourceModifiedUtc = l.ModifiedUtc ?? p.SourceModifiedUtc;
        p.LastSyncedUtc = DateTime.UtcNow;

        // child collections are replaced wholesale: the feed is the source of truth
        db.PropertyImages.RemoveRange(p.Images);
        p.Images = images.Select(i => new PropertyImage
        {
            SourceKey = i.SourceKey, Url = i.Url, ThumbUrl = i.ThumbUrl, IsFloorplan = i.IsFloorplan, SortOrder = i.SortOrder,
            Width = i.Width, Height = i.Height, ContentHash = i.ContentHash, SourceVersion = i.SourceVersion, ETag = i.ETag, RemoteLastModified = i.RemoteLastModified
        }).ToList();

        db.Inspections.RemoveRange(p.Inspections);
        p.Inspections = l.Inspections.DistinctBy(i => i.Start).OrderBy(i => i.Start)
            .Select(i => new Inspection { Start = i.Start, End = i.End }).ToList();

        db.PropertyAgents.RemoveRange(p.Agents);
        p.Agents = l.Agents.Select(a => new PropertyAgent { Name = a.Name, Phone = a.Phone, Mobile = a.Mobile, Email = a.Email, PhotoUrl = a.PhotoUrl }).ToList();

        return isNew ? UpsertOutcome.Inserted : UpsertOutcome.Updated;
    }
}
