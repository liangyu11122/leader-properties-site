using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using static PropertySite.Api.Parsing.ParseHelpers;

namespace PropertySite.Api.Services;

public record AgentListingDto(int Id, string Slug, string FullAddress, string ListingType, string Status);

/// <summary>Same shape as the configured team members, plus the listings the agent currently has. Photo may be empty.</summary>
public record AgentCardDto(string Id, string Name, string Email, string Phone, string Photo, List<AgentListingDto> Listings);

/// <summary>
/// The public agent directory. The CRM feed only names each listing's agents, so the directory is derived from it: the same person is
/// recognised across listings and files by mobile number (digits only), shown once, with all of their listings. Configured team members
/// (Site:Team) contribute photos and stable ids when they match by mobile or e-mail, and are the directory until the feed has delivered agents.
/// </summary>
public class AgentDirectory(AppDbContext db, IOptions<SiteOptions> site)
{
    public async Task<List<AgentCardDto>> BuildAsync(CancellationToken ct)
    {
        var props = await db.Properties.AsNoTracking().Include(p => p.Agents)
            .Where(p => p.Status != ListingStatus.Withdrawn && p.Agents.Any()).ToListAsync(ct);
        var team = site.Value.Team;

        if (props.Count == 0)
            return team.Select(t => new AgentCardDto(t.Id, NormalizeAgentName(t.Name), t.Email, t.Phone, t.Photo, [])).ToList();

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var rows = props.SelectMany(p => p.Agents.Select(a => (Prop: p, Agent: a)))
            .GroupBy(x => KeyOf(x.Agent))
            .Select(g =>
            {
                var latest = g.OrderByDescending(x => x.Prop.SourceModifiedUtc ?? x.Prop.LastSyncedUtc).First();
                var a = latest.Agent;
                var match = team.FirstOrDefault(t => (PhoneKey(t.Phone).Length > 0 && PhoneKey(t.Phone) == PhoneKey(a.Mobile))
                                                    || (!string.IsNullOrEmpty(t.Email) && string.Equals(t.Email, a.Email, StringComparison.OrdinalIgnoreCase)));
                var listings = g.Select(x => x.Prop).DistinctBy(p => p.Id)
                    .OrderBy(p => p.Status == ListingStatus.Current ? 0 : 1).ThenByDescending(p => p.SourceModifiedUtc ?? p.LastSyncedUtc)
                    .Select(p => new AgentListingDto(p.Id, PropertyMapper.SlugFor(p), PropertyMapper.FullAddress(p),
                        p.ListingType.ToString().ToLowerInvariant(), p.Status.ToString().ToLowerInvariant()))
                    .ToList();
                // Two feed agents can match the same configured team member; ids must stay unique.
                var id = match is not null && usedIds.Add(match.Id) ? match.Id : "a-" + PropertyMapper.Slugify(g.Key);
                if (id.StartsWith("a-", StringComparison.Ordinal)) usedIds.Add(id);
                return new AgentCardDto(id, a.Name,
                    a.Email ?? match?.Email ?? "", a.Mobile ?? a.Phone ?? match?.Phone ?? "", match?.Photo ?? a.PhotoUrl ?? "", listings);
            })
            .OrderByDescending(c => c.Listings.Count(l => l.Status == "current")).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return rows;
    }

    /// <summary>Resolves an agent id from the directory to a mailbox for "email this agent" enquiries.</summary>
    public async Task<AgentCardDto?> FindAsync(string id, CancellationToken ct) =>
        (await BuildAsync(ct)).FirstOrDefault(a => a.Id == id);

    private static string KeyOf(PropertyAgent a) =>
        PhoneKey(a.Mobile) is { Length: > 0 } k ? k : (a.Email ?? a.Name).ToLowerInvariant();
}
