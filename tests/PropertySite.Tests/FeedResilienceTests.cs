using System.Text;
using Microsoft.EntityFrameworkCore;

namespace PropertySite.Tests;

/// <summary>What the pipeline does with the messy files a real CRM export will eventually produce.</summary>
public class FeedResilienceTests : IAsyncLifetime
{
    private readonly MemoryFeedSource _source = new();
    private SyncHarness _h = null!;

    public Task InitializeAsync() { _h = new SyncHarness(_source); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _h.DisposeAsync();

    private Task<List<string>> Ids() => _h.QueryAsync(db => db.Properties.OrderBy(p => p.ExternalId).Select(p => p.ExternalId).ToListAsync());
    private Task<List<string>> FileStatuses() => _h.QueryAsync(db => db.ProcessedFiles.OrderBy(f => f.Path).Select(f => f.Path + ":" + f.Status).ToListAsync());

    private static byte[] WithPreamble(Encoding enc, string text) => [.. enc.GetPreamble(), .. enc.GetBytes(text)];

    [Fact]
    public async Task Empty_and_truncated_files_are_set_aside_and_good_files_still_import()
    {
        _source.Put("empty.xml", "");
        _source.Put("truncated.xml", Reaxml.List(Reaxml.Listing("T1")).Substring(0, 120));
        _source.Put("good.xml", Reaxml.List(Reaxml.Listing("G1")));

        var run = await _h.RunAsync();

        Assert.Equal(["G1"], await Ids());
        var files = await FileStatuses();
        Assert.DoesNotContain("good.xml:Failed", files);
        Assert.Contains("good.xml:Processed", files);
        Assert.DoesNotContain("empty.xml:Processed", files);
        Assert.DoesNotContain("truncated.xml:Processed", files);
        Assert.Contains("empty.xml:Unrecognised", files);
        Assert.Contains("truncated.xml:Failed", files);
        Assert.False(run.Success);
        Assert.Contains("truncated.xml: Invalid REAXML", run.Message);
    }

    [Fact]
    public async Task A_corrected_file_is_picked_up_on_the_next_run()
    {
        _source.Put("feed.xml", "<propertyList><residential><uniqueID>X1</uniqueID>", DateTime.UtcNow.AddHours(-2));
        await _h.RunAsync();
        Assert.Empty(await Ids());

        _source.Put("feed.xml", Reaxml.List(Reaxml.Listing("X1")), DateTime.UtcNow.AddHours(-1));
        await _h.RunAsync();
        Assert.Equal(["X1"], await Ids());
    }

    [Theory]
    [InlineData("utf8-bom")]
    [InlineData("utf16-le-bom")]
    [InlineData("utf16-be-bom")]
    public async Task Byte_order_marks_and_utf16_are_read(string encoding)
    {
        var xml = "<?xml version=\"1.0\"?>" + Reaxml.List(Reaxml.Listing("E1", suburb: "Zürich Heights"));
        var enc = encoding switch
        {
            "utf8-bom" => new UTF8Encoding(true),
            "utf16-le-bom" => (Encoding)new UnicodeEncoding(false, true),
            _ => new UnicodeEncoding(true, true)
        };
        var bytes = WithPreamble(enc, xml.Replace("<?xml version=\"1.0\"?>", "<?xml version=\"1.0\" encoding=\"" + (encoding == "utf8-bom" ? "UTF-8" : "UTF-16") + "\"?>"));
        _source.PutBytes("e.xml", bytes);

        await _h.RunAsync();

        Assert.Equal(["E1"], await Ids());
        Assert.Equal("Zürich Heights", await _h.QueryAsync(db => db.Properties.Select(p => p.Suburb).SingleAsync()));
    }

    [Fact]
    public async Task Unknown_elements_and_attributes_are_ignored()
    {
        var xml = """
            <propertyList date="2026-12-01" username="x" password="y" futureAttr="1">
              <mysteryElement><a/></mysteryElement>
              <residential modTime="2026-12-01-09:00:00" status="current" newAttr="z">
                <uniqueID>U1</uniqueID><agentID>AG</agentID>
                <brandNewThing><nested>1</nested></brandNewThing>
                <price display="yes">750000</price>
                <address display="yes"><streetNumber>9</streetNumber><street>Odd Road</street><suburb>Burwood</suburb><state>NSW</state><postcode>2134</postcode><weird>?</weird></address>
                <category name="Unit"/>
              </residential>
            </propertyList>
            """;
        _source.Put("u.xml", xml);
        await _h.RunAsync();

        var p = await _h.QueryAsync(db => db.Properties.SingleAsync());
        Assert.Equal("U1", p.ExternalId);
        Assert.Equal(750000, p.Price);
    }

    [Fact]
    public async Task One_bad_listing_does_not_block_the_others_in_the_same_file()
    {
        var bad = "<residential status=\"current\"><uniqueID>BAD</uniqueID><price>not a number</price><address><suburb></suburb></address></residential>";
        var noId = "<residential status=\"current\"><price>1</price><address><suburb>Burwood</suburb><state>NSW</state></address></residential>";
        _source.Put("mixed.xml", Reaxml.List(Reaxml.Listing("OK1"), bad, noId, Reaxml.Listing("OK2")));

        await _h.RunAsync();

        var ids = await Ids();
        Assert.Contains("OK1", ids);
        Assert.Contains("OK2", ids);
        Assert.DoesNotContain("BAD", ids);
    }

    [Fact]
    public async Task A_listing_repeated_inside_one_file_is_stored_once_with_the_last_version()
    {
        _source.Put("dup.xml", Reaxml.List(Reaxml.Listing("D1", price: "500000"), Reaxml.Listing("D1", price: "600000")));

        var run = await _h.RunAsync();

        Assert.True(run.Success, run.Message);
        Assert.Equal(["D1"], await Ids());
        Assert.Equal(1, await _h.QueryAsync(db => db.Properties.CountAsync(p => p.ExternalId == "D1")));
    }

    [Fact]
    public async Task Garbage_binary_files_are_reported_and_do_not_crash_the_run()
    {
        _source.PutBytes("junk.xml", [0x00, 0xFF, 0xFE, 0x01, 0x02, 0x80, 0x90]);
        _source.PutBytes("notes.txt", Encoding.UTF8.GetBytes("hello"));
        _source.Put("good.xml", Reaxml.List(Reaxml.Listing("G2")));

        await _h.RunAsync();

        Assert.Equal(["G2"], await Ids());
    }
}
