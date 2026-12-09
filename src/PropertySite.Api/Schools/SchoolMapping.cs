using System.Text.RegularExpressions;

namespace PropertySite.Api.Schools;

/// <summary>Pure mapping rules from source datasets to the tags shown on the site. Kept free of I/O so they can be unit tested.</summary>
public static partial class SchoolMapping
{
    public const string Government = "Government";
    public const string Private = "Private";

    // ---- NSW Department of Education master dataset ----

    public static (string? Level, string? YearRange) FromGovernment(string? levelOfSchooling, string? subtype)
    {
        var level = levelOfSchooling switch
        {
            "Primary School" or "Infants School" => "Primary",
            "Secondary School" => "Secondary",
            "Central/Community School" => "Combined",
            _ => null
        };
        var range = subtype switch
        {
            "Kindergarten to Year 6" or "Preschool to Year 6" => "K-6",
            "Kindergarten to Year 2" => "K-2",
            "Year 7 to Year 12" => "7-12",
            "Year 7 to Year 10" => "7-10",
            "Year 11 to Year 12" => "11-12",
            "Kindergarten to Year 12" => "K-12",
            _ => null
        };
        return (level, range);
    }

    public static string? Gender(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "coed" or "co-ed" or "mixed" or "co-educational" => "CoEd",
        "girls" or "female" or "girl" => "Girls",
        "boys" or "male" or "boy" => "Boys",
        _ => null
    };

    // ---- Tab categories used by the UI ----

    public static string? Category(School s, bool inCatchment, bool includeOutOfZone = false)
    {
        if (s.Kind == SchoolKinds.Childcare) return "childcare";
        if (s.Sector == Private) return "private";
        if (s.Sector == Government && (inCatchment || includeOutOfZone)) return s.Level == "Secondary" ? "secondary" : "primary";
        return null; // government schools outside the zone are only shown when explicitly asked for (nearby list)
    }

    // ---- OpenStreetMap tags ----

    public record OsmSchool(string Level, string? YearRange, string? Gender);

    /// <summary>OSM `isced:level` is a ';' separated list: 1 primary, 2 lower secondary, 3 upper secondary (0 = preschool).</summary>
    public static (string? Level, string? YearRange) FromIsced(string? isced)
    {
        if (string.IsNullOrWhiteSpace(isced)) return (null, null);
        var levels = isced.Split([';', ',', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var primary = levels.Contains("1") || levels.Contains("0");
        var secondary = levels.Contains("2") || levels.Contains("3");
        if (primary && secondary) return ("Combined", "K-12");
        if (primary) return ("Primary", "K-6");
        if (secondary) return ("Secondary", "7-12");
        return (null, null);
    }

    public static string? LevelFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (PrimaryName().IsMatch(name)) return "Primary";
        if (SecondaryName().IsMatch(name)) return "Secondary";
        if (CombinedName().IsMatch(name)) return "Combined";
        return null;
    }

    /// <summary>Names that look like tutoring, hobby or training providers rather than schools.</summary>
    public static bool LooksLikeNonSchool(string name) => NonSchoolName().IsMatch(name);

    /// <summary>True when an OSM school is really a government school we already hold (so it must not show as Private).</summary>
    public static bool IsGovernmentOsm(IReadOnlyDictionary<string, string> tags, string name) =>
        (tags.TryGetValue("operator:type", out var t) && t is "government" or "public") ||
        GovernmentName().IsMatch(name);

    /// <summary>Loose name comparison: true when the two names share a significant word (ignores "school", "public", ...).</summary>
    public static bool NamesOverlap(string a, string b)
    {
        var wa = Significant(a);
        var wb = Significant(b);
        return wa.Overlaps(wb);
    }

    private static HashSet<string> Significant(string s) =>
        WordSplit().Split(s.ToLowerInvariant())
            .Where(w => w.Length > 2 && !StopWords.Contains(w)).ToHashSet();

    private static readonly HashSet<string> StopWords =
        ["school", "public", "high", "primary", "secondary", "college", "the", "and", "infants", "junior", "senior", "campus", "nsw", "st", "saint", "public"];

    [GeneratedRegex(@"\b(primary|infants?|junior|kindergarten|prep)\b", RegexOptions.IgnoreCase)] private static partial Regex PrimaryName();
    [GeneratedRegex(@"\b(high school|secondary|senior)\b", RegexOptions.IgnoreCase)] private static partial Regex SecondaryName();
    [GeneratedRegex(@"\b(college|grammar|k-?12)\b", RegexOptions.IgnoreCase)] private static partial Regex CombinedName();
    [GeneratedRegex(@"\b(public school|high school|tafe|university|campus library)\b", RegexOptions.IgnoreCase)] private static partial Regex GovernmentName();
    [GeneratedRegex(@"\b(tutor|tutoring|coaching|music|dance|ballet|driving|swimming|karate|martial|cooking|language|chinese school|piano|art studio|learning centre|academy of|training|institute|yoga|gymnastics)\b", RegexOptions.IgnoreCase)] private static partial Regex NonSchoolName();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex WordSplit();
}
