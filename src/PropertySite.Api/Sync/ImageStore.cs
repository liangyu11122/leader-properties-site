using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;
using PropertySite.Api.Parsing;
using PropertySite.Api.Services;

namespace PropertySite.Api.Sync;

/// <summary>A file delivered next to the feed file (or inside its zip). Version is "size|modified" so changes are noticed without reading it.</summary>
public record SideFileRef(string Version, Func<Task<byte[]>> ReadAsync);

public record ResolvedImage(string SourceKey, string Url, string? ThumbUrl, bool IsFloorplan, int SortOrder,
    int? Width = null, int? Height = null, string? ContentHash = null, string? SourceVersion = null, string? ETag = null, string? RemoteLastModified = null);

public class ImageResolution
{
    public List<ResolvedImage> Images { get; init; } = new();
    /// <summary>References that could not be resolved at all (file not delivered yet, download failed, not an image).</summary>
    public List<string> Missing { get; init; } = new();
    /// <summary>True if something should be tried again later: missing images, or a refresh of an existing image failed.</summary>
    public bool NeedsRetry { get; set; }
    /// <summary>True if any image comes from a URL, so it is worth a periodic conditional-GET recheck.</summary>
    public bool HasRemote { get; set; }
    public int Stored { get; set; }
}

/// <summary>
/// Turns image references in a parsed listing into public URLs. File references (delivered next to the feed file / inside a zip)
/// and http(s) URLs are fetched (several at a time), re-encoded to a ~400 px thumbnail and a ~1600 px "large" variant
/// under App_Data/images/{listing}/, and served under /media/images. Unchanged images are recognised by their per-image version,
/// validators (ETag / Last-Modified) or content hash and are never fetched or encoded twice.
/// Superseded files are NOT deleted here: call <see cref="Cleanup"/> after the database commit succeeded.
/// </summary>
public partial class ImageStore(DataPaths paths, IOptionsMonitor<SyncOptions> sync, IHttpClientFactory http, ILogger<ImageStore> log)
{
    private static readonly HashSet<string> AllowedExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg" };

