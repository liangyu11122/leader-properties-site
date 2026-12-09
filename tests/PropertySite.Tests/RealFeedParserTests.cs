using System.Text;
using PropertySite.Api.Domain;
using PropertySite.Api.Parsing;

namespace PropertySite.Tests;

/// <summary>Parses the sanitised copies of the first real Reapit/Agentbox files (see Feeds/). Every assertion is a quirk of the real template.</summary>
public class RealFeedParserTests
{
    public static string FeedPath(string name) =>
        Path.Combine(ApiFixture.RepoFolder("tests"), "PropertySite.Tests", "Feeds", name);

    public static FeedDocument Load(string name) => new(name, File.ReadAllBytes(FeedPath(name)));

    private static readonly ReaxmlFeedParser Parser = new();

    private static ParsedListing Listing(string file, string id) => Parser.Parse(Load(file)).Single(l => l.ExternalId == id);
    private static ParsedListing Austral => Listing("reapit-2318-file1.xml", "1P10983");
    private static ParsedListing Strathfield => Listing("reapit-2318-file1.xml", "1P10948");
    private static ParsedListing Burwood => Listing("reapit-2318-file2.xml", "1P10966");

    [Fact]
    public void Real_files_with_a_DOCTYPE_are_recognised_and_yield_the_expected_listings()
    {
        Assert.True(Parser.CanParse(Load("reapit-2318-file1.xml")));
        Assert.True(Parser.CanParse(Load("reapit-2318-file2.xml")));
        Assert.Equal(["1P10948", "1P10983"], Parser.Parse(Load("reapit-2318-file1.xml")).Select(l => l.ExternalId).Order());
        Assert.Equal(["1P10966"], Parser.Parse(Load("reapit-2318-file2.xml")).Select(l => l.ExternalId));
    }

    [Fact]
    public void Combined_unit_and_street_number_is_split_for_display_and_search()
    {
        var s = Strathfield;
        Assert.Equal(("203", "39", "Cooper", "Street"), (s.UnitNo, s.StreetNo, s.StreetName, s.StreetType));
        var b = Burwood;
        Assert.Equal(("606A", "1-17", "Elsie", "Street"), (b.UnitNo, b.StreetNo, b.StreetName, b.StreetType));
        Assert.Equal(("Burwood", "NSW", "2134"), (b.Suburb, b.State, b.Postcode));
    }

    [Fact]
    public void Price_view_text_wins_and_drives_the_numbers()
    {
        var rent = Austral;
        Assert.Equal(ListingType.Rent, rent.ListingType);
        Assert.Equal("$780 pw", rent.PriceText);
        Assert.Equal(780, rent.Price);                 // not the 750 in <rent>
        Assert.Null(rent.PriceMax);

        var sale = Strathfield;
        Assert.Equal("$600,000 - $650,000", sale.PriceText);
        Assert.Equal((600000, 650000), (sale.Price, sale.PriceMax));   // not the 580000 in <price>
    }

    [Fact]
    public void A_price_view_without_dollar_signs_is_completed()
    {
        var b = Burwood;
        Assert.Equal("$950,000 - $980,000", b.PriceText);
        Assert.Equal((950000, 980000), (b.Price, b.PriceMax));
    }

    [Theory]
    [InlineData("950,000 - 980,000", "$950,000 - $980,000", 950000d, 980000d)]
    [InlineData("$600,000 - $650,000", "$600,000 - $650,000", 600000d, 650000d)]
    [InlineData("$975,000", "$975,000", 975000d, null)]
    [InlineData("Offers over $890,000", "Offers over $890,000", 890000d, null)]
    [InlineData("Auction Sat", "Auction Sat", null, null)]
    public void Price_view_parsing(string view, string text, double? low, double? high)
    {
        var p = ParseHelpers.ParsePriceView(view);
        Assert.Equal(text, p.Text);
        Assert.Equal(low, p.Low);
        Assert.Equal(high, p.High);
    }

    [Fact]
    public void Rental_extras_are_handled()
    {
        var r = Austral;
        Assert.Null(r.Bond);                           // bond 0 -> not shown
        Assert.Equal(new DateTime(2026, 11, 10), r.AvailableFrom!.Value.Date);
        Assert.Equal(372, r.LandAreaSqm);
        Assert.Equal((4, 2, 1), (r.Bedrooms, r.Bathrooms, r.CarSpaces));
    }

    [Fact]
    public void Parking_counts_open_spaces_and_unknown_areas_stay_unknown()
    {
        var s = Strathfield;
        Assert.Equal(1, s.CarSpaces);                  // garages 0, openSpaces 1
        Assert.Null(s.LandAreaSqm);
        Assert.Null(s.BuildingAreaSqm);
    }

    [Fact]
    public void Coordinates_come_from_extraFields_and_flags_stay_visible()
    {
        var s = Strathfield;
        Assert.Equal(-33.866371154785, s.Latitude!.Value, 6);
        Assert.Equal(151.09226989746, s.Longitude!.Value, 6);
        Assert.Equal(ListingStatus.Current, s.Status);
        Assert.True(s.DisplayAddress);
    }

