using System.Text;
using PropertySite.Api.Domain;
using PropertySite.Api.Parsing;

namespace PropertySite.Tests;

public class ParserTests
{
    private static FeedDocument Doc(string name, string content) => new(name, Encoding.UTF8.GetBytes(content));

    private const string Reaxml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <propertyList>
          <residential modTime="2026-12-01-09:30:00" status="current">
            <agentID>LEADER</agentID>
            <uniqueID>1P10948</uniqueID>
            <price display="yes">899000</price>
            <priceView>Offers over $890,000</priceView>
            <address display="yes">
              <subNumber>203</subNumber><streetNumber>39</streetNumber><street>Cooper Street</street>
              <suburb>STRATHFIELD</suburb><state>nsw</state><postcode>2135</postcode>
            </address>
            <category name="Apartment"/>
            <headline>Nice</headline>
            <features><bedrooms>2</bedrooms><bathrooms>2</bathrooms><garages>1</garages><balcony>1</balcony><pool>no</pool></features>
            <inspectionTimes><inspection>Sat 12-Dec-2026 10:00am to 10:30am</inspection></inspectionTimes>
            <listingAgent id="1"><name>Jane Agent</name><telephone type="mobile">0400000000</telephone><email>jane@example.com</email></listingAgent>
            <images><img id="m" file="1P10948_m.jpg" format="jpg"/><img id="a" url="https://example.com/a.jpg"/></images>
          </residential>
          <rental status="current">
            <uniqueID>2R1</uniqueID>
            <rent period="weekly">650</rent>
            <address display="no"><streetNumber>5</streetNumber><street>Hidden Lane</street><suburb>Burwood</suburb><state>NSW</state><postcode>2134</postcode></address>
            <category name="House"/>
          </rental>
          <residential status="current"><price display="no">1150000</price><address><suburb>X</suburb></address></residential>
        </propertyList>
        """;

    [Fact]
    public void Reaxml_maps_core_fields()
    {
        var parser = new ReaxmlFeedParser();
        var doc = Doc("a.xml", Reaxml);
        Assert.True(parser.CanParse(doc));

        var l = parser.Parse(doc).Single(x => x.ExternalId == "1P10948");
        Assert.Equal(ListingType.Sale, l.ListingType);
        Assert.Equal(ListingStatus.Current, l.Status);
        Assert.Equal("203", l.UnitNo);
        Assert.Equal("39", l.StreetNo);
        Assert.Equal("Cooper", l.StreetName);
        Assert.Equal("Street", l.StreetType);
        Assert.Equal("Strathfield", l.Suburb);
        Assert.Equal("NSW", l.State);
        Assert.Equal(890000, l.Price);
        Assert.Equal("Offers over $890,000", l.PriceText);
        Assert.Equal((2, 2, 1), (l.Bedrooms, l.Bathrooms, l.CarSpaces));
        Assert.Contains("Balcony", l.Features);
        Assert.DoesNotContain(l.Features, f => f.Contains("Pool", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Jane Agent", l.Agents.Single().Name);
        Assert.Equal(2, l.Images.Count);
        Assert.Equal("1P10948_m.jpg", l.Images[0].Source);
    }

    [Fact]
    public void Reaxml_parses_open_home_times()
    {
        var l = new ReaxmlFeedParser().Parse(Doc("a.xml", Reaxml)).First();
        var i = Assert.Single(l.Inspections);
        Assert.Equal(new DateTime(2026, 12, 12, 10, 0, 0), i.Start);
        Assert.Equal(new DateTime(2026, 12, 12, 10, 30, 0), i.End);
    }

    [Fact]
    public void Reaxml_rental_and_hidden_flags()
    {
        var all = new ReaxmlFeedParser().Parse(Doc("a.xml", Reaxml));
        var rent = all.Single(x => x.ExternalId == "2R1");
        Assert.Equal(ListingType.Rent, rent.ListingType);
        Assert.Equal(650, rent.Price);
        Assert.False(rent.DisplayAddress);
    }

    [Fact]
    public void Reaxml_hides_numeric_price_when_price_display_is_no()
    {
        var withheld = new ReaxmlFeedParser().Parse(Doc("a.xml", Reaxml)).Where(x => x.ExternalId.Length > 0).ToList();
        // third listing has no uniqueID and is skipped; make one with an id to check price withholding
        var xml = Reaxml.Replace("<residential status=\"current\"><price", "<residential status=\"current\"><uniqueID>H1</uniqueID><price");
        var h = new ReaxmlFeedParser().Parse(Doc("b.xml", xml)).Single(x => x.ExternalId == "H1");
        Assert.Null(h.Price);
        Assert.Equal("Contact Agent", h.PriceText);
        Assert.Equal(2, withheld.Count);
    }

    [Fact]
    public void Reaxml_does_not_claim_other_formats()
    {
        Assert.False(new ReaxmlFeedParser().CanParse(Doc("a.json", "[{\"id\":1}]")));
        Assert.False(new ReaxmlFeedParser().CanParse(Doc("a.csv", "id,name\n1,x")));
    }

    [Fact]
    public void Csv_uses_agentbox_style_headers()
    {
        var csv = "Listing ID,Listing Type,Unit No,Street No,Street Name,Street Type,Suburb,State,Postcode,Address Display,Price,Bedrooms\n" +
                  "C1,Rent,3,9,Elm,Street,Penrith,NSW,2750,Hide Address in Portal Exports,$680 per week,3\n";
        var parser = new CsvFeedParser();
        var doc = Doc("l.csv", csv);
        Assert.True(parser.CanParse(doc));
        var l = Assert.Single(parser.Parse(doc));
        Assert.Equal("C1", l.ExternalId);
        Assert.Equal(ListingType.Rent, l.ListingType);
        Assert.False(l.DisplayAddress);
        Assert.Equal(680, l.Price);
        Assert.Equal("Elm", l.StreetName);
        Assert.Equal(3, l.Bedrooms);
    }

    [Fact]
    public void Json_accepts_array_and_wrapped_object()
    {
        var parser = new JsonFeedParser();
        var arr = Doc("l.json", """[{"id":"J1","listingType":"sale","suburb":"Croydon","state":"NSW","postcode":"2132","price":1750000,"features":["A","B"]}]""");
        var l = Assert.Single(parser.Parse(arr));
        Assert.Equal("J1", l.ExternalId);
        Assert.Equal(new[] { "A", "B" }, l.Features);

        var wrapped = Doc("l.json", """{"listings":[{"id":"J2","suburb":"Burwood"}]}""");
        Assert.Equal("J2", Assert.Single(parser.Parse(wrapped)).ExternalId);
    }

    [Theory]
    [InlineData("$1,250,000", 1250000)]
    [InlineData("650", 650)]
    [InlineData("$1.45m", 1450000)]
    public void ParseMoney_handles_common_formats(string text, double expected) =>
        Assert.Equal(expected, ParseHelpers.ParseMoney(text));
}
