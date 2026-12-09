using System.Text;
using System.Xml;
using System.Xml.Linq;
using PropertySite.Api.Domain;
using static PropertySite.Api.Parsing.ParseHelpers;

namespace PropertySite.Api.Parsing;

/// <summary>
/// Best-effort REAXML parser (the format Agentbox and most Australian CRMs export):
/// &lt;propertyList&gt; containing &lt;residential&gt;, &lt;rental&gt;, &lt;land&gt;, &lt;rural&gt;, &lt;commercial&gt;, ...
/// Element lookup is case-insensitive and missing elements are tolerated. Adjust here once the real feed is known.
/// </summary>
public class ReaxmlFeedParser : IFeedParser
{
    public string Name => "REAXML";

    private static readonly HashSet<string> ListingElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "residential", "rental", "holidayRental", "land", "rural", "commercial", "commercialLand", "business", "sale", "lease"
    };

    private static readonly HashSet<string> RentElements = new(StringComparer.OrdinalIgnoreCase) { "rental", "holidayRental", "lease" };

    public bool CanParse(FeedDocument doc)
    {
        if (!doc.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !LooksLikeXml(doc.Content)) return false;
        try
        {
            var root = Load(doc).Root;
            return root != null && (root.Name.LocalName.Equals("propertyList", StringComparison.OrdinalIgnoreCase)
                                    || ListingElements.Contains(root.Name.LocalName));
        }
        catch (XmlException)
        {
            // Not well-formed. If it still looks like a REAXML document, claim it so that Parse reports the real problem
            // (a Failed file with a clear message) instead of the file being silently "unrecognised".
            var head = Encoding.UTF8.GetString(doc.Content, 0, Math.Min(doc.Content.Length, 4096));
            return head.Contains("<propertyList", StringComparison.OrdinalIgnoreCase)
                   || ListingElements.Any(e => head.Contains("<" + e, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static bool LooksLikeXml(byte[] c) => Encoding.UTF8.GetString(c, 0, Math.Min(c.Length, 200)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('<');

    /// <summary>
    /// Real REAXML files start with a DOCTYPE pointing at reaxml.realestate.com.au. The DTD is never fetched or processed
    /// (DtdProcessing.Ignore, no resolver), so neither external entities nor entity expansion bombs are possible.
    /// </summary>
    private static XDocument Load(FeedDocument doc)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 50_000_000,
        };
        using var ms = new MemoryStream(doc.Content);
        using var reader = XmlReader.Create(ms, settings);
        return XDocument.Load(reader);
    }

    public IReadOnlyList<ParsedListing> Parse(FeedDocument doc)
    {
        XElement root;
        try { root = Load(doc).Root ?? throw new FormatException("Empty XML document"); }
        catch (XmlException ex) { throw new FormatException($"Invalid REAXML in {doc.Name}: {ex.Message}", ex); }
        var elements = ListingElements.Contains(root.Name.LocalName)
            ? [root]
            : root.Elements().Where(e => ListingElements.Contains(e.Name.LocalName)).ToList();
        return elements.Select(ParseListing).Where(l => l.ExternalId.Length > 0).ToList();
    }

    private static readonly Dictionary<string, string> FlagLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["petFriendly"] = "Pets allowed", ["smokers"] = "Smoking allowed"
    };

    /// <summary>Elements that hold a number of rooms rather than a yes/no flag: shown as "2 toilets", and not at all when 0.</summary>
    private static readonly Dictionary<string, (string One, string Many)> Counters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["toilets"] = ("toilet", "toilets"), ["livingAreas"] = ("living area", "living areas"), ["studies"] = ("study", "studies")
    };

    private static ParsedListing ParseListing(XElement el)
    {
        var l = new ParsedListing
        {
            ListingType = RentElements.Contains(el.Name.LocalName) ? ListingType.Rent : ListingType.Sale,
            Status = ParseStatus(Attr(el, "status")),
            ModifiedUtc = ParseModified(Attr(el, "modTime")),
            ExternalId = Text(Child(el, "uniqueID")) ?? "",
            AgentOfficeId = Text(Child(el, "agentID")),
            PropertyType = NormalizePropertyType(Attr(Child(el, "category"), "name") ?? Text(Child(el, "category"))),
            Headline = Text(Child(el, "headline")),
            Description = Text(Child(el, "description")),
            UnderOffer = ParseBool(Attr(Child(el, "underOffer"), "value"))
        };

        // Address
        var addr = Child(el, "address");
        if (addr != null)
        {
            l.DisplayAddress = ParseBool(Attr(addr, "display"), true);
            l.UnitNo = Text(Child(addr, "subNumber")) ?? Text(Child(addr, "unitNumber"));
            l.StreetNo = Text(Child(addr, "streetNumber")) ?? Text(Child(addr, "lotNumber"));
            // Agentbox puts "203/39" or "606A/1-17" (unit/number) in streetNumber
            if (l.UnitNo == null && l.StreetNo != null && l.StreetNo.IndexOf('/') is var slash and > 0 && slash < l.StreetNo.Length - 1)
                (l.UnitNo, l.StreetNo) = (l.StreetNo[..slash].Trim(), l.StreetNo[(slash + 1)..].Trim());
            var street = Text(Child(addr, "street"));
            var type = Text(Child(addr, "streetType"));
            if (type != null) { l.StreetName = street; l.StreetType = type; }
            else (l.StreetName, l.StreetType) = SplitStreet(street);
            l.Suburb = TitleCase(Text(Child(addr, "suburb")));
            l.State = (Text(Child(addr, "state")) ?? "").ToUpperInvariant();
            l.Postcode = Text(Child(addr, "postcode"));
        }

        // Coordinates and flags: Agentbox/Reapit carry them in <extraFields name=".." value=".."/>; other exports use plain elements. Empty values are skipped.
        foreach (var d in el.Descendants())
        {
            var n = d.Name.LocalName.ToLowerInvariant();
            var isExtra = n is "extrafield" or "extrafields";
            var key = isExtra ? (Attr(d, "name") ?? "").ToLowerInvariant() : n;
            var value = Clean(isExtra ? (Attr(d, "value") ?? d.Value) : d.Value);
            if (value == null) continue;
            if (key is "latitude" or "lat" or "geolat") l.Latitude ??= ParseDouble(value);
            else if (key is "longitude" or "lng" or "lon" or "long" or "geolong" or "geolng") l.Longitude ??= ParseDouble(value);
            else if (key is "hidenearby" or "hidewhatsaround" or "hide_whats_around" or "hidewhatsnearby") l.HideNearby = ParseBool(value);
            else if (isExtra && key is "hiddenlisting" or "offmarketlisting" && ParseBool(value)) l.Status = ListingStatus.Withdrawn;
        }

        // Price: what the visitor sees (priceView) is also what search, filters and sorting use. price/rent is only the fallback.
        var priceEl = Child(el, "price");
        var rentEl = Child(el, "rent");
        var priceDisplay = ParseBool(Attr(l.ListingType == ListingType.Rent && rentEl != null ? rentEl : priceEl, "display"), true);
        var view = ParsePriceView(Text(Child(el, "priceView")));
        if (l.ListingType == ListingType.Rent)
        {
            double? ToWeekly(double? v, bool monthly) => v == null ? null : monthly ? Math.Round(v.Value * 12 / 52) : v;
            if (view.Low != null)
            {
                l.Price = ToWeekly(view.Low, view.Monthly);
                l.PriceMax = ToWeekly(view.High, view.Monthly);
            }
            else
            {
                var rent = ParseMoney(Text(rentEl) ?? Text(priceEl));
                var period = (Attr(rentEl, "period") ?? "weekly").ToLowerInvariant();
                if (rent != null)
                    l.Price = period switch { "monthly" => Math.Round(rent.Value * 12 / 52), "yearly" or "annual" => Math.Round(rent.Value / 52), _ => rent };
            }
            var bond = ParseMoney(Text(Child(el, "bond")));
            l.Bond = bond is > 0 ? bond : null;
            l.AvailableFrom = ParseDate(Text(Child(el, "dateAvailable")) ?? Attr(Child(el, "dateAvailable"), "date"));
            l.PriceText = view.Bare ? view.Text + " pw" : view.Text;
        }
        else
        {
            if (view.Low != null) { l.Price = view.Low; l.PriceMax = view.High; }
            else l.Price = ParseMoney(Text(priceEl));
            l.PriceText = view.Text;
        }
        if (l.PriceMax != null && l.PriceMax <= l.Price) l.PriceMax = null;
        // Price withheld by the agent: do not expose the numeric value through the API either
        if (!priceDisplay) { l.PriceText = view.Text ?? "Contact Agent"; l.Price = null; l.PriceMax = null; }

        var auction = Child(el, "auction");
        l.AuctionDateTime = ParseDate(Attr(auction, "date") ?? Text(auction));

        var sold = Child(el, "soldDetails");
        if (sold != null)
        {
            l.SoldPrice = ParseMoney(Text(Child(sold, "price")));
            l.SoldDate = ParseDate(Attr(Child(sold, "date"), "value") ?? Text(Child(sold, "date")));
            if (l.Status == ListingStatus.Current && l.ListingType == ListingType.Sale && Attr(el, "status") == null) l.Status = ListingStatus.Sold;
        }

        // Features
        var feats = Child(el, "features");
        if (feats != null)
        {
            l.Bedrooms = ParseInt(Text(Child(feats, "bedrooms")));
            l.Bathrooms = ParseInt(Text(Child(feats, "bathrooms")));
            // garages, carports and open spaces are all parking
            var cars = new[] { "garages", "carports", "openSpaces" }.Select(n => ParseInt(Text(Child(feats, n)))).Where(v => v != null).ToList();
            l.CarSpaces = cars.Count > 0 ? cars.Sum() : null;
            foreach (var f in feats.Elements())
            {
                var n = f.Name.LocalName;
                if (n.Equals("bedrooms", StringComparison.OrdinalIgnoreCase) || n.Equals("bathrooms", StringComparison.OrdinalIgnoreCase)
                    || n.Equals("garages", StringComparison.OrdinalIgnoreCase) || n.Equals("carports", StringComparison.OrdinalIgnoreCase)
                    || n.Equals("openSpaces", StringComparison.OrdinalIgnoreCase)) continue;
                var v = f.Value.Trim();
                if (n.Equals("otherFeatures", StringComparison.OrdinalIgnoreCase))
                {
                    // free text such as "Car Parking - Basement, Close to Schools, Security System": one chip per item
                    l.Features.AddRange(v.Split([',', ';', '\n', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(s => s.Length < 80));
                    continue;
                }
                var flag = Attr(f, "value") ?? v;
                if (Counters.TryGetValue(n, out var counter))
                {
                    if (ParseInt(flag) is > 0 and var count) l.Features.Add($"{count} {(count == 1 ? counter.One : counter.Many)}");
                    continue;
                }
                if (ParseBool(flag)) l.Features.Add(FlagLabels.GetValueOrDefault(n) ?? HumanizeCamel(n));
                else if (!ParseBool(flag, true)) continue;
                else if (v.Length is > 0 and < 60 && !double.TryParse(v, out _)) l.Features.Add($"{HumanizeCamel(n)}: {v}");
            }
        }
        // rentals: <allowances><furnished>0</furnished><petFriendly>1</petFriendly><smokers>0</smokers></allowances>
        foreach (var f in Child(el, "allowances")?.Elements() ?? Enumerable.Empty<XElement>())
            if (ParseBool(Attr(f, "value") ?? f.Value))
                l.Features.Add(FlagLabels.GetValueOrDefault(f.Name.LocalName) ?? HumanizeCamel(f.Name.LocalName));

        var land = Area(Child(el, "landDetails"));
        l.LandAreaSqm = land is > 0 ? land : null;
        var building = Area(Child(el, "buildingDetails"));
        l.BuildingAreaSqm = building is > 0 ? building : null;

        // Images: <images><img/></images> and the older <objects><img/><floorplan/></objects>
        var imgContainers = new[] { Child(el, "images"), Child(el, "objects") }.Where(c => c != null);
        var images = new List<(string Id, ParsedImage Img)>();
        foreach (var c in imgContainers)
            foreach (var img in c!.Elements())
            {
                var kind = img.Name.LocalName.ToLowerInvariant();
                if (kind is not ("img" or "image" or "floorplan")) continue;
                var id = Attr(img, "id") ?? (images.Count + 1).ToString();
                var format = Attr(img, "format");
                var version = Attr(img, "modTime");
                var src = Attr(img, "url") ?? Attr(img, "file") ?? Attr(img, "href") ?? Clean(img.Value);
                // Reapit lists unused slots as bare placeholders (<img id="u"/>): nothing to fetch
                if (src == null && format == null && version == null) continue;
                // Conventional REAXML delivery: "<uniqueID>_<id>.<format>" sitting next to the xml.
                src ??= $"{l.ExternalId}_{id}.{(format ?? "jpg").TrimStart('.')}";
                images.Add((id, new ParsedImage(src, kind == "floorplan", format, version)));
            }
        l.Images = images
            .OrderBy(i => i.Img.IsFloorplan ? 1 : 0)
            .ThenBy(i => i.Id.Equals("m", StringComparison.OrdinalIgnoreCase) ? "" : i.Id.PadLeft(3, '0'), StringComparer.OrdinalIgnoreCase)
            .Select(i => i.Img).ToList();

        // Open homes
        foreach (var i in Child(el, "inspectionTimes")?.Elements() ?? Enumerable.Empty<XElement>())
            if (ParseInspection(i.Value) is { } insp) l.Inspections.Add(insp);

        // Agents: the same person turns up with different spellings, e-mails and number formats across listings
        var seenAgents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in el.Elements().Where(e => e.Name.LocalName.Equals("listingAgent", StringComparison.OrdinalIgnoreCase)))
        {
            var rawName = Text(Child(a, "name"));
            if (rawName == null) continue;
            var name = NormalizeAgentName(rawName);
            var phones = a.Elements().Where(e => e.Name.LocalName.Equals("telephone", StringComparison.OrdinalIgnoreCase)).ToList();
            var mobile = phones.FirstOrDefault(p => (Attr(p, "type") ?? "").Equals("mobile", StringComparison.OrdinalIgnoreCase));
            var phone = phones.FirstOrDefault(p => p != mobile && Clean(p.Value) != null);
            var mobileText = FormatAuPhone(mobile?.Value);
            var email = Text(Child(a, "email"))?.ToLowerInvariant();
            var key = PhoneKey(mobileText) is { Length: > 0 } pk ? pk : email ?? name;
            if (!seenAgents.Add(key)) continue;
            l.Agents.Add(new ParsedAgent(name, FormatAuPhone(phone?.Value), mobileText, email,
                Attr(Child(a, "media"), "url") ?? Text(Child(a, "photo"))));
        }

        l.Features = l.Features.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return l;
    }

    private static double? Area(XElement? details)
    {
        var area = Child(details, "area");
        var v = ParseDouble(area?.Value);
        if (v == null) return null;
        var unit = (Attr(area, "unit") ?? "squareMeter").ToLowerInvariant();
        return unit switch { "hectare" => v * 10_000, "acre" => v * 4046.86, "squarefeet" or "squarefoot" => v * 0.092903, _ => v };
    }

    private static XElement? Child(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string? Attr(XElement? el, string name) =>
        Clean(el?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value);

    private static string? Text(XElement? el) => Clean(el?.Value);
}
