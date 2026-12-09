using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Domain;

namespace PropertySite.Tests;

/// <summary>
/// The real Reapit feed is incremental: each file carries only recently changed listings (often one per file).
/// These tests pin the upsert-only semantics, using the sanitised real files.
/// </summary>
public class RealFeedSyncTests : IAsyncLifetime
{
    private readonly MemoryFeedSource _source = new();
    private SyncHarness _h = null!;

    public Task InitializeAsync() { _h = new SyncHarness(_source); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _h.DisposeAsync();

    private static string Text(string file) => File.ReadAllText(RealFeedParserTests.FeedPath(file));
    private Task<List<string>> Ids() => _h.QueryAsync(db => db.Properties.OrderBy(p => p.ExternalId).Select(p => p.ExternalId).ToListAsync());
    private Task<Property> Get(string id) => _h.QueryAsync(db => db.Properties.Include(p => p.Images).Include(p => p.Agents).Include(p => p.Inspections).SingleAsync(p => p.ExternalId == id));

    private static readonly string[] All = ["1P10948", "1P10966", "1P10983"];

    [Fact]
    public async Task Two_real_files_give_three_listings_in_either_order()
    {
        _source.Put("one.xml", Text("reapit-2318-file1.xml"), DateTime.UtcNow.AddMinutes(-30));
        await _h.RunAsync();
        Assert.Equal(["1P10948", "1P10983"], await Ids());
        _source.Put("two.xml", Text("reapit-2318-file2.xml"), DateTime.UtcNow.AddMinutes(-20));
        await _h.RunAsync();
        Assert.Equal(All, await Ids());                       // the second file did not withdraw or remove anything
        Assert.All(await _h.QueryAsync(db => db.Properties.ToListAsync()), p => Assert.Equal(ListingStatus.Current, p.Status));

        var src2 = new MemoryFeedSource();
        await using var h2 = new SyncHarness(src2);
        src2.Put("two.xml", Text("reapit-2318-file2.xml"));
        await h2.RunAsync();
        src2.Put("one.xml", Text("reapit-2318-file1.xml"));
        await h2.RunAsync();
        Assert.Equal(All, await h2.QueryAsync(db => db.Properties.OrderBy(p => p.ExternalId).Select(p => p.ExternalId).ToListAsync()));
    }

    [Fact]
    public async Task Reprocessing_unchanged_files_changes_nothing()
    {
        _source.Put("one.xml", Text("reapit-2318-file1.xml"));
        _source.Put("two.xml", Text("reapit-2318-file2.xml"));
        var first = await _h.RunAsync();
        Assert.Equal((2, 3), (first.FilesProcessed, first.ListingsUpserted));
        var before = JsonSerializer.Serialize(await _h.QueryAsync(db => db.Properties.AsNoTracking().OrderBy(p => p.Id).Select(p => new { p.Id, p.LastSyncedUtc, p.Price }).ToListAsync()));

        var again = await _h.RunAsync();
        Assert.Equal((0, 0), (again.FilesProcessed, again.ListingsUpserted));
        Assert.Equal(before, JsonSerializer.Serialize(await _h.QueryAsync(db => db.Properties.AsNoTracking().OrderBy(p => p.Id).Select(p => new { p.Id, p.LastSyncedUtc, p.Price }).ToListAsync())));
    }

    [Fact]
    public async Task A_listing_missing_from_a_later_file_is_never_withdrawn()
    {
        _source.Put("one.xml", Text("reapit-2318-file1.xml"));
        await _h.RunAsync();
        _source.Put("two.xml", Text("reapit-2318-file2.xml"));
        await _h.RunAsync();
        // even a file that is entirely about another listing, and an empty (but valid) list, leaves the rest alone
        _source.Put("empty.xml", "<propertyList></propertyList>");
        await _h.RunAsync();
        Assert.Equal(All, await Ids());
        Assert.All(await _h.QueryAsync(db => db.Properties.ToListAsync()), p => Assert.Equal(ListingStatus.Current, p.Status));
    }

    [Fact]
    public async Task An_older_modTime_never_overwrites_a_newer_one()
    {
        var newer = Text("reapit-2318-file2.xml");
        var older = newer.Replace("2026-12-09-12:18:05", "2026-12-09-08:00:00").Replace(">900000<", ">100<").Replace("950,000 - 980,000", "100,000 - 200,000");
        Assert.NotEqual(newer, older);

        _source.Put("a-new.xml", newer, DateTime.UtcNow.AddMinutes(-10));
        await _h.RunAsync();
        _source.Put("b-old.xml", older, DateTime.UtcNow.AddMinutes(-5));   // delivered later, but describes an older state
        var run = await _h.RunAsync();

        Assert.Equal(1, run.ListingsSkippedStale);
        Assert.Equal("$950,000 - $980,000", (await Get("1P10966")).PriceText);
    }

    [Theory]
    [InlineData("sold", ListingStatus.Sold)]
    [InlineData("withdrawn", ListingStatus.Withdrawn)]
    public async Task A_later_file_moves_the_listing_to_its_new_status(string status, ListingStatus expected)
    {
        _source.Put("a.xml", Text("reapit-2318-file2.xml"));
        await _h.RunAsync();
        var later = Text("reapit-2318-file2.xml").Replace("2026-12-09-12:18:05", "2026-12-10-09:00:00").Replace("status=\"current\"", $"status=\"{status}\"");
        _source.Put("b.xml", later);
        await _h.RunAsync();
        Assert.Equal(expected, (await Get("1P10966")).Status);
    }

    [Fact]
    public async Task A_rental_moves_to_leased()
    {
        _source.Put("a.xml", Text("reapit-2318-file1.xml"));
        await _h.RunAsync();
        var one = Text("reapit-2318-file1.xml");
        var idx = one.IndexOf("<rental", StringComparison.Ordinal);
        var rental = one[idx..(one.IndexOf("</rental>", StringComparison.Ordinal) + 9)];
        var leased = rental.Replace("status=\"current\"", "status=\"leased\"");
        var mod = System.Text.RegularExpressions.Regex.Match(rental, "modTime=\"([^\"]+)\"").Groups[1].Value;
        leased = leased.Replace(mod, "2027-01-01-09:00:00");
        _source.Put("b.xml", "<propertyList>" + leased + "</propertyList>");
        await _h.RunAsync();
        Assert.Equal(ListingStatus.Leased, (await Get("1P10983")).Status);
        Assert.Equal(ListingStatus.Current, (await Get("1P10948")).Status);
    }

    [Fact]
    public async Task The_burwood_file_is_processed_cleanly_with_all_photos_and_the_floorplan()
    {
        _source.Put("two.xml", Text("reapit-2318-file2.xml"));
        var run = await _h.RunAsync();
        Assert.True(run.Success, run.Message);
        var file = await _h.QueryAsync(db => db.ProcessedFiles.SingleAsync());
        Assert.Equal("Processed", file.Status);
        Assert.Equal(0, file.MissingImages);
        Assert.Null(file.SideRefs);
        Assert.Null(file.NextRecheckUtc);
        var p = await Get("1P10966");
        Assert.Equal(20, p.Images.Count(i => !i.IsFloorplan));
        Assert.Equal(1, p.Images.Count(i => i.IsFloorplan));
        Assert.Equal(["Michelle Cai", "Haixia Qiao"], p.Agents.Select(a => a.Name));
        Assert.Equal(new DateTime(2026, 12, 9, 1, 18, 5), p.SourceModifiedUtc);
        Assert.Equal(950000, p.Price);
        Assert.Equal(980000, p.PriceMax);
    }

    [Fact]
    public async Task Sixty_one_listing_files_arriving_together_are_all_processed_in_one_pass_on_one_connection()
    {
        for (var i = 1; i <= 60; i++)
        {
            var id = $"B{i % 45:D3}";   // 15 listings are delivered twice, with a different modTime and price
            var mod = i <= 45 ? "2026-12-01-09:00:00" : "2026-12-02-09:00:00";
            var price = i <= 45 ? "500000" : "600000";
            var xml = Reaxml.List(Reaxml.Listing(id, price: price).Replace("2026-12-01-09:00:00", mod));
            _source.Put($"LP-2318_2026-12-09-12-{i / 60:D2}-{i % 60:D2}.xml", xml);
        }
        var run = await _h.RunAsync();

        Assert.True(run.Success, run.Message);
        Assert.Equal(1, _source.Opens);
        Assert.Equal((60, 60), (run.FilesFound, run.FilesProcessed));
        Assert.Equal(0, run.FilesFailed);
        Assert.Equal(45, await _h.QueryAsync(db => db.Properties.CountAsync()));
        // the newer modTime wins, whatever order the files are processed in
        var repeated = await _h.QueryAsync(db => db.Properties.Where(p => p.Price == 600000).CountAsync());
        Assert.Equal(15, repeated);
    }

    [Fact]
    public async Task Credentials_on_the_root_element_never_reach_the_database_logs_archive_or_history()
    {
        const string user = "ZZUSER-7731", pass = "ZZPASS-9942";
        string Poison(string f) => Text(f).Replace("username=\"\" password=\"\"", $"username=\"{user}\" password=\"{pass}\"");
        Assert.Contains(pass, Poison("reapit-2318-file1.xml"));
        _source.Put("one.xml", Poison("reapit-2318-file1.xml"));
        _source.Put("two.xml", Poison("reapit-2318-file2.xml"));
        _source.Put("broken.xml", $"<propertyList username=\"{user}\" password=\"{pass}\"><residential>");   // a failing file's message must not echo them either
        await _h.RunAsync();
        await _h.RunAsync();

        var db = await _h.QueryAsync(async d => JsonSerializer.Serialize(new
        {
            p = await d.Properties.Include(x => x.Agents).Include(x => x.Images).Include(x => x.Inspections).AsNoTracking().ToListAsync(),
            f = await d.ProcessedFiles.AsNoTracking().ToListAsync(),
            r = await d.SyncRuns.AsNoTracking().ToListAsync(),
        }, new JsonSerializerOptions { ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles }));
        Assert.DoesNotContain(user, db);
        Assert.DoesNotContain(pass, db);
        Assert.Equal(All, await Ids());

        var logs = string.Join("\n", _h.LogLines);
        Assert.NotEmpty(logs);
        Assert.DoesNotContain(user, logs);
        Assert.DoesNotContain(pass, logs);

        var archived = Directory.EnumerateFiles(_h.DataDir, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".jpg") && !f.EndsWith(".webp")).Select(File.ReadAllText).ToList();
        Assert.NotEmpty(archived);
        Assert.All(archived, t => { Assert.DoesNotContain(user, t); Assert.DoesNotContain(pass, t); });
    }
}
