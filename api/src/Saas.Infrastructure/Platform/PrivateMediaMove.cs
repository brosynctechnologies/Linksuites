using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Application.Courses;
using Saas.Application.Property;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Platform;

public sealed record PrivateMediaMoveReport(int Moved, int Missing, int Failed);

/// <summary>
/// Moves files stored before the security pass into private storage: course videos (the upload and its HLS files), lesson files, and photo
/// originals still waiting for the photo processor (listing, project, banner and guide photos). Works through <see cref="IFileStorage"/>, so
/// the same command serves the uploads volume and R2. Each file is copied to its new private key, the row is saved, then the old file is
/// deleted, so a run stopped halfway leaves every row pointing at a file that exists; running it again carries on (rows already under
/// "private/" are skipped).
/// </summary>
public sealed class PrivateMediaMove(AppDbContext db, IFileStorage storage)
{
    private const string Private = "private/";
    private int moved, missing, failed;
    private bool dryRun;
    private Action<string> log = _ => { };

    public async Task<PrivateMediaMoveReport> RunAsync(bool dry, Action<string> output, CancellationToken ct)
    {
        (dryRun, log, moved, missing, failed) = (dry, output, 0, 0, 0);
        await VideosAsync(ct);
        await ResourcesAsync(ct);
        await OriginalsAsync(db.ListingMedia, m => m.OriginalKey, (m, k) => m.OriginalKey = k, ct);
        await OriginalsAsync(db.ProjectMedia, m => m.OriginalKey, (m, k) => m.OriginalKey = k, ct);
        await OriginalsAsync(db.BannerImages, m => m.OriginalKey, (m, k) => m.OriginalKey = k, ct);
        await OriginalsAsync(db.ArticleImages, m => m.OriginalKey, (m, k) => m.OriginalKey = k, ct);
        return new(moved, missing, failed);
    }

    private async Task VideosAsync(CancellationToken ct)
    {
        var videos = await db.Videos.IgnoreQueryFilters()
            .Where(v => !v.SourceKey.StartsWith(Private) || (v.PlaybackKey != null && !v.PlaybackKey.StartsWith(Private))).ToListAsync(ct);
        foreach (var v in videos)
        {
            try
            {
                var sharedPlayback = v.PlaybackKey == v.SourceKey;
                if (!v.SourceKey.StartsWith(Private, StringComparison.Ordinal))
                {
                    var ext = Path.GetExtension(v.SourceKey);
                    var target = CourseFiles.VideoSourceKey(v.TenantId, v.Id, ext);
                    if (await CopyAsync(v.SourceKey, target, CourseFiles.VideoContentType(ext), ct) is { } old)
                    {
                        v.SourceKey = target;
                        if (sharedPlayback) v.PlaybackKey = target;
                        await SaveThenDeleteAsync([old], ct);
                    }
                }
                if (v.Format == "hls" && v.PlaybackKey is { } prefix && !prefix.StartsWith(Private, StringComparison.Ordinal))
                {
                    var files = await HlsFilesAsync(prefix, ct);
                    if (files.Count == 0) { missing++; log($"Missing HLS files: {prefix}"); continue; }
                    var target = CourseFiles.HlsPrefix(v.TenantId, v.Id);
                    var olds = new List<string>();
                    foreach (var file in files)
                    {
                        var type = file.EndsWith(".m3u8", StringComparison.Ordinal) ? "application/vnd.apple.mpegurl" : "video/mp2t";
                        if (await CopyAsync($"{prefix}/{file}", $"{target}/{file}", type, ct) is { } old) olds.Add(old);
                    }
                    if (!dryRun && olds.Count == files.Count)
                    {
                        v.PlaybackKey = target;
                        await SaveThenDeleteAsync(olds, ct);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++;
                log($"Failed: video {v.Id}: {ex.Message}");
            }
        }
    }

    /// <summary>Every file of an HLS folder, read from its playlists: master.m3u8, each rendition's playlist, and their segments.</summary>
    private async Task<List<string>> HlsFilesAsync(string prefix, CancellationToken ct)
    {
        var master = await ReadTextAsync($"{prefix}/master.m3u8", ct);
        if (master is null) return [];
        var files = new List<string> { "master.m3u8" };
        foreach (var playlist in Uris(master))
        {
            var text = await ReadTextAsync($"{prefix}/{playlist}", ct);
            if (text is null) continue;
            files.Add(playlist);
            var folder = playlist.Contains('/') ? playlist[..(playlist.LastIndexOf('/') + 1)] : "";
            files.AddRange(Uris(text).Select(segment => folder + segment));
        }
        return files.Where(f => !f.Contains("..") && !f.StartsWith('/') && !f.Contains("://")).Distinct().ToList();
    }

    private static IEnumerable<string> Uris(string playlist) =>
        playlist.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));

