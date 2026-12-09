using System.Text;
using System.Text.Json;

namespace PropertySite.Api.Parsing;

/// <summary>
/// Simple JSON fallback. Accepts an array of listings, or an object holding one under
/// listings / properties / items / data, or a single listing object. Nested objects (e.g. "address": {...}, "agent": {...})
/// are flattened so their fields are matched by FlatRecordMapper aliases; arrays of strings/objects are joined with '|'.
/// </summary>
public class JsonFeedParser : IFeedParser
{
    public string Name => "JSON";

    private static readonly string[] ContainerKeys = ["listings", "properties", "items", "data", "results"];

    public bool CanParse(FeedDocument doc)
    {
        if (!doc.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        try { using var _ = JsonDocument.Parse(doc.Content, new JsonDocumentOptions { AllowTrailingCommas = true }); return true; }
        catch { return false; }
    }

    public IReadOnlyList<ParsedListing> Parse(FeedDocument doc)
    {
        using var json = JsonDocument.Parse(doc.Content, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = json.RootElement;
        IEnumerable<JsonElement> items;
        if (root.ValueKind == JsonValueKind.Array) items = root.EnumerateArray();
        else if (root.ValueKind == JsonValueKind.Object)
        {
            var container = root.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Array
                && ContainerKeys.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
            items = container.Value.ValueKind == JsonValueKind.Array ? container.Value.EnumerateArray() : [root];
        }
        else throw new FormatException("Unsupported JSON structure");

        return items.Where(i => i.ValueKind == JsonValueKind.Object)
            .Select(i => FlatRecordMapper.Map(Flatten(i)))
            .Where(l => l != null).Select(l => l!).ToList();
    }

    private static Dictionary<string, string> Flatten(JsonElement obj)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Walk(obj, "", d);
        return d;
    }

    private static void Walk(JsonElement el, string prefix, Dictionary<string, string> d)
    {
        foreach (var p in el.EnumerateObject())
        {
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Walk(p.Value, p.Name, d);
                    break;
                case JsonValueKind.Array:
                    d[prefix + p.Name] = string.Join('|', p.Value.EnumerateArray().Select(Scalar).Where(s => !string.IsNullOrWhiteSpace(s)));
                    break;
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    break;
                default:
                    // "agent": {"name": ..} => both "agentname" and (if free) "name"
                    d[prefix + p.Name] = Scalar(p.Value);
                    if (prefix.Length > 0) d.TryAdd(p.Name, Scalar(p.Value));
                    break;
            }
        }
    }

    /// <summary>Array element -> string. Objects use their url/src/file or start-end pair.</summary>
    private static string Scalar(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            string? Prop(params string[] names) => e.EnumerateObject()
                .FirstOrDefault(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
            var start = Prop("start", "from", "startTime");
            var end = Prop("end", "to", "endTime");
            if (start != null && end != null) return $"{start} to {end}";
            return Prop("url", "src", "file", "href", "name") ?? e.GetRawText();
        }
        return e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString();
    }
}

/// <summary>Simple CSV fallback: first row = header, one listing per row. Multi-value cells (images, features, inspections) use '|' or ';'.</summary>
public class CsvFeedParser : IFeedParser
{
    public string Name => "CSV";

    public bool CanParse(FeedDocument doc) => doc.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ParsedListing> Parse(FeedDocument doc)
    {
        var rows = ReadRows(Encoding.UTF8.GetString(doc.Content).TrimStart('\uFEFF')).ToList();
        if (rows.Count < 2) return [];
        var header = rows[0];
        var result = new List<ParsedListing>();
        foreach (var row in rows.Skip(1))
        {
            var rec = new Dictionary<string, string>();
            for (var i = 0; i < header.Count && i < row.Count; i++) rec[header[i]] = row[i];
            if (FlatRecordMapper.Map(rec) is { } l) result.Add(l);
        }
        return result;
    }

    internal static IEnumerable<List<string>> ReadRows(string text)
    {
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(sb.ToString()); sb.Clear();
                if (row.Any(v => v.Length > 0)) yield return row;
                row = new List<string>();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || row.Count > 0)
        {
            row.Add(sb.ToString());
            if (row.Any(v => v.Length > 0)) yield return row;
        }
    }
}