    public async Task<ImageResolution> ResolveAsync(ParsedListing listing, IReadOnlyCollection<PropertyImage> existing,
        Func<string, SideFileRef?> lookupFile, bool recheck, CancellationToken ct)
    {
        var opt = sync.CurrentValue;
        var folder = SafeName(listing.ExternalId);
        var dir = Path.Combine(paths.Images, folder);
        Directory.CreateDirectory(dir);

        var refs = listing.Images.DistinctBy(i => i.Source, StringComparer.OrdinalIgnoreCase).ToList();
        var slots = new ResolvedImage?[refs.Count];
        var res = new ImageResolution();
        var missing = new ConcurrentBag<string>();
        var retry = 0; var stored = 0; var remote = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, refs.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, opt.ImageParallelism), CancellationToken = ct },
            async (i, token) =>
            {
                var img = refs[i];
                var isUrl = IsUrl(img.Source);
                if (isUrl) Interlocked.Increment(ref remote);
                try
                {
                    var r = await ResolveOneAsync(listing, img, isUrl, existing, lookupFile, recheck, opt, dir, folder, token);
                    if (r.Image != null) slots[i] = r.Image;
                    else missing.Add(img.Source);
                    if (r.Stored) Interlocked.Increment(ref stored);
                    if (r.Retry) Interlocked.Increment(ref retry);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Image {Source} for listing {Id} could not be processed: {Message}", img.Source, listing.ExternalId, ex.Message);
                    missing.Add(img.Source);
                }
            });

        var order = 0;
        foreach (var s in slots.Where(s => s != null)) res.Images.Add(s! with { SortOrder = order++ });
        res.Missing.AddRange(missing.OrderBy(m => m, StringComparer.OrdinalIgnoreCase));
        res.NeedsRetry = res.Missing.Count > 0 || retry > 0;
        res.HasRemote = remote > 0 && opt.DownloadRemoteImages;
        res.Stored = stored;
        return res;
    }

    private record One(ResolvedImage? Image, bool Stored = false, bool Retry = false);

    private async Task<One> ResolveOneAsync(ParsedListing listing, ParsedImage img, bool isUrl, IReadOnlyCollection<PropertyImage> existing,
        Func<string, SideFileRef?> lookupFile, bool recheck, SyncOptions opt, string dir, string folder, CancellationToken ct)
    {
        var prev = existing.FirstOrDefault(e => e.SourceKey.Equals(img.Source, StringComparison.OrdinalIgnoreCase));
        var prevUsable = prev != null && prev.Url.StartsWith("/media/") && File.Exists(LocalPathFor(prev.Url))
                         && (prev.ThumbUrl == null || File.Exists(LocalPathFor(prev.ThumbUrl)));
        ResolvedImage Reuse(string? version, string? etag, string? lastMod) => new(img.Source, prev!.Url, prev.ThumbUrl, img.IsFloorplan, 0,
            prev.Width, prev.Height, prev.ContentHash, version ?? prev.SourceVersion, etag ?? prev.ETag, lastMod ?? prev.RemoteLastModified);

        byte[] bytes;
        string? version, etag = null, lastMod = null;

        if (!isUrl)
        {
            var side = lookupFile(img.Source);
            if (side == null)
            {
                // a vanished or not-yet-delivered file never costs us an image we already hold
                if (prevUsable) return new One(Reuse(null, null, null));
                log.LogWarning("Image {Source} for listing {Id} not found next to the feed file", img.Source, listing.ExternalId);
                return new One(null);
            }
            version = $"{img.Version}#{side.Version}";
            if (prevUsable && prev!.SourceVersion == version) return new One(Reuse(null, null, null));
            bytes = await side.ReadAsync();
        }
        else
        {
            if (!opt.DownloadRemoteImages)
                return new One(new ResolvedImage(img.Source, img.Source, null, img.IsFloorplan, 0, SourceVersion: img.Version));

            version = img.Version;
            var versionUnchanged = prevUsable && img.Version != null && prev!.SourceVersion == img.Version;
            if (versionUnchanged && !recheck) return new One(Reuse(null, null, null));

            try
            {
                using var client = http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(20);
                using var req = new HttpRequestMessage(HttpMethod.Get, img.Source);
                // validators only help when the feed does not say the image changed
                if (prevUsable && (img.Version == null || versionUnchanged))
                {
                    if (!string.IsNullOrEmpty(prev!.ETag)) req.Headers.TryAddWithoutValidation("If-None-Match", prev.ETag);
                    if (!string.IsNullOrEmpty(prev.RemoteLastModified)) req.Headers.TryAddWithoutValidation("If-Modified-Since", prev.RemoteLastModified);
                }
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == HttpStatusCode.NotModified && prevUsable) return new One(Reuse(version, null, null));
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength > opt.MaxImageMegabytes * 1024L * 1024L) throw new InvalidOperationException("image too large");
                bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                etag = resp.Headers.ETag?.Tag;
                lastMod = resp.Content.Headers.LastModified?.ToString("R");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Image {Source} for listing {Id} could not be downloaded: {Message}", img.Source, listing.ExternalId, ex.Message);
                // keep what we already have, but ask for another try later
                return prevUsable ? new One(Reuse(null, null, null), Retry: true) : new One(null);
            }
        }

        if (bytes.Length == 0 || bytes.Length > opt.MaxImageMegabytes * 1024L * 1024L) return new One(null);

        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        if (prevUsable && prev!.ContentHash == hash) return new One(Reuse(version, etag, lastMod));

        var ext = opt.ImageFormat.Equals("webp", StringComparison.OrdinalIgnoreCase) ? ".webp" : ".jpg";
        var enc = ImageVariants.Encode(bytes, opt.ThumbPixels, opt.LargePixels, ext, opt.ImageQuality);
        if (enc != null)
        {
            var large = $"{hash}_l{ext}";
            WriteIfMissing(Path.Combine(dir, large), enc.Large);
            string? thumbUrl = null;
            if (enc.Thumb != null)
            {
                var thumb = $"{hash}_t{ext}";
                WriteIfMissing(Path.Combine(dir, thumb), enc.Thumb);
                thumbUrl = $"/media/images/{folder}/{thumb}";
            }
            return new One(new ResolvedImage(img.Source, $"/media/images/{folder}/{large}", thumbUrl, img.IsFloorplan, 0,
                enc.Width, enc.Height, hash, version, etag, lastMod), Stored: true);
        }

        // not decodable here (svg, animated gif, odd codec): keep the bytes as delivered if the type is a known image type
        var asIs = ExtensionFor(img.Source, img.Format, bytes);
        if (asIs == null)
        {
            log.LogWarning("Image {Source} for listing {Id} is not a recognised image", img.Source, listing.ExternalId);
            return new One(null);
        }
        var name = hash + asIs;
        WriteIfMissing(Path.Combine(dir, name), bytes);
        return new One(new ResolvedImage(img.Source, $"/media/images/{folder}/{name}", null, img.IsFloorplan, 0, null, null, hash, version, etag, lastMod), Stored: true);
    }

    /// <summary>Deletes files of this listing that the committed image set no longer refers to. Call only after SaveChanges succeeded.</summary>
    public void Cleanup(string externalId, IEnumerable<ResolvedImage> keep)
    {
        var dir = Path.Combine(paths.Images, SafeName(externalId));
        if (!Directory.Exists(dir)) return;
        var names = keep.SelectMany(k => new[] { k.Url, k.ThumbUrl }).Where(u => u != null).Select(u => Path.GetFileName(u!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(dir).Where(f => !names.Contains(Path.GetFileName(f))))
            try { File.Delete(f); } catch { /* best effort */ }
    }

    private static void WriteIfMissing(string path, byte[] bytes)
    {
        if (File.Exists(path)) return;
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, true);
    }

    private static bool IsUrl(string s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme is "http" or "https");

    private string LocalPathFor(string mediaUrl) =>
        Path.Combine(paths.Images, mediaUrl.Replace("/media/images/", "").Replace('/', Path.DirectorySeparatorChar));

    public static string SafeName(string s) => UnsafeChars().Replace(s, "_");

    private static string? ExtensionFor(string source, string? format, byte[] bytes)
    {
        var ext = Path.GetExtension(new Uri(source, UriKind.RelativeOrAbsolute).IsAbsoluteUri ? new Uri(source).AbsolutePath : source);
        if (!string.IsNullOrEmpty(ext) && AllowedExt.Contains(ext)) return ext.ToLowerInvariant();
        if (!string.IsNullOrEmpty(format) && AllowedExt.Contains("." + format.TrimStart('.'))) return "." + format.TrimStart('.').ToLowerInvariant();
        if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8) return ".jpg";
        if (bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == 0x50) return ".png";
        if (bytes.Length > 3 && bytes[0] == 0x47 && bytes[1] == 0x49) return ".gif";
        if (bytes.Length > 12 && bytes[8] == 0x57 && bytes[9] == 0x45) return ".webp";
        return null;
    }

    [GeneratedRegex(@"[^A-Za-z0-9_\-]")] private static partial Regex UnsafeChars();
}
