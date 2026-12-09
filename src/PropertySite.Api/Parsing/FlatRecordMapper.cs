using PropertySite.Api.Domain;
using static PropertySite.Api.Parsing.ParseHelpers;

namespace PropertySite.Api.Parsing;

/// <summary>
/// Maps a flat key/value record (one JSON object or CSV row) to a ParsedListing using tolerant field aliases.
/// Keys are normalised (lower-case, letters+digits only), so "Street No", "street_no" and "StreetNo" are equivalent.
/// Add aliases to the table below when the real template arrives.
/// </summary>
public static class FlatRecordMapper
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["id"] = ["uniqueid", "listingid", "listingno", "listingnumber", "id", "reference", "ref", "propertyid", "externalid", "listingref"],
        ["office"] = ["agentid", "officeid", "agencyid"],
        ["status"] = ["status", "listingstatus"],
        ["type"] = ["listingtype", "transactiontype", "saleorrent", "purpose", "listingcategory"],
        ["ptype"] = ["propertytype", "category", "propertycategory", "dwellingtype"],
        ["unit"] = ["unitno", "unit", "unitnumber", "subnumber", "unitnum", "flatno"],
        ["streetno"] = ["streetno", "streetnumber", "streetnum", "number"],
        ["street"] = ["streetname", "street"],
        ["streettype"] = ["streettype"],
        ["suburb"] = ["suburb", "locality", "city", "town"],
        ["state"] = ["state"],
        ["postcode"] = ["postcode", "postalcode", "zip"],
        ["display"] = ["addressdisplay", "displayaddress"],
        ["hide"] = ["hideaddress", "addresshidden"],
        ["lat"] = ["latitude", "lat", "geolat"],
        ["lng"] = ["longitude", "lng", "lon", "long", "geolong"],
        ["headline"] = ["headline", "title", "heading"],
        ["desc"] = ["description", "desc", "body", "details"],
        ["price"] = ["price", "saleprice", "listprice", "rent", "rentperweek", "weeklyrent", "pricefrom"],
        ["pricetext"] = ["pricetext", "priceview", "pricedisplay", "displayprice"],
        ["bond"] = ["bond"],
        ["avail"] = ["availablefrom", "dateavailable", "availabledate"],
        ["auction"] = ["auctiondate", "auctiondatetime", "auction"],
        ["soldprice"] = ["soldprice"],
        ["solddate"] = ["solddate", "dateSold"],
        ["beds"] = ["bedrooms", "beds", "bed"],
        ["baths"] = ["bathrooms", "baths", "bath"],
        ["cars"] = ["carspaces", "cars", "parking", "garages", "carparking", "carspots"],
        ["land"] = ["landarea", "land", "landsize", "landsqm"],
        ["building"] = ["buildingarea", "floorarea", "buildingsize", "internalarea"],
        ["features"] = ["features", "amenities"],
        ["images"] = ["images", "photos", "image", "photo", "imageurls", "pictures"],
        ["floorplans"] = ["floorplans", "floorplan", "floorplanurls"],
        ["inspections"] = ["inspections", "inspectiontimes", "openhomes", "inspection", "openhome"],
        ["agentname"] = ["agentname", "listingagent", "agent", "agentfullname"],
        ["agentphone"] = ["agentphone", "agenttelephone"],
        ["agentmobile"] = ["agentmobile"],
        ["agentemail"] = ["agentemail"],
        ["agentphoto"] = ["agentphoto", "agentimage"],
        ["modified"] = ["modified", "modtime", "updatedat", "lastmodified", "updated"],
        ["underoffer"] = ["underoffer"]
    };

    private static readonly Dictionary<string, string> Reverse = Aliases
        .SelectMany(kv => kv.Value.Select(a => (Alias: NormalizeKey(a), Canon: kv.Key)))
        .GroupBy(x => x.Alias).ToDictionary(g => g.Key, g => g.First().Canon);

    public static ParsedListing? Map(IReadOnlyDictionary<string, string> record, string defaultType = "")
    {
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in record)
        {
            var nk = NormalizeKey(k);
            var canon = Reverse.GetValueOrDefault(nk);
            if (canon != null && Clean(v) != null && !d.ContainsKey(canon)) d[canon] = v.Trim();
        }
        string? G(string k) => d.GetValueOrDefault(k);

        var id = G("id");
        if (id == null) return null;

        var l = new ParsedListing
        {
            ExternalId = id,
            AgentOfficeId = G("office"),
            ListingType = ParseListingType(G("type") ?? defaultType),
            Status = ParseStatus(G("status")),
            UnderOffer = ParseBool(G("underoffer")),
            PropertyType = NormalizePropertyType(G("ptype")),
            UnitNo = G("unit"),
            StreetNo = G("streetno"),
            StreetName = G("street"),
            StreetType = G("streettype"),
            Suburb = G("suburb") is { } sb ? TitleCase(sb) : null,
            State = G("state")?.ToUpperInvariant(),
            Postcode = G("postcode"),
            Latitude = ParseDouble(G("lat")),
            Longitude = ParseDouble(G("lng")),
            Headline = G("headline"),
            Description = G("desc"),
            Price = ParseMoney(G("price")),
            PriceText = G("pricetext"),
            Bond = ParseMoney(G("bond")),
            AvailableFrom = ParseDate(G("avail")),
            AuctionDateTime = ParseDate(G("auction")),
            SoldPrice = ParseMoney(G("soldprice")),
            SoldDate = ParseDate(G("solddate")),
            Bedrooms = ParseInt(G("beds")),
            Bathrooms = ParseInt(G("baths")),
            CarSpaces = ParseInt(G("cars")),
            LandAreaSqm = ParseDouble(G("land")),
            BuildingAreaSqm = ParseDouble(G("building")),
            ModifiedUtc = ParseModified(G("modified"))
        };

        // Agentbox wording: "Full Address" / "Hide Address in Portal Exports"
        if (G("display") is { } disp) l.DisplayAddress = !disp.Contains("hide", StringComparison.OrdinalIgnoreCase) && !disp.Equals("no", StringComparison.OrdinalIgnoreCase) && !disp.Equals("false", StringComparison.OrdinalIgnoreCase);
        if (G("hide") is { } hide) l.DisplayAddress = !ParseBool(hide);
        if ((G("hidenearby") ?? G("hidewhatsaround")) is { } hideNearby) l.HideNearby = ParseBool(hideNearby);

        if (l.StreetType == null && l.StreetName != null) (l.StreetName, l.StreetType) = SplitStreet(l.StreetName);
        if (G("features") is { } f) l.Features = SplitList(f).ToList();
        if (G("images") is { } im) l.Images.AddRange(SplitList(im).Select(s => new ParsedImage(s)));
        if (G("floorplans") is { } fp) l.Images.AddRange(SplitList(fp).Select(s => new ParsedImage(s, true)));
        if (G("inspections") is { } ins)
            foreach (var part in SplitList(ins))
                if (ParseInspection(part) is { } pi) l.Inspections.Add(pi);
        if (G("agentname") is { } an)
            l.Agents.Add(new ParsedAgent(an, G("agentphone"), G("agentmobile"), G("agentemail"), G("agentphoto")));
        return l;
    }
}
