using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PropertySite.Api.Data;
using PropertySite.Api.Domain;
using PropertySite.Api.Feed;
using PropertySite.Api.Options;
using PropertySite.Api.Parsing;
using PropertySite.Api.Services;

namespace PropertySite.Api.Sync;

/// <summary>
/// One sync pass: list feed files -> skip files that are unchanged (and whose images are unchanged) -> parse -> resolve images -> upsert.
/// Each file is processed and saved independently so one bad file never blocks the others.
/// A feed file is processed again when the file itself changed, when one of the image files it refers to arrived / changed / vanished,
/// or when it is due for a retry of missing images or a recheck of URL images.
/// </summary>
public class FeedSyncService(
    AppDbContext db,
    IFeedSource source,
    IEnumerable<IFeedParser> parsers,
    ImageStore images,
    DataPaths paths,
    IOptionsMonitor<FeedOptions> feedOptions,
    IOptionsMonitor<SyncOptions> syncOptions,
    ILogger<FeedSyncService> log)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool IsRunning => Gate.CurrentCount == 0;

    public async Task<SyncRun> RunAsync(string trigger, CancellationToken ct)
    {
        var run = new SyncRun { StartedUtc = DateTime.UtcNow, Trigger = trigger, Source = source.Name };
        if (!await Gate.WaitAsync(0, ct))
        {
            run.FinishedUtc = DateTime.UtcNow;
            run.Message = "A sync is already running.";
            return run;
        }

        try
        {
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(ct);
            await using var session = await source.OpenAsync(ct);
            var all = await session.ListAsync(ct);
            var exts = feedOptions.CurrentValue.FeedExtensions;
            var feedFiles = all.Where(f => !f.Name.StartsWith('.') && exts.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f.ModifiedUtc).ThenBy(f => f.Name).ToList();
            run.FilesFound = feedFiles.Count;

            // one query for the whole pass; the remote folder only ever grows
            var processed = await db.ProcessedFiles.AsNoTracking().ToDictionaryAsync(f => f.Path, ct);
            var ctx = new PassContext(all, processed, DateTime.UtcNow);

            var notes = new List<string>();
            foreach (var file in feedFiles)
            {
                ct.ThrowIfCancellationRequested();
                var outcome = await ProcessFileAsync(session, file, ctx, ct);
                run.ListingsSkippedStale += outcome.Stale;
                run.ImagesStored += outcome.ImagesStored;
                switch (outcome.Result)
                {
                    case FileResult.Processed: run.FilesProcessed++; run.ListingsUpserted += outcome.Listings; break;
                    case FileResult.Failed: run.FilesFailed++; notes.Add($"{file.Name}: {outcome.Message}"); break;
                    case FileResult.TooNew: run.FilesTooNew++; break;
                }
            }

            db.ChangeTracker.Clear();
            run.ImagesMissing = await db.ProcessedFiles.SumAsync(f => f.MissingImages, ct);
            run.Success = run.FilesFailed == 0;
            var summary = new List<string>();
            if (notes.Count > 0) summary.Add(string.Join(" | ", notes.Take(5)));
            if (run.ImagesMissing > 0) summary.Add($"{run.ImagesMissing} image(s) not available yet; will retry");
            run.Message = summary.Count > 0 ? string.Join(" | ", summary) : null;
        }
        catch (OperationCanceledException) { run.Success = false; run.Message = "Cancelled"; throw; }
        catch (Exception ex)
        {
            log.LogError(ex, "Feed sync failed");
            run.Success = false;
            run.Message = ex.Message;
        }
        finally
        {
            run.FinishedUtc = DateTime.UtcNow;
            try { db.ChangeTracker.Clear(); db.SyncRuns.Update(run); await db.SaveChangesAsync(CancellationToken.None); }
            catch (Exception ex) { log.LogError(ex, "Could not save sync run"); }
            Gate.Release();
        }
        log.LogInformation("Sync ({Trigger}) finished: success={Success} files={Files} processed={Processed} failed={Failed} listings={Listings} stale={Stale} missingImages={Missing}",
            trigger, run.Success, run.FilesFound, run.FilesProcessed, run.FilesFailed, run.ListingsUpserted, run.ListingsSkippedStale, run.ImagesMissing);
        return run;
    }

    private enum FileResult { Unchanged, Processed, Failed, Unrecognised, TooNew }
    private record FileOutcome(FileResult Result, int Listings = 0, string? Message = null, int Stale = 0, int ImagesStored = 0);

    /// <summary>Per-pass snapshot: the directory listing (immutable for the pass), the previously processed files, and lookup indexes of side files per directory.</summary>
    private sealed class PassContext(IReadOnlyList<FeedFileInfo> all, Dictionary<string, ProcessedFile> processed, DateTime now)
    {
        public IReadOnlyList<FeedFileInfo> All { get; } = all;
        public Dictionary<string, ProcessedFile> Processed { get; } = processed;
        public DateTime Now { get; } = now;
        private readonly Dictionary<string, SideIndex> _index = new();

        public SideIndex IndexFor(string directory, IReadOnlyCollection<string> feedExts)
        {
            if (!_index.TryGetValue(directory, out var idx))
                _index[directory] = idx = new SideIndex(All.Where(f => f.Directory == directory), feedExts);
            return idx;
        }
    }

    /// <summary>Finds an image file next to a feed file by exact name, then by name without extension.</summary>
    private sealed class SideIndex
    {
        private readonly Dictionary<string, FeedFileInfo> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FeedFileInfo> _byStem = new(StringComparer.OrdinalIgnoreCase);

        public SideIndex(IEnumerable<FeedFileInfo> files, IReadOnlyCollection<string> feedExts)
        {
            foreach (var f in files)
            {
                _byName.TryAdd(f.Name, f);
                if (!feedExts.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase)) _byStem.TryAdd(Path.GetFileNameWithoutExtension(f.Name), f);
            }
        }

        public FeedFileInfo? Find(string name) =>
            _byName.GetValueOrDefault(name) ?? _byStem.GetValueOrDefault(Path.GetFileNameWithoutExtension(name));
    }

    private bool IsYoung(FeedFileInfo f, DateTime now)
    {
        var secs = syncOptions.CurrentValue.MinFileAgeSeconds;
        return secs > 0 && f.ModifiedUtc > now.AddSeconds(-secs);
    }

    /// <summary>Fingerprint of the side files a feed file refers to: changes when one arrives, is replaced, or disappears. A file that is still too young counts as absent.</summary>
    private string? SideSignature(IEnumerable<string> refs, SideIndex index, DateTime now)
    {
        var parts = refs.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).Select(r =>
        {
            var f = index.Find(r);
            return f == null || IsYoung(f, now) ? $"{r}|-" : $"{r}|{f.Size}|{f.ModifiedUtc.Ticks}";
        }).ToList();
        return parts.Count == 0 ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";", parts))))[..16];
    }

    private async Task<FileOutcome> ProcessFileAsync(IFeedSession session, FeedFileInfo file, PassContext pass, CancellationToken ct)
    {
        var opt = syncOptions.CurrentValue;
        var feedExts = feedOptions.CurrentValue.FeedExtensions;
        if (IsYoung(file, pass.Now)) return new FileOutcome(FileResult.TooNew);

        pass.Processed.TryGetValue(file.Path, out var prev);
        var index = pass.IndexFor(file.Directory, feedExts);
        var changed = prev == null || prev.Status == "Failed" || prev.Size != file.Size || prev.ModifiedUtc != file.ModifiedUtc;
        var sideChanged = prev != null && !string.IsNullOrEmpty(prev.SideRefs)
            && (prev.SideSignature ?? "") != (SideSignature(prev.SideRefs.Split('|'), index, pass.Now) ?? "");
        var due = prev?.NextRecheckUtc != null && prev.NextRecheckUtc <= pass.Now;
        if (!changed && !sideChanged && !due) return new FileOutcome(FileResult.Unchanged);

        db.ChangeTracker.Clear();
        try
        {
            var bytes = await session.ReadAsync(file, ct);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (prev != null && prev.Hash == hash && prev.Status != "Failed" && !sideChanged && !due)
            {
                var row = await db.ProcessedFiles.FirstAsync(f => f.Path == file.Path, ct);
                row.Size = file.Size; row.ModifiedUtc = file.ModifiedUtc;
                await db.SaveChangesAsync(ct);
                return new FileOutcome(FileResult.Unchanged);
            }

            if (opt.ArchiveRawFiles && changed) Archive(file, bytes, hash);

            // one reader at a time: neither an SFTP session nor a zip stream is safe to share between the parallel image tasks
            using var readGate = new SemaphoreSlim(1, 1);
            using var zip = file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read) : null;
            var zipEntries = zip == null ? new Dictionary<string, ZipArchiveEntry>() :
                zip.Entries.Where(e => e.Length > 0).GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var docs = new List<FeedDocument>();
            if (zip != null)
            {
                var docExts = feedExts.Where(x => x != ".zip").ToArray();
                foreach (var e in zipEntries.Values.Where(e => docExts.Contains(Path.GetExtension(e.Name), StringComparer.OrdinalIgnoreCase)))
                {
                    using var ms = new MemoryStream();
                    await using (var s = e.Open()) await s.CopyToAsync(ms, ct);
                    docs.Add(new FeedDocument(e.Name, ms.ToArray()));
                }
            }
            else docs.Add(new FeedDocument(file.Name, bytes));

            var listings = new List<ParsedListing>();
            var unrecognised = 0;
            foreach (var doc in docs)
            {
                var parser = parsers.FirstOrDefault(p => p.CanParse(doc));
                if (parser == null) { unrecognised++; log.LogWarning("No parser recognised {File}", doc.Name); continue; }
                var parsed = parser.Parse(doc);
                log.LogInformation("{File}: {Parser} parser found {Count} listing(s)", doc.Name, parser.Name, parsed.Count);
                listings.AddRange(parsed);
            }

            if (listings.Count == 0 && unrecognised > 0)
            {
                await Record(file, hash, "Unrecognised", "No parser recognised this file", 0, new Tail(), ct);
                return new FileOutcome(FileResult.Unrecognised);
            }

            // side files (images) live inside the zip, or next to the feed file
            var sideRefs = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            async Task<byte[]> ReadAsync(Func<Task<byte[]>> read)
            {
                await readGate.WaitAsync(ct);
                try { return await read(); } finally { readGate.Release(); }
            }
            SideFileRef? Lookup(string reference)
            {
                var name = Path.GetFileName(reference);
                if (zipEntries.TryGetValue(name, out var ze))
                    return new SideFileRef($"zip|{ze.Length}|{ze.LastWriteTime.UtcTicks}", () => ReadAsync(async () =>
                    {
                        using var ms = new MemoryStream();
                        await using var s = ze.Open();
                        await s.CopyToAsync(ms, ct);
                        return ms.ToArray();
                    }));
                sideRefs[name] = 0;
                var f = index.Find(name);
                if (f == null || f == file || IsYoung(f, pass.Now)) return null;
                return new SideFileRef($"{f.Size}|{f.ModifiedUtc.Ticks}", () => ReadAsync(() => session.ReadAsync(f, ct)));
            }

            var upserted = 0; var stale = 0; var stored = 0; var missing = 0; var needsRetry = false; var hasRemote = false;
            var upserter = new ListingUpserter(db);
            foreach (var listing in listings)
            {
                if (!upserter.IsValid(listing)) { log.LogInformation("Listing {Id} skipped: SkippedInvalid", listing.ExternalId); continue; }
                // decide before touching any image: an older delivery must not replace or delete anything
                if (await upserter.IsStaleAsync(listing, ct)) { stale++; log.LogInformation("Listing {Id} skipped: SkippedStale", listing.ExternalId); continue; }

                var existingImages = await db.PropertyImages.AsNoTracking()
                    .Where(i => db.Properties.Any(p => p.Id == i.PropertyId && p.ExternalId == listing.ExternalId)).ToListAsync(ct);
                var res = await images.ResolveAsync(listing, existingImages, Lookup, due, ct);
                var outcome = await upserter.UpsertAsync(listing, res.Images, file.Name, ct);
                if (outcome is UpsertOutcome.Inserted or UpsertOutcome.Updated) upserted++;
                else log.LogInformation("Listing {Id} skipped: {Outcome}", listing.ExternalId, outcome);
                await db.SaveChangesAsync(ct);
                // only now that the new image rows are committed may the files they replaced go
                images.Cleanup(listing.ExternalId, res.Images);

                stored += res.Stored; missing += res.Missing.Count; needsRetry |= res.NeedsRetry; hasRemote |= res.HasRemote;
                if (res.Missing.Count > 0) log.LogWarning("Listing {Id}: {Count} image(s) not available yet", listing.ExternalId, res.Missing.Count);
                db.ChangeTracker.Clear();
            }

            var refNames = sideRefs.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var retries = changed || sideChanged ? 0 : prev?.ImageRetries ?? 0;
            DateTime? next = null;
            if (needsRetry)
            {
                retries++;
                if (retries <= opt.ImageRetryMax) next = pass.Now.AddMinutes(opt.ImageRetryBaseMinutes * Math.Pow(2, retries - 1));
            }
            else
            {
                retries = 0;
                if (hasRemote && opt.RemoteImageRecheckMinutes > 0) next = pass.Now.AddMinutes(opt.RemoteImageRecheckMinutes);
            }

            await Record(file, hash, "Processed", null, upserted,
                new Tail(missing, refNames.Count == 0 ? null : string.Join('|', refNames), SideSignature(refNames, index, pass.Now), next, retries), ct);

            // never remove the remote copy while some of its images are still outstanding
            if (feedOptions.CurrentValue.Source == "Sftp" && feedOptions.CurrentValue.Sftp.DeleteRemoteAfterProcessing && missing == 0)
                await session.DeleteAsync(file, ct);

            return new FileOutcome(FileResult.Processed, upserted, null, stale, stored);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogError(ex, "Failed processing {File}", file.Name);
            db.ChangeTracker.Clear();
            try { await Record(file, prev?.Hash ?? "", "Failed", ex.Message, 0, new Tail(), ct); }
            catch (Exception ex2) { log.LogError(ex2, "Could not record failure for {File}", file.Name); }
            return new FileOutcome(FileResult.Failed, 0, ex.Message);
        }
    }

    private record Tail(int Missing = 0, string? SideRefs = null, string? SideSignature = null, DateTime? NextRecheckUtc = null, int Retries = 0);

    private async Task Record(FeedFileInfo file, string hash, string status, string? message, int count, Tail tail, CancellationToken ct)
    {
        var row = await db.ProcessedFiles.FirstOrDefaultAsync(f => f.Path == file.Path, ct);
        if (row == null) { row = new ProcessedFile { Path = file.Path }; db.ProcessedFiles.Add(row); }
        row.Size = file.Size; row.ModifiedUtc = file.ModifiedUtc; row.Hash = hash;
        row.Status = status; row.Message = message; row.ListingCount = count; row.ProcessedUtc = DateTime.UtcNow;
        row.MissingImages = tail.Missing; row.SideRefs = tail.SideRefs; row.SideSignature = tail.SideSignature;
        row.NextRecheckUtc = tail.NextRecheckUtc; row.ImageRetries = tail.Retries;
        await db.SaveChangesAsync(ct);
    }

    private void Archive(FeedFileInfo file, byte[] bytes, string hash)
    {
        try
        {
            var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}_{hash[..8]}_{ImageStore.SafeName(file.Name)}";
            File.WriteAllBytes(Path.Combine(paths.Archive, name), CredentialScrubber.Scrub(file.Name, bytes));
        }
        catch (Exception ex) { log.LogWarning("Could not archive {File}: {Message}", file.Name, ex.Message); }
    }
}
