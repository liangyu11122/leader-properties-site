using System.IO.Compression;
using PropertySite.Api.Domain;
using PropertySite.Api.Parsing;

namespace PropertySite.Tests;

/// <summary>
/// Parses every real-looking feed file we hold: the demo files in sample-feed/ and anything dropped into
/// tests/PropertySite.Tests/Feeds/ (see the README there). Add the real Agentbox export there as a regression fixture.
/// </summary>
public class GoldenFeedTests
{
    private static readonly string[] Extensions = [".xml", ".json", ".csv", ".zip"];
    private static readonly IFeedParser[] Parsers = [new ReaxmlFeedParser(), new JsonFeedParser(), new CsvFeedParser()];

    private static string Root => Path.GetFullPath(Path.Combine(ApiFixture.RepoFolder("tests"), ".."));

    public static IEnumerable<object[]> Files()
    {
        var folders = new[] { Path.Combine(Root, "sample-feed"), Path.Combine(Root, "tests", "PropertySite.Tests", "Feeds") };
        foreach (var f in folders.Where(Directory.Exists).SelectMany(Directory.GetFiles).OrderBy(f => f))
            if (Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                yield return [Path.GetRelativePath(Root, f)];
    }

    private static IEnumerable<FeedDocument> Documents(string relativePath)
    {
        var path = Path.Combine(Root, relativePath);
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            yield return new FeedDocument(Path.GetFileName(path), File.ReadAllBytes(path));
            yield break;
        }
        using var zip = ZipFile.OpenRead(path);
        foreach (var e in zip.Entries.Where(e => Extensions.Contains(Path.GetExtension(e.Name), StringComparer.OrdinalIgnoreCase) && !e.Name.EndsWith(".zip")))
        {
            using var ms = new MemoryStream();
            using (var s = e.Open()) s.CopyTo(ms);
            yield return new FeedDocument(e.Name, ms.ToArray());
        }
    }

    private static List<ParsedListing> ParseAll(string relativePath)
    {
        var listings = new List<ParsedListing>();
        foreach (var doc in Documents(relativePath))
        {
            var parser = Parsers.FirstOrDefault(p => p.CanParse(doc));
            Assert.True(parser != null, $"No parser recognised {relativePath} ({doc.Name})");
            listings.AddRange(parser.Parse(doc));
        }
        return listings;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_feed_file_is_recognised_and_yields_complete_listings(string relativePath)
    {
        var listings = ParseAll(relativePath);

        Assert.NotEmpty(listings);
        foreach (var l in listings)
        {
            var who = $"{relativePath} / {l.ExternalId}";
            Assert.False(string.IsNullOrWhiteSpace(l.ExternalId), who + ": ExternalId");
            Assert.False(string.IsNullOrWhiteSpace(l.Suburb), who + ": Suburb");
            Assert.False(string.IsNullOrWhiteSpace(l.State), who + ": State");
            Assert.False(string.IsNullOrWhiteSpace(l.Postcode), who + ": Postcode");
            Assert.True(Enum.IsDefined(l.ListingType) && Enum.IsDefined(l.Status), who + ": type/status");
            if (l.DisplayAddress) Assert.False(string.IsNullOrWhiteSpace(l.StreetName), who + ": StreetName");
        }
    }

    [Fact]
    public void Sample_feed_covers_the_variety_the_site_relies_on()
    {
        var all = Files().Select(f => (string)f[0]).Where(f => f.StartsWith("sample-feed", StringComparison.OrdinalIgnoreCase))
            .SelectMany(ParseAll).ToList();

        Assert.Equal(all.Count, all.Select(l => l.ExternalId).Distinct().Count());
        Assert.Contains(all, l => l.ListingType == ListingType.Rent);
        Assert.Contains(all, l => l.Status == ListingStatus.Sold);
        Assert.Contains(all, l => !l.DisplayAddress);
        Assert.Contains(all, l => l.Inspections.Count > 0);
        Assert.Contains(all, l => l.Images.Count >= 100);
    }
}