    private async Task<string?> ReadTextAsync(string key, CancellationToken ct)
    {
        await using var stream = await storage.OpenReadAsync(key, ct);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }

    private async Task ResourcesAsync(CancellationToken ct)
    {
        var resources = await db.LessonResources.IgnoreQueryFilters().Where(r => !r.StorageKey.StartsWith(Private)).ToListAsync(ct);
        foreach (var r in resources)
        {
            try
            {
                var ext = Path.GetExtension(r.StorageKey).ToLowerInvariant();
                var target = CourseFiles.ResourceKey(r.TenantId, r.LessonId, ext);
                if (await CopyAsync(r.StorageKey, target, CourseFiles.ResourceContentType(target), ct) is not { } old) continue;
                r.StorageKey = target;
                r.Url = ""; // links are signed per viewer now
                await SaveThenDeleteAsync([old], ct);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++;
                log($"Failed: lesson file {r.Id}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Originals still stored (photos not yet processed, or that failed): moved. A processed photo's original was deleted by the processor;
    /// its row is left as it is (nothing to protect), and it isn't counted as missing.
    /// </summary>
    private async Task OriginalsAsync<T>(DbSet<T> set, Func<T, string> key, Action<T, string> setKey, CancellationToken ct) where T : class
    {
        var rows = (await set.IgnoreQueryFilters().ToListAsync(ct)).Where(r => !key(r).StartsWith(Private, StringComparison.Ordinal) && key(r).Length > 0).ToList();
        foreach (var row in rows)
        {
            var current = key(row);
            try
            {
                await using (var probe = await storage.OpenReadAsync(current, ct))
                    if (probe is null) continue;
                var slash = current.LastIndexOf('/');
                var folder = slash > 0 ? current[..slash] : "originals";
                var ext = Path.GetExtension(current).TrimStart('.').ToLowerInvariant();
                var target = ListingMediaService.OriginalKey(folder, ext);
                if (await CopyAsync(current, target, ListingMediaService.ContentTypeFor(ext), ct) is not { } old) continue;
                setKey(row, target);
                await SaveThenDeleteAsync([old], ct);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++;
                log($"Failed: original {current}: {ex.Message}");
            }
        }
    }

    /// <summary>Copies one file (the metadata of an image original removed on the way); returns the old key to delete, or null if missing.</summary>
    private async Task<string?> CopyAsync(string from, string to, string contentType, CancellationToken ct)
    {
        await using var source = await storage.OpenReadAsync(from, ct);
        if (source is null)
        {
            missing++;
            log($"Missing: {from}");
            return null;
        }
        moved++;
        log($"{(dryRun ? "Would move" : "Moving")} {from} -> {to}");
        if (dryRun) return from;
        if (contentType.StartsWith("image/", StringComparison.Ordinal))
        {
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, ct);
            using var clean = ImageMetadata.Strip(buffer);
            await storage.SaveAsync(to, clean, contentType, ct);
        }
        else await storage.SaveAsync(to, source, contentType, ct);
        return from;
    }

    private async Task SaveThenDeleteAsync(IReadOnlyList<string> oldKeys, CancellationToken ct)
    {
        if (dryRun)
        {
            db.ChangeTracker.Clear();
            return;
        }
        await db.SaveChangesAsync(ct);
        foreach (var key in oldKeys) await storage.DeleteAsync(key, ct);
    }
}