    [Fact]
    public void Hidden_or_off_market_flags_withdraw_the_listing()
    {
        foreach (var flag in new[] { "hiddenListing", "OffMarketListing" })
        {
            var xml = Encoding.UTF8.GetString(Load("reapit-2318-file2.xml").Content)
                .Replace("<extraFields name=\"geoLat\"", $"<extraFields name=\"{flag}\" value=\"1\"/><extraFields name=\"geoLat\"");
            Assert.Equal(ListingStatus.Withdrawn, Parser.Parse(new FeedDocument("x.xml", Encoding.UTF8.GetBytes(xml))).Single().Status);
        }
        Assert.Equal(ListingStatus.Current, Burwood.Status);   // the flags are 0 in the real file
    }

    [Fact]
    public void Features_are_flags_counts_and_split_other_features()
    {
        var b = Burwood;
        Assert.Contains("Air conditioning", b.Features, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Built in robes", b.Features, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Ensuite", b.Features, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Intercom", b.Features, StringComparer.OrdinalIgnoreCase);
        foreach (var f in new[] { "Car Parking - Basement", "Close to Schools", "Close to Shops", "Close to Transport", "Security System" })
            Assert.Contains(f, b.Features);
        Assert.DoesNotContain(b.Features, f => f.Contains("toilet", StringComparison.OrdinalIgnoreCase));    // toilets=0
        Assert.DoesNotContain(b.Features, f => f.Contains("living", StringComparison.OrdinalIgnoreCase));    // livingAreas=0
        Assert.DoesNotContain(b.Features, f => f.Contains(',')); // no unsplit list
        Assert.Equal(b.Features.Count, b.Features.Distinct().Count());
    }

    [Fact]
    public void A_counter_feature_always_carries_its_number()
    {
        var all = Parser.Parse(Load("reapit-2318-file1.xml")).SelectMany(l => l.Features).ToList();
        Assert.DoesNotContain("Toilets", all);
        Assert.DoesNotContain("Toilet", all);
    }

    [Fact]
    public void Agents_are_normalised_formatted_and_empty_slots_skipped()
    {
        var a = Strathfield.Agents;
        Assert.Equal(["Alan Lin", "Michelle Cai"], a.Select(x => x.Name));
        Assert.Equal("0400 000 003", a[1].Mobile);      // came as 0400000003
        Assert.Equal("02 9000 0000", a[1].Phone);
        Assert.Equal(["John Zhou", "Alan Lin"], Austral.Agents.Select(x => x.Name));

        var b = Burwood.Agents;
        Assert.Equal(["Michelle Cai", "Haixia Qiao"], b.Select(x => x.Name));
        Assert.Equal("0400 000 003", b[0].Mobile);
        Assert.Equal("0400 000 004", b[1].Mobile);
        Assert.All(b, x => Assert.Equal("02 9000 0000", x.Phone));
    }

    [Theory]
    [InlineData("Wan Hao (michelle) Cai", "Michelle Cai")]
    [InlineData("(alan) Xiaonan Lin ", "Alan Lin")]
    [InlineData("Xiang (john) Zhou", "John Zhou")]
    [InlineData("  Haixia   Qiao ", "Haixia Qiao")]
    [InlineData("Alan Lin", "Alan Lin")]
    public void Agent_name_normalisation(string raw, string expected) => Assert.Equal(expected, ParseHelpers.NormalizeAgentName(raw));

    [Theory]
    [InlineData("0410768768", "0410 768 768")]
    [InlineData("0410 768 768", "0410 768 768")]
    [InlineData("02 9745 5038", "02 9745 5038")]
    [InlineData("0297455038", "02 9745 5038")]
    [InlineData("+61 410 768 768", "0410 768 768")]
    public void Phone_formatting(string raw, string expected) => Assert.Equal(expected, ParseHelpers.FormatAuPhone(raw));

    [Fact]
    public void Inspections_use_sydney_wall_clock_times()
    {
        Assert.Equal([new DateTime(2026, 12, 9, 12, 0, 0), new DateTime(2026, 12, 12, 11, 0, 0)], Austral.Inspections.Select(i => i.Start));
        Assert.Equal([new DateTime(2026, 12, 9, 12, 30, 0), new DateTime(2026, 12, 12, 11, 30, 0)], Austral.Inspections.Select(i => i.End));
        // "12-Dec-2026 12:45PM to 01:15PM" crosses the noon boundary
        var second = Strathfield.Inspections[1];
        Assert.Equal((new DateTime(2026, 12, 12, 12, 45, 0), new DateTime(2026, 12, 12, 13, 15, 0)), (second.Start, second.End));
        // zero-padded afternoon hour
        Assert.Equal((new DateTime(2026, 12, 9, 15, 0, 0), new DateTime(2026, 12, 9, 15, 30, 0)), (Burwood.Inspections[0].Start, Burwood.Inspections[0].End));
    }

    [Fact]
    public void ModTime_is_sydney_time_and_converted_to_utc()
    {
        Assert.Equal(new DateTime(2026, 12, 9, 1, 18, 5, DateTimeKind.Utc), Burwood.ModifiedUtc);
        Assert.Equal(DateTimeKind.Utc, Burwood.ModifiedUtc!.Value.Kind);
    }

    [Fact]
    public void Images_skip_placeholders_and_keep_main_first_then_alphabetical()
    {
        var b = Burwood;
        var photos = b.Images.Where(i => !i.IsFloorplan).ToList();
        Assert.Equal(20, photos.Count);
        Assert.Single(b.Images, i => i.IsFloorplan);
        Assert.All(b.Images, i => Assert.StartsWith("https://", i.Source));   // no bogus "<id>_<n>.jpg" side-file references
        Assert.Contains("/", photos[0].Source);

        var xml = Encoding.UTF8.GetString(Load("reapit-2318-file2.xml").Content);
        var order = System.Text.RegularExpressions.Regex.Matches(xml, "<img [^>]*?\\bid=\"(\\w+)\"[^>]*?\\burl=").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal("m", order[0]);
        Assert.Equal(photos.Count, order.Count);
        Assert.Equal(order.Skip(1).Order(StringComparer.Ordinal), order.Skip(1));
    }

    [Fact]
    public void An_old_style_element_without_url_keeps_the_conventional_side_file_name()
    {
        var xml = "<propertyList><residential status=\"current\"><uniqueID>OLD1</uniqueID><address><suburb>X</suburb></address>" +
                  "<objects><img id=\"m\" modTime=\"2026-12-01-09:00:00\" format=\"jpg\"/><img id=\"a\"/></objects></residential></propertyList>";
        var l = Parser.Parse(new FeedDocument("a.xml", Encoding.UTF8.GetBytes(xml))).Single();
        Assert.Equal(["OLD1_m.jpg"], l.Images.Select(i => i.Source));
    }

    [Fact]
    public void Description_keeps_paragraphs_and_bullets()
    {
        var d = Burwood.Description!;
        Assert.Contains("Property Features:", d);
        Assert.Contains("Location Highlights:", d);
        Assert.Contains("Quarterly Outgoings (approx.):", d);
        Assert.Contains("•", d);
        Assert.Contains("Disclaimer:", d);
        Assert.Contains('\n', d);
    }

    [Fact]
    public void Root_credentials_are_never_parsed_into_anything()
    {
        var xml = Encoding.UTF8.GetString(Load("reapit-2318-file1.xml").Content)
            .Replace("username=\"\" password=\"\"", "username=\"SECRETUSER\" password=\"SECRETPASS\"");
        var all = Parser.Parse(new FeedDocument("c.xml", Encoding.UTF8.GetBytes(xml)));
        var dump = System.Text.Json.JsonSerializer.Serialize(all);
        Assert.DoesNotContain("SECRETUSER", dump);
        Assert.DoesNotContain("SECRETPASS", dump);
    }

    [Fact]
    public void A_hostile_DOCTYPE_cannot_expand_entities_or_fetch_anything_and_fails_clearly()
    {
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE propertyList [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">" +
                   "<!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\"><!ENTITY d \"&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;\">]>" +
                   "<propertyList><residential status=\"current\"><uniqueID>&d;</uniqueID></residential></propertyList>";
        var doc = new FeedDocument("bomb.xml", Encoding.UTF8.GetBytes(bomb));
        Assert.True(Parser.CanParse(doc));
        var ex = Assert.Throws<FormatException>(() => Parser.Parse(doc));
        Assert.Contains("Invalid REAXML in bomb.xml", ex.Message);

        var xxe = "<?xml version=\"1.0\"?><!DOCTYPE propertyList [<!ENTITY x SYSTEM \"file:///C:/Windows/win.ini\">]>" +
                  "<propertyList><residential status=\"current\"><uniqueID>A</uniqueID><headline>&x;</headline></residential></propertyList>";
        var ex2 = Assert.Throws<FormatException>(() => Parser.Parse(new FeedDocument("xxe.xml", Encoding.UTF8.GetBytes(xxe))));
        Assert.DoesNotContain("[fonts]", ex2.Message);
    }

    [Fact]
    public void An_external_DTD_reference_is_not_fetched()
    {
        // the real files declare http://reaxml.realestate.com.au/propertyList.dtd; with a resolver that fetched it this would hang or throw offline
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE propertyList SYSTEM \"http://127.0.0.1:1/never.dtd\"><propertyList><residential status=\"current\"><uniqueID>D1</uniqueID><address><suburb>X</suburb></address></residential></propertyList>";
        Assert.Equal(["D1"], Parser.Parse(new FeedDocument("d.xml", Encoding.UTF8.GetBytes(xml))).Select(l => l.ExternalId));
    }
}
