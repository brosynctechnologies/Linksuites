using System.Text;
using System.Text.Unicode;

namespace Saas.Application.Courses;

/// <summary>
/// Where course media is stored and what it is served as. Videos and lesson files live under "private/" (never served by /uploads, and
/// kept in the private bucket on R2), reached only through signed links; a video thumbnail stays public under a random name. The stored
/// type of a file comes from its own bytes (lesson files) or its checked extension (videos), never from the browser's Content-Type.
/// </summary>
public static class CourseFiles
{
    public static string VideoSourceKey(Guid tenantId, Guid videoId, string ext) => $"private/{tenantId}/videos/{videoId:N}/source{ext}";

    /// <summary>The HLS folder: private, and with a random name, so knowing the video's id says nothing about where its files are.</summary>
    public static string HlsPrefix(Guid tenantId, Guid videoId) => $"private/{tenantId}/videos/{videoId:N}/hls-{Guid.NewGuid():N}";

    /// <summary>The poster frame: public (the course page shows it), under a random name unrelated to the video.</summary>
    public static string ThumbnailKey(Guid tenantId) => $"{tenantId}/video-thumbs/{Guid.NewGuid():N}.jpg";

    public static string ResourceKey(Guid tenantId, Guid lessonId, string ext) => $"private/{tenantId}/resources/{lessonId:N}/{Guid.NewGuid():N}{ext}";

    public static string VideoContentType(string ext) => ext.ToLowerInvariant() switch
    {
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        _ => "video/mp4",
    };

    private static readonly Dictionary<string, string> ZipTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".zip"] = "application/zip",
    };

    private static readonly Dictionary<string, string> OleTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".doc"] = "application/msword",
        [".xls"] = "application/vnd.ms-excel",
        [".ppt"] = "application/vnd.ms-powerpoint",
    };

    private static readonly Dictionary<string, string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".md"] = "text/plain",
    };

    /// <summary>
    /// The allow-list: PDF, PNG/JPEG/WebP/GIF, Word/Excel/PowerPoint (new and old formats), ZIP, and plain text (.txt, .csv, .md: valid
    /// UTF-8 without NUL bytes or markup at the start). Returns the extension the file is stored under and its served type, or null for
    /// anything else (HTML, SVG, scripts, executables).
    /// </summary>
    public static (string Extension, string ContentType)? Sniff(ReadOnlySpan<byte> head, string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (head.StartsWith("%PDF-"u8)) return (".pdf", "application/pdf");
        if (head is [0xFF, 0xD8, 0xFF, ..]) return (".jpg", "image/jpeg");
        if (head is [0x89, 0x50, 0x4E, 0x47, ..]) return (".png", "image/png");
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8)) return (".gif", "image/gif");
        if (head is [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..]) return (".webp", "image/webp");
        if (head is [0x50, 0x4B, 0x03, 0x04, ..])
            return ZipTypes.TryGetValue(ext, out var zip) ? (ext.ToLowerInvariant(), zip) : null;
        if (head is [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, ..])
            return OleTypes.TryGetValue(ext, out var ole) ? (ext.ToLowerInvariant(), ole) : null;
        if (TextTypes.TryGetValue(ext, out var text) && IsPlainText(head)) return (ext.ToLowerInvariant(), text);
        return null;
    }

    private static bool IsPlainText(ReadOnlySpan<byte> head)
    {
        if (head.Length == 0 || head.Contains((byte)0)) return false;
        // The head may end mid-character: drop up to 3 trailing bytes of an incomplete sequence before validating.
        var end = head.Length;
        for (var i = 1; i <= 3 && end - i >= 0; i++)
        {
            var b = head[end - i];
            if ((b & 0xC0) == 0x80) continue;
            if (b >= 0xC0) end -= i;
            break;
        }
        if (!Utf8.IsValid(head[..end])) return false;
        var start = Encoding.UTF8.GetString(head[..Math.Min(end, 64)]).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return !start.StartsWith('<');
    }

    /// <summary>The served type of a stored lesson file, from the extension it was stored under (set by <see cref="Sniff"/>).</summary>
    public static string ResourceContentType(string key)
    {
        var ext = Path.GetExtension(key);
        return ext.ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ when ZipTypes.TryGetValue(ext, out var zip) => zip,
            _ when OleTypes.TryGetValue(ext, out var ole) => ole,
            _ when TextTypes.TryGetValue(ext, out var text) => text,
            _ => "application/octet-stream",
        };
    }
}
