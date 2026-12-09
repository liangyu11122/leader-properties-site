using System.Globalization;
using System.Text.RegularExpressions;
using PropertySite.Api.Domain;

namespace PropertySite.Api.Parsing;

public static partial class ParseHelpers
{
    private static readonly string[] StreetTypes =
    [
        "street", "st", "road", "rd", "avenue", "ave", "av", "drive", "dr", "lane", "ln", "place", "pl", "court", "ct",
        "crescent", "cres", "cr", "boulevard", "blvd", "parade", "pde", "terrace", "tce", "highway", "hwy", "close", "cl",
        "way", "circuit", "cct", "square", "sq", "esplanade", "esp", "grove", "gr", "walk", "mews", "lookout", "rise", "row",
        "promenade", "parkway", "pkwy", "arcade", "gardens", "gdns", "glade", "loop", "track", "trail", "view", "vista"
    ];

    public static string? Clean(string? s)
    {
        if (s == null) return null;
        s = s.Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>"Cooper Street" =&gt; ("Cooper", "Street"). If the last word isn't a known street type, everything is the name.</summary>
    public static (string? Name, string? Type) SplitStreet(string? street)
    {
        street = Clean(street);
        if (street == null) return (null, null);
        var idx = street.LastIndexOf(' ');
        if (idx > 0)
        {
            var last = street[(idx + 1)..];
            if (StreetTypes.Contains(last.TrimEnd('.').ToLowerInvariant()))
                return (street[..idx].Trim(), last);
        }
        return (street, null);
    }

    public static string NormalizeKey(string key) => NonAlnum().Replace(key, "").ToLowerInvariant();

    public static double? ParseMoney(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        var m = MoneyRegex().Match(text.Replace(",", ""));
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        var suffix = m.Groups[2].Value.ToLowerInvariant();
        if (suffix == "k") v *= 1_000;
        else if (suffix is "m" or "mil" or "million") v *= 1_000_000;
        return v;
    }

    public static double? ParseDouble(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        var m = NumberRegex().Match(text.Replace(",", ""));
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static int? ParseInt(string? text)
    {
        var d = ParseDouble(text);
        return d == null ? null : (int)Math.Round(d.Value);
    }

    public static bool ParseBool(string? text, bool fallback = false)
    {
        text = Clean(text)?.ToLowerInvariant();
        return text switch
        {
            "yes" or "y" or "true" or "1" or "on" => true,
            "no" or "n" or "false" or "0" or "off" => false,
            _ => fallback
        };
    }

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd-HH:mm:ss", "yyyy-MM-dd-HH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
        "yyyyMMddTHHmmss", "yyyyMMdd", "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yyyy HH:mm", "dd-MMM-yyyy", "d-MMM-yyyy",
        "d MMMM yyyy", "d MMM yyyy", "dddd d MMMM yyyy"
    ];

    /// <summary>Parses wall-clock date/time text (feed local time, no offset applied).</summary>
    public static DateTime? ParseDate(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)) return dto.DateTime;
        if (DateTime.TryParse(text, CultureInfo.GetCultureInfo("en-AU"), DateTimeStyles.None, out d)) return d;
        return null;
    }

    private static readonly TimeZoneInfo Sydney = FindSydney();

    private static TimeZoneInfo FindSydney()
    {
        foreach (var id in new[] { "Australia/Sydney", "AUS Eastern Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.Utc;
    }

    /// <summary>
    /// For stamps like modTime. Reapit/Agentbox write Sydney wall-clock time without an offset, so a stamp without one is converted from
    /// Australia/Sydney to UTC; a stamp that states an offset or Z is honoured.
    /// </summary>
    public static DateTime? ParseModified(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            if (Sydney.IsInvalidTime(local)) local = local.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(local, Sydney);
        }
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;
        return ParseDate(text)?.ToUniversalTime();
    }

    /// <summary>
    /// Parses open-home text such as "Sat 12-Dec-2026 10:00am to 10:30am", "12 December 2026 10:00 - 10:30"
    /// or "2026-12-12T10:00:00 to 2026-12-12T10:30:00".
    /// </summary>
    public static ParsedInspection? ParseInspection(string? text)
    {
        text = Clean(text);
        if (text == null) return null;

        var iso = IsoDateTimeRegex().Matches(text);
        if (iso.Count >= 2 && DateTime.TryParse(iso[0].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var s1)
            && DateTime.TryParse(iso[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var e1))
            return new ParsedInspection(s1, e1);

        var dm = DayMonthYearRegex().Match(text);
        DateTime? date = null;
        var rest = text;
        if (dm.Success && DateTime.TryParseExact($"{dm.Groups[1].Value} {dm.Groups[2].Value[..3]} {dm.Groups[3].Value}", "d MMM yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd))
        {
            date = dd;
            rest = text.Remove(dm.Index, dm.Length);
        }
        else if (IsoDateRegex().Match(text) is { Success: true } im
            && DateTime.TryParse(im.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var id))
        {
            date = id;
            rest = text.Remove(im.Index, im.Length);
        }
        if (date == null) return null;
        var times = TimeRegex().Matches(rest);
        if (times.Count == 0) return null;
        var start = ToTime(times[0], null);
        var end = times.Count > 1 ? ToTime(times[1], null) : start.Add(TimeSpan.FromMinutes(30));
        // "10:00 - 10:30pm" style: first time has no am/pm, inherit from the second
        if (times.Count > 1 && !times[0].Groups[3].Success && times[1].Groups[3].Success)
        {
            start = ToTime(times[0], times[1].Groups[3].Value);
            if (start > end) start = start.Add(TimeSpan.FromHours(-12));
        }
        if (end < start) end = end.Add(TimeSpan.FromHours(12));
        return new ParsedInspection(date.Value.Date + start, date.Value.Date + end);
    }

    private static TimeSpan ToTime(Match m, string? ampmOverride)
    {
        var h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        var ampm = (m.Groups[3].Success ? m.Groups[3].Value : ampmOverride)?.ToLowerInvariant();
        if (ampm == "pm" && h < 12) h += 12;
        if (ampm == "am" && h == 12) h = 0;
        return new TimeSpan(h % 24, min, 0);
    }

    public static ListingStatus ParseStatus(string? text)
    {
        return Clean(text)?.ToLowerInvariant() switch
        {
            "sold" => ListingStatus.Sold,
            "leased" or "let" or "rented" => ListingStatus.Leased,
            "withdrawn" or "offmarket" or "off market" or "deleted" or "removed" or "inactive" or "expired" => ListingStatus.Withdrawn,
            _ => ListingStatus.Current
        };
    }

    public static ListingType ParseListingType(string? text, ListingType fallback = ListingType.Sale)
    {
        var t = Clean(text)?.ToLowerInvariant();
        if (t == null) return fallback;
        if (t.Contains("rent") || t.Contains("lease") || t.Contains("let")) return ListingType.Rent;
        if (t.Contains("sale") || t.Contains("buy")) return ListingType.Sale;
        return fallback;
    }

    public static string? NormalizePropertyType(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
    }

    public static string TitleCase(string? text) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase((text ?? "").Trim().ToLowerInvariant());

    /// <summary>"airConditioning" =&gt; "Air conditioning".</summary>
    public static string HumanizeCamel(string name)
    {
        var spaced = CamelBoundary().Replace(name, " $1").Trim().ToLowerInvariant();
        return spaced.Length == 0 ? name : char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    /// <summary>"0410768768" =&gt; "0410 768 768", "0297455038" =&gt; "02 9745 5038", "+61 410 768 768" =&gt; "0410 768 768". Anything unrecognised is returned trimmed.</summary>
    public static string? FormatAuPhone(string? text)
    {
        text = Clean(text);
        if (text == null) return null;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("61") && digits.Length == 11 && text.TrimStart().StartsWith('+')) digits = "0" + digits[2..];
        if (digits.Length == 10 && digits[0] == '0')
            return digits[1] == '4' ? $"{digits[..4]} {digits[4..7]} {digits[7..]}"
                : digits[1] is '2' or '3' or '7' or '8' ? $"{digits[..2]} {digits[2..6]} {digits[6..]}"
                : text;
        return text;
    }

    /// <summary>The digits only, so the same mobile written two ways compares equal.</summary>
    public static string PhoneKey(string? text) => new((text ?? "").Where(char.IsDigit).ToArray());

    /// <summary>
    /// "(alan) Xiaonan Lin " =&gt; "Alan Lin", "Xiang (john) Zhou" =&gt; "John Zhou": a nickname in brackets is the name the agent goes by, combined with the family name (last word).
    /// Whitespace is collapsed and ALL-CAPS / all-lowercase names are title-cased.
    /// </summary>
    public static string NormalizeAgentName(string name)
    {
        var collapsed = Whitespace().Replace(name, " ").Trim();
        var m = Nickname().Match(collapsed);
        if (m.Success)
        {
            var nick = m.Groups["nick"].Value.Trim();
            var others = (m.Groups["first"].Value + " " + m.Groups["rest"].Value).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            collapsed = others.Length > 0 && nick.Length > 0 ? $"{nick} {others[^1]}" : nick.Length > 0 ? nick : string.Join(' ', others);
            if (nick.Length > 0) collapsed = string.Join(' ', collapsed.Split(' ').Select((w, i) => i == 0 && w == nick ? TitleCase(w) : w));
        }
        return collapsed == collapsed.ToUpperInvariant() || collapsed == collapsed.ToLowerInvariant() ? TitleCase(collapsed) : collapsed;
    }

    /// <summary>
    /// Displayed price text and the number behind it. Numbers are taken from the text the visitor sees ("$600,000 - $650,000" =&gt; 600000, the low end),
    /// so sorting and filtering agree with the card; a bare "950,000 - 980,000" gets its dollar signs.
    /// </summary>
    public static PriceView ParsePriceView(string? raw)
    {
        var text = Clean(raw);
        if (text == null) return new(null, null, null, false);
        text = Whitespace().Replace(text, " ");
        var bare = BareNumberRange().IsMatch(text);
        if (bare) text = BareNumber().Replace(text, "$$$1");
        var lower = text.ToLowerInvariant();
        var monthly = lower.Contains("pcm") || lower.Contains("per month") || lower.Contains("monthly") || Regex.IsMatch(lower, @"\bpm\b");
        // numbers under 50 are noise ("2 bedroom") rather than prices
        var nums = MoneyRegex().Matches(text.Replace(",", ""))
            .Select(m => ParseMoney(m.Value)).Where(v => v is >= 50).Select(v => v!.Value).Take(2).ToList();
        double? low = nums.Count > 0 ? nums[0] : null;
        double? high = nums.Count > 1 && nums[1] >= nums[0] ? nums[1] : null;
        return new(text, low, high, monthly, bare);
    }

    /// <param name="Bare">The feed text was only numbers (no "$"), so the dollar signs were added.</param>
    public record PriceView(string? Text, double? Low, double? High, bool Monthly, bool Bare = false);

    public static string[] SplitList(string? text) =>
        (text ?? "").Split(['|', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"^(?<first>[^()]*?)\s*\((?<nick>[^)]*)\)\s*(?<rest>[^()]*)$")] private static partial Regex Nickname();
    [GeneratedRegex(@"^[\d,.\s]+(?:(?:-|–|to)\s*[\d,.\s]+)?$")] private static partial Regex BareNumberRange();
    [GeneratedRegex(@"(\d[\d,]*(?:\.\d+)?)")] private static partial Regex BareNumber();
    [GeneratedRegex("[^A-Za-z0-9]")] private static partial Regex NonAlnum();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(k|m|mil|million)?\b", RegexOptions.IgnoreCase)] private static partial Regex MoneyRegex();
    [GeneratedRegex(@"-?\d+(?:\.\d+)?")] private static partial Regex NumberRegex();
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2})?")] private static partial Regex IsoDateTimeRegex();
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")] private static partial Regex IsoDateRegex();
    [GeneratedRegex(@"(\d{1,2})(?:st|nd|rd|th)?[-\s/]+([A-Za-z]{3,9})[-\s/,]+(\d{4})")] private static partial Regex DayMonthYearRegex();
    [GeneratedRegex(@"(\d{1,2})(?::(\d{2}))?\s*(am|pm)?", RegexOptions.IgnoreCase)] private static partial Regex TimeRegex();
    [GeneratedRegex("([A-Z])")] private static partial Regex CamelBoundary();
}
