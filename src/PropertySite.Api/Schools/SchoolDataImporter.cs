using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Options;
using PropertySite.Api.Services;

namespace PropertySite.Api.Schools;

/// <summary>
/// Downloads and loads the open datasets behind the School Catchment Zones section:
/// NSW intake zones + NSW public schools master list (NSW Department of Education, CC BY) and
/// private schools / childcare centres from OpenStreetMap (ODbL). Raw downloads are kept under App_Data/school-data.
/// </summary>
public class SchoolDataImporter(SchoolDbContext db, IHttpClientFactory http, IOptions<SchoolDataOptions> options, DataPaths paths, ILogger<SchoolDataImporter> log)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static bool IsRunning => Gate.CurrentCount == 0;

    private SchoolDataOptions Opt => options.Value;
    private string Folder => Path.Combine(paths.Root, "school-data");

    public async Task<SchoolImportRun> RunAsync(CancellationToken ct, bool redownload = true)
    {
        if (!await Gate.WaitAsync(0, ct)) throw new InvalidOperationException("A school data import is already running.");
        var run = new SchoolImportRun { StartedUtc = DateTime.UtcNow };
        try
        {
            Directory.CreateDirectory(Folder);
            var warnings = new List<string>();

            var catchZip = Path.Combine(Folder, "catchments.zip");
            var masterCsv = Path.Combine(Folder, "master_dataset.csv");
            if (redownload || !File.Exists(catchZip)) await DownloadAsync(Opt.CatchmentsUrl, catchZip, ct);
            if (redownload || !File.Exists(masterCsv)) await DownloadAsync(Opt.MasterCsvUrl, masterCsv, ct);

            var government = LoadGovernmentSchools(masterCsv);
            var catchments = LoadCatchments(catchZip);
            log.LogInformation("Loaded {S} government schools and {C} intake zones", government.Count, catchments.Count);

            var osm = await LoadOsmAsync(government, warnings, ct);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Schools.ExecuteDeleteAsync(ct);
            await db.Catchments.ExecuteDeleteAsync(ct);
            db.Schools.AddRange(government);
            db.Schools.AddRange(osm);
            db.Catchments.AddRange(catchments);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            run.GovernmentSchools = government.Count;
            run.PrivateSchools = osm.Count(s => s.Kind == SchoolKinds.School);
            run.ChildcareCentres = osm.Count(s => s.Kind == SchoolKinds.Childcare);
            run.Catchments = catchments.Count;
            run.Success = true;
            run.Message = warnings.Count == 0 ? null : string.Join(" | ", warnings);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "School data import failed");
            run.Success = false;
            run.Message = ex.Message;
        }
        finally
        {
            run.FinishedUtc = DateTime.UtcNow;
            db.ImportRuns.Add(run);
            await db.SaveChangesAsync(CancellationToken.None);
            Gate.Release();
        }
        return run;
    }

    private async Task DownloadAsync(string url, string dest, CancellationToken ct)
    {
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(5);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 " + Opt.UserAgent);
        Exception? last = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                var tmp = dest + ".part";
                await using (var fs = File.Create(tmp)) await resp.Content.CopyToAsync(fs, ct);
                File.Move(tmp, dest, true);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                last = ex;
                log.LogWarning("Download of {Url} failed (attempt {N}): {Msg}", url, attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3 * attempt), ct);
            }
        }
        throw new InvalidOperationException($"Could not download {url}: {last?.Message}");
    }

    // ---------- NSW public schools ----------

    private List<School> LoadGovernmentSchools(string csvPath)
    {
        var rows = CsvLite.Read(File.ReadAllText(csvPath, Encoding.UTF8));
        var list = new List<School>();
        foreach (var r in rows)
        {
            if (!double.TryParse(r.GetValueOrDefault("Latitude"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(r.GetValueOrDefault("Longitude"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lng)) continue;
            var (level, range) = SchoolMapping.FromGovernment(r.GetValueOrDefault("Level_of_schooling"), r.GetValueOrDefault("School_subtype"));
            list.Add(new School
            {
                Code = r.GetValueOrDefault("School_code"),
                Name = r.GetValueOrDefault("School_name") ?? "",
                Kind = SchoolKinds.School,
                Sector = SchoolMapping.Government,
                Level = level, YearRange = range,
                Gender = SchoolMapping.Gender(r.GetValueOrDefault("School_gender")),
                Suburb = r.GetValueOrDefault("Town_suburb"),
                Latitude = lat, Longitude = lng,
                Source = "NSW Department of Education"
            });
        }
        return list;
    }

    private List<SchoolCatchment> LoadCatchments(string zipPath)
    {
        var dir = Path.Combine(Folder, "catchments");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        ZipFile.ExtractToDirectory(zipPath, dir);
        var result = new List<SchoolCatchment>();
        foreach (var (file, level) in new[] { ("catchments_primary.shp", "Primary"), ("catchments_secondary.shp", "Secondary") })
        {
            var shp = Directory.EnumerateFiles(dir, file, SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new FileNotFoundException($"{file} not found in the catchments download");
            foreach (var rec in ShapefileReader.Read(shp))
            {
                var code = rec.Attributes.GetValueOrDefault("USE_ID");
                if (string.IsNullOrEmpty(code)) continue;
                result.Add(new SchoolCatchment
                {
                    SchoolCode = code,
                    Name = rec.Attributes.GetValueOrDefault("USE_DESC") ?? "",
                    CatchType = rec.Attributes.GetValueOrDefault("CATCH_TYPE") ?? "",
                    Level = level,
                    MinLat = rec.MinLat, MaxLat = rec.MaxLat, MinLng = rec.MinLng, MaxLng = rec.MaxLng,
                    Geometry = Geo.PackRings(rec.Rings)
                });
            }
        }
        return result;
    }

    // ---------- OpenStreetMap (private schools + childcare) ----------

    private async Task<List<School>> LoadOsmAsync(List<School> government, List<string> warnings, CancellationToken ct)
    {
        var region = Opt.Region;
        var tiles = Tile(region[0], region[1], region[2], region[3], 3, 3);
        var elements = new Dictionary<long, JsonElement>();
        var failed = 0;
        var i = 0;
        foreach (var (s, w, n, e) in tiles)
        {
            i++;
            try
            {
                var query = FormattableString.Invariant($"[out:json][timeout:180];(nwr[\"amenity\"=\"school\"]({s:F4},{w:F4},{n:F4},{e:F4});nwr[\"amenity\"~\"^(kindergarten|childcare)$\"]({s:F4},{w:F4},{n:F4},{e:F4}););out center tags;");
                var doc = await OverpassAsync(query, ct);
                foreach (var el in doc.RootElement.GetProperty("elements").EnumerateArray())
                    elements[el.GetProperty("id").GetInt64() * 4 + (el.GetProperty("type").GetString() switch { "node" => 0, "way" => 1, _ => 2 })] = el.Clone();
                log.LogInformation("OSM tile {I}/{N} ok", i, tiles.Count);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed++;
                log.LogWarning("OSM tile {I}/{N} failed: {Msg}", i, tiles.Count, ex.Message);
            }
        }
        if (failed > 0) warnings.Add($"{failed} of {tiles.Count} OpenStreetMap tiles could not be downloaded; private school/childcare coverage is partial. Re-run the import.");
        if (elements.Count == 0) { warnings.Add("No OpenStreetMap data was loaded."); return []; }
        return MapOsm(elements.Values, government);
    }

    public static List<School> MapOsm(IEnumerable<JsonElement> elements, IReadOnlyList<School> government)
    {
        var result = new List<School>();
        var seen = new HashSet<string>();
        foreach (var el in elements)
        {
            if (!el.TryGetProperty("tags", out var tagEl)) continue;
            var tags = tagEl.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
            if (!tags.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) continue;
            double lat, lng;
            if (el.TryGetProperty("lat", out var la) && el.TryGetProperty("lon", out var lo)) { lat = la.GetDouble(); lng = lo.GetDouble(); }
            else if (el.TryGetProperty("center", out var c)) { lat = c.GetProperty("lat").GetDouble(); lng = c.GetProperty("lon").GetDouble(); }
            else continue;
            var amenity = tags.GetValueOrDefault("amenity");
            var suburb = tags.GetValueOrDefault("addr:suburb") ?? tags.GetValueOrDefault("addr:city");
            // the same centre is often mapped twice (node + building); keep one per name and ~100 m
            if (!seen.Add($"{name.ToLowerInvariant()}|{Math.Round(lat, 3)}|{Math.Round(lng, 3)}")) continue;

            if (amenity is "kindergarten" or "childcare")
            {
                result.Add(new School { Name = name, Kind = SchoolKinds.Childcare, Latitude = lat, Longitude = lng, Suburb = suburb, Source = "OpenStreetMap contributors" });
                continue;
            }
            if (amenity != "school" || SchoolMapping.LooksLikeNonSchool(name) || SchoolMapping.IsGovernmentOsm(tags, name)) continue;

            // already known as a NSW government school: skip (it is shown through its intake zone instead)
            if (government.Any(g => Math.Abs(g.Latitude - lat) < 0.004 && Math.Abs(g.Longitude - lng) < 0.004 &&
                                    Geo.HaversineKm(g.Latitude, g.Longitude, lat, lng) < 0.3 && SchoolMapping.NamesOverlap(g.Name, name))) continue;

            var (level, range) = SchoolMapping.FromIsced(tags.GetValueOrDefault("isced:level"));
            level ??= SchoolMapping.LevelFromName(name);
            result.Add(new School
            {
                Name = name, Kind = SchoolKinds.School, Sector = SchoolMapping.Private,
                Level = level, YearRange = range,
                Gender = SchoolMapping.Gender(tags.GetValueOrDefault("school:gender")),
                Latitude = lat, Longitude = lng, Suburb = suburb, Source = "OpenStreetMap contributors"
            });
        }
        return result;
    }

    private async Task<JsonDocument> OverpassAsync(string query, CancellationToken ct)
    {
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(4);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Opt.UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Exception? last = null;
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            try
            {
                using var resp = await client.PostAsync(Opt.OverpassUrl, new FormUrlEncodedContent([new("data", query)]), ct);
                if ((int)resp.StatusCode is 429 or 502 or 503 or 504) throw new HttpRequestException($"Overpass returned {(int)resp.StatusCode}");
                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(ct);
                return JsonDocument.Parse(text);
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or JsonException) && !ct.IsCancellationRequested)
            {
                last = ex;
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), ct);
            }
        }
        throw new InvalidOperationException($"Overpass failed: {last?.Message}");
    }

    private static List<(double S, double W, double N, double E)> Tile(double s, double w, double n, double e, int rows, int cols)
    {
        var list = new List<(double, double, double, double)>();
        var dLat = (n - s) / rows; var dLng = (e - w) / cols;
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                list.Add((s + r * dLat, w + c * dLng, s + (r + 1) * dLat, w + (c + 1) * dLng));
        return list;
    }
}

/// <summary>Tiny RFC 4180 CSV reader (quoted fields, escaped quotes, embedded newlines) returning header-keyed rows.</summary>
public static class CsvLite
{
    public static List<Dictionary<string, string>> Read(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var records = new List<List<string>>();
        var row = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; } else quoted = false; }
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { row.Add(sb.ToString()); sb.Clear(); }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(sb.ToString()); sb.Clear();
                if (row.Count > 1 || row[0].Length > 0) records.Add(row);
                row = [];
            }
            else sb.Append(ch);
        }
        if (sb.Length > 0 || row.Count > 0) { row.Add(sb.ToString()); records.Add(row); }
        if (records.Count == 0) return [];
        var header = records[0].Select(h => h.Trim()).ToList();
        return records.Skip(1).Select(r =>
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count && i < r.Count; i++) d[header[i]] = r[i];
            return d;
        }).ToList();
    }
}
