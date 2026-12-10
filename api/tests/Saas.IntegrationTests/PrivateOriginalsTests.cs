using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Infrastructure.Property;

namespace Saas.IntegrationTests;

/// <summary>
/// Security pass item 3: uploaded photo originals (camera files, often with GPS) are private under random names and lose their metadata;
/// and the server command that moves older course media and originals into private storage.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class PrivateOriginalsTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);
    private const string Secret = "GPS-SECRET-6.5244N-3.3792E";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    /// <summary>A real JPEG carrying an EXIF block (orientation 6 and a description holding <see cref="Secret"/>) and a comment.</summary>
    internal static byte[] JpegWithMetadata()
    {
        var jpeg = SecurityFilesTests.Jpeg(64, 48);
        var text = Encoding.ASCII.GetBytes(Secret + "\0");
        var tiff = new List<byte> { 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0x02, 0x00 };
        tiff.AddRange([0x0E, 0x01, 0x02, 0x00, .. BitConverter.GetBytes(text.Length), .. BitConverter.GetBytes(38)]); // ImageDescription
        tiff.AddRange([0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00]); // Orientation = 6 (rotate 90)
        tiff.AddRange([0x00, 0x00, 0x00, 0x00]);
        tiff.AddRange(text);
        var exif = Encoding.ASCII.GetBytes("Exif\0\0").Concat(tiff).ToArray();
        var comment = Encoding.ASCII.GetBytes(Secret);
        var segments = new List<byte> { 0xFF, 0xE1, (byte)((exif.Length + 2) >> 8), (byte)(exif.Length + 2) };
        segments.AddRange(exif);
        segments.AddRange([0xFF, 0xFE, (byte)((comment.Length + 2) >> 8), (byte)(comment.Length + 2), .. comment]);
        return [.. jpeg[..2], .. segments, .. jpeg[2..]];
    }

    private static bool Contains(byte[] haystack, string needle) => haystack.AsSpan().IndexOf(Encoding.ASCII.GetBytes(needle)) >= 0;

    private async Task<byte[]?> ReadAsync(string key)
    {
        using var scope = api.Services.CreateScope();
        await using var stream = await scope.ServiceProvider.GetRequiredService<IFileStorage>().OpenReadAsync(key, Ct);
        if (stream is null) return null;
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    [Fact]
    public void Metadata_is_stripped_but_the_orientation_is_kept()
    {
        var photo = JpegWithMetadata();
        Assert.True(Contains(photo, Secret));
        using (var codec = SkiaSharp.SKCodec.Create(new MemoryStream(photo))) Assert.Equal(SkiaSharp.SKEncodedOrigin.RightTop, codec.EncodedOrigin);

        var clean = ImageMetadata.Strip(photo);
        Assert.False(Contains(clean, Secret));
        Assert.False(Contains(clean, "GPS"));
        using (var codec = SkiaSharp.SKCodec.Create(new MemoryStream(clean))) Assert.Equal(SkiaSharp.SKEncodedOrigin.RightTop, codec.EncodedOrigin);
        using (var bitmap = SkiaSharp.SKBitmap.Decode(clean)) Assert.Equal((64, 48), (bitmap.Width, bitmap.Height));

        // PNG text chunks go too.
        using var pngBitmap = new SkiaSharp.SKBitmap(8, 8);
        pngBitmap.Erase(SkiaSharp.SKColors.Teal);
        using var pngImage = SkiaSharp.SKImage.FromBitmap(pngBitmap);
        using var pngData = pngImage.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var withText = InsertPngText(pngData.ToArray(), Secret);
        Assert.True(Contains(withText, Secret));
        var cleanPng = ImageMetadata.Strip(withText);
        Assert.False(Contains(cleanPng, Secret));
        using (var bitmap = SkiaSharp.SKBitmap.Decode(cleanPng)) Assert.Equal(8, bitmap.Width);
    }

    private static byte[] InsertPngText(byte[] png, string text)
    {
        var data = Encoding.ASCII.GetBytes("Comment\0" + text);
        var chunk = new List<byte>();
        chunk.AddRange(BitConverter.GetBytes(data.Length).Reverse());
        var typeAndData = Encoding.ASCII.GetBytes("tEXt").Concat(data).ToArray();
        chunk.AddRange(typeAndData);
        chunk.AddRange(BitConverter.GetBytes(Crc32(typeAndData)).Reverse());
        return [.. png[..33], .. chunk, .. png[33..]]; // after the 8-byte signature and the 25-byte IHDR chunk
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    [Fact]
    public async Task Listing_photo_originals_are_private_random_and_without_metadata()
    {
        var agency = await kit.AgencyAsync("Private Originals Realty");
        var listingId = (await kit.CreateListingAsync(agency.Client, await kit.ListingBodyAsync())).GetProperty("id").GetGuid();
        var form = new MultipartFormDataContent { { new ByteArrayContent(JpegWithMetadata()), "file", "IMG_0001.jpg" } };
        var mediaId = (await Json(await agency.Client.PostAsync($"/api/property/listings/{listingId}/media", form, Ct))).GetProperty("id").GetGuid();

        var media = await api.WithDbAsync(db => db.ListingMedia.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == mediaId, Ct));
        Assert.StartsWith("private/", media.OriginalKey);
        Assert.DoesNotContain(mediaId.ToString("N"), media.OriginalKey);
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync($"/uploads/{media.OriginalKey}", Ct)).StatusCode);
        var original = await ReadAsync(media.OriginalKey);
        Assert.NotNull(original);
        Assert.False(Contains(original, Secret));

        // Processing still works from the private original (and still honours the orientation).
        using (var scope = api.Services.CreateScope())
        {
            var processor = ActivatorUtilities.CreateInstance<PhotoProcessor>(scope.ServiceProvider);
            while (await processor.ProcessNextAsync(Ct)) { }
        }
        var processed = await api.WithDbAsync(db => db.ListingMedia.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == mediaId, Ct));
        Assert.Equal("Ready", processed.Status.ToString());
        Assert.True(processed.Height > processed.Width); // 64 x 48, turned upright by orientation 6
    }

    [Fact]
    public async Task Raw_image_uploads_lose_their_metadata()
    {
        var (buffer, ext, _) = await ImageUploads.ReadAsync(new Upload(new MemoryStream(JpegWithMetadata()), "logo.jpg", "image/jpeg", JpegWithMetadata().Length), Ct);
        Assert.Equal(".jpg", ext);
        Assert.False(Contains(buffer.ToArray(), Secret));
    }

    [Fact]
    public async Task The_move_command_puts_older_course_media_and_photo_originals_into_private_storage()
    {
        // Course media saved under the old public keys.
        var flow = new CourseFlowTests(api);
        var (tutor, tenantId) = await flow.TutorAsync("LegacyMedia");
        var course = await flow.CreateCourseAsync(tutor, "Legacy media", 0, isFree: true);
        var (videoLesson, textLesson, _, _) = await flow.BuildCurriculumAsync(tutor, course);
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\nlegacy\n%%EOF\n");
        await Json(await tutor.PostAsync($"/api/studio/lessons/{textLesson}/resources",
            new MultipartFormDataContent { { new ByteArrayContent(pdf), "file", "legacy.pdf" } }, Ct));

        using var scope = api.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var video = await api.WithDbAsync(db => db.Videos.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.LessonId == videoLesson, Ct));
        var videoBytes = await ReadAsync(video.SourceKey);
        var mp4Key = $"{tenantId}/videos/{video.Id:N}/source.mp4";
        await storage.SaveAsync(mp4Key, new MemoryStream(videoBytes!), "video/mp4", Ct);
        await storage.DeleteAsync(video.SourceKey, Ct);

        // A second, transcoded (HLS) video in the old layout: master playlist, one rendition, one segment.
        var hlsVideoId = Guid.CreateVersion7();
        var hlsPrefix = $"{tenantId}/videos/{hlsVideoId:N}/hls";
        await storage.SaveAsync($"{hlsPrefix}/master.m3u8", new MemoryStream("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\n240p/index.m3u8\n"u8.ToArray()), "application/vnd.apple.mpegurl", Ct);
        await storage.SaveAsync($"{hlsPrefix}/240p/index.m3u8", new MemoryStream("#EXTM3U\n#EXTINF:4,\nseg_000.ts\n#EXT-X-ENDLIST\n"u8.ToArray()), "application/vnd.apple.mpegurl", Ct);
        await storage.SaveAsync($"{hlsPrefix}/240p/seg_000.ts", new MemoryStream([0x47, 1, 2, 3]), "video/mp2t", Ct);
        await storage.SaveAsync($"{tenantId}/videos/{hlsVideoId:N}/source.mov", new MemoryStream([9, 9, 9]), "video/quicktime", Ct);

        var resource = await api.WithDbAsync(db => db.LessonResources.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.LessonId == textLesson, Ct));
        var oldResourceKey = $"{tenantId}/resources/{textLesson:N}/{Guid.NewGuid():N}-legacy.pdf";
        await storage.SaveAsync(oldResourceKey, new MemoryStream(pdf), "application/pdf", Ct);
        await storage.DeleteAsync(resource.StorageKey, Ct);

        await api.WithDbAsync(async db =>
        {
            await db.Videos.IgnoreQueryFilters().Where(v => v.Id == video.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.SourceKey, mp4Key).SetProperty(v => v.PlaybackKey, mp4Key), Ct);
            db.Videos.Add(new Saas.Domain.Courses.Video
            {
                Id = hlsVideoId, TenantId = tenantId, LessonId = textLesson, SourceKey = $"{tenantId}/videos/{hlsVideoId:N}/source.mov",
                Format = "hls", PlaybackKey = hlsPrefix, Status = Saas.Domain.Courses.VideoStatus.Ready, Renditions = ["240p"],
            });
            await db.LessonResources.IgnoreQueryFilters().Where(r => r.Id == resource.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.StorageKey, oldResourceKey).SetProperty(r => r.Url, $"/uploads/{oldResourceKey}"), Ct);
            return await db.SaveChangesAsync(Ct);
        });

        // A listing photo still waiting to be processed, its original under the old public key.
        var agency = await kit.AgencyAsync("Legacy Originals Realty");
        var listingId = (await kit.CreateListingAsync(agency.Client, await kit.ListingBodyAsync())).GetProperty("id").GetGuid();
        var mediaId = (await Json(await agency.Client.PostAsync($"/api/property/listings/{listingId}/media",
            new MultipartFormDataContent { { new ByteArrayContent(SecurityFilesTests.Jpeg(40, 30)), "file", "a.jpg" } }, Ct))).GetProperty("id").GetGuid();
        var media = await api.WithDbAsync(db => db.ListingMedia.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == mediaId, Ct));
        var oldOriginal = $"property/{media.TenantId}/{listingId}/{mediaId:N}-original.jpg";
        await storage.SaveAsync(oldOriginal, new MemoryStream((await ReadAsync(media.OriginalKey))!), "image/jpeg", Ct);
        await storage.DeleteAsync(media.OriginalKey, Ct);
        await api.WithDbAsync(db => db.ListingMedia.IgnoreQueryFilters().Where(m => m.Id == mediaId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.OriginalKey, oldOriginal), Ct));

        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync($"/uploads/{mp4Key}", Ct)).StatusCode); // the exposure being fixed

        // Dry run: reports, moves nothing.
        var dry = new StringWriter();
        Assert.Equal(0, await Saas.Api.Infrastructure.SecurityCli.RunAsync(api.Services, ["security", "move-private-media", "--dry-run"], dry, Ct));
        Assert.Contains("Would move", dry.ToString());
        Assert.NotNull(await ReadAsync(mp4Key));

        var output = new StringWriter();
        Assert.True(await Saas.Api.Infrastructure.SecurityCli.RunAsync(api.Services, ["security", "move-private-media"], output, Ct) == 0, output.ToString());

        var movedVideo = await api.WithDbAsync(db => db.Videos.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.Id == video.Id, Ct));
        Assert.StartsWith("private/", movedVideo.SourceKey);
        Assert.Equal(movedVideo.SourceKey, movedVideo.PlaybackKey);
        Assert.Equal(videoBytes, await ReadAsync(movedVideo.SourceKey));
        Assert.Null(await ReadAsync(mp4Key));
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync($"/uploads/{mp4Key}", Ct)).StatusCode);

        var movedHls = await api.WithDbAsync(db => db.Videos.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.Id == hlsVideoId, Ct));
        Assert.StartsWith("private/", movedHls.PlaybackKey);
        Assert.StartsWith("private/", movedHls.SourceKey);
        Assert.Equal(new byte[] { 0x47, 1, 2, 3 }, await ReadAsync($"{movedHls.PlaybackKey}/240p/seg_000.ts"));
        Assert.NotNull(await ReadAsync($"{movedHls.PlaybackKey}/master.m3u8"));
        Assert.Null(await ReadAsync($"{hlsPrefix}/240p/seg_000.ts"));
        Assert.Null(await ReadAsync($"{hlsPrefix}/master.m3u8"));

        var movedResource = await api.WithDbAsync(db => db.LessonResources.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == resource.Id, Ct));
        Assert.StartsWith("private/", movedResource.StorageKey);
        Assert.DoesNotContain("/uploads/", movedResource.Url);
        Assert.Equal(pdf, await ReadAsync(movedResource.StorageKey));
        Assert.Null(await ReadAsync(oldResourceKey));

        var movedMedia = await api.WithDbAsync(db => db.ListingMedia.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == mediaId, Ct));
        Assert.StartsWith("private/", movedMedia.OriginalKey);
        Assert.NotNull(await ReadAsync(movedMedia.OriginalKey));
        Assert.Null(await ReadAsync(oldOriginal));

        // The moved video still plays through its signed link; a second run has nothing left to move.
        await flow.PublishAsync(tutor, course);
        var learner = await flow.LearnerAsync("LegacyMediaLearner");
        await Json(await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = course }, Ct));
        var watch = await Json(await learner.GetAsync($"/api/learn/lessons/{videoLesson}", Ct));
        var played = await api.CreateClient().GetAsync(new Uri(watch.GetProperty("video").GetProperty("url").GetString()!).PathAndQuery, Ct);
        Assert.Equal(videoBytes, await played.Content.ReadAsByteArrayAsync(Ct));

        var again = new StringWriter();
        Assert.Equal(0, await Saas.Api.Infrastructure.SecurityCli.RunAsync(api.Services, ["security", "move-private-media"], again, Ct));
        Assert.Contains("Moved 0 file(s)", again.ToString());
    }
}
