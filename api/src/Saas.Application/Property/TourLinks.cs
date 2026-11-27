using System.Text.RegularExpressions;
using Saas.Domain.Property;

namespace Saas.Application.Property;

/// <summary>
/// A tour or video link, read. <see cref="Provider"/> and <see cref="Id"/> are set when the link is a YouTube, Vimeo or Matterport
/// video or tour we can embed; <see cref="Error"/> when it is on one of those hosts but points at no video (a channel, a home page).
/// Any other https link stays a plain outbound link and is never embedded.
/// </summary>
public sealed record TourLink(EmbedProvider? Provider, string? Id, string? CanonicalUrl, string? Error);

/// <summary>A link the listing page can play: the provider, its id, the player URL (only ever built here) and the provider's own page.</summary>
public sealed record EmbedDto(EmbedProvider Provider, string Id, string EmbedUrl, string WatchUrl);

/// <summary>
/// The allow-list for embedded tours and videos. Links are matched on the exact host (never a suffix or a substring), with no
/// user info or port, and the video id must match the provider's id format, so the player URL can only ever be one of three
/// fixed shapes. YouTube plays from youtube-nocookie.com and Vimeo with do-not-track.
/// </summary>
public static partial class TourLinks
{
    private static readonly HashSet<string> YouTubeHosts = ["youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "youtube-nocookie.com", "www.youtube-nocookie.com"];
    private static readonly HashSet<string> YouTuBeHosts = ["youtu.be", "www.youtu.be"];
    private static readonly HashSet<string> VimeoHosts = ["vimeo.com", "www.vimeo.com", "player.vimeo.com"];
    private static readonly HashSet<string> MatterportHosts = ["my.matterport.com", "matterport.com", "www.matterport.com"];

    // \z, not $: $ also matches before a final newline, so "id\n" would pass.
    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}\z")]
    private static partial Regex YouTubeId();

    [GeneratedRegex(@"^[0-9]{1,12}\z")]
    private static partial Regex VimeoNumber();

    [GeneratedRegex(@"^[0-9a-f]{6,20}\z")]
    private static partial Regex VimeoHash();

    [GeneratedRegex(@"^[A-Za-z0-9]{11}\z")]
    private static partial Regex MatterportId();

    private static TourLink None => new(null, null, null, null);
    private static TourLink Fail(string message) => new(null, null, null, message);

    public static TourLink Parse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return None;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return None;
        if (!string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort) return None;
        var host = u.IdnHost.ToLowerInvariant();
        var segments = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = Query(u.Query);

        if (YouTuBeHosts.Contains(host))
            return YouTube(segments.FirstOrDefault());
        if (YouTubeHosts.Contains(host))
        {
            if (segments is ["watch"]) return YouTube(query.GetValueOrDefault("v"));
            if (segments is ["shorts" or "embed" or "live" or "v", var id, ..]) return YouTube(id);
            return Fail("That YouTube link isn't a video. Open the video and copy its link.");
        }
        if (VimeoHosts.Contains(host))
        {
            var parts = host == "player.vimeo.com" && segments is ["video", ..] ? segments[1..] : segments;
            if (parts is [var number, ..] && VimeoNumber().IsMatch(number))
            {
                var hash = parts.Length > 1 && VimeoHash().IsMatch(parts[1]) ? parts[1] : query.GetValueOrDefault("h");
                var id = hash is not null && VimeoHash().IsMatch(hash) ? $"{number}:{hash}" : number;
                return new TourLink(EmbedProvider.Vimeo, id, hash is not null && id.Contains(':') ? $"https://vimeo.com/{number}/{hash}" : $"https://vimeo.com/{number}", null);
            }
            return Fail("That Vimeo link isn't a video. Open the video and copy its link.");
        }
        if (MatterportHosts.Contains(host))
        {
            var id = segments is ["show"] ? query.GetValueOrDefault("m")
                : segments is ["discover", "space", var space, ..] ? space
                : null;
            return id is not null && MatterportId().IsMatch(id)
                ? new TourLink(EmbedProvider.Matterport, id, $"https://my.matterport.com/show/?m={id}", null)
                : Fail("That Matterport link isn't a tour. Use the share link, like my.matterport.com/show/?m=...");
        }
        return None;
    }

    private static TourLink YouTube(string? id) => id is not null && YouTubeId().IsMatch(id)
        ? new TourLink(EmbedProvider.YouTube, id, $"https://www.youtube.com/watch?v={id}", null)
        : Fail("That YouTube link isn't a video. Open the video and copy its link.");

    /// <summary>The player URL for a stored provider and id; null when the id isn't in the provider's format (never trusted as stored).</summary>
    public static string? EmbedUrl(EmbedProvider provider, string id) => provider switch
    {
        EmbedProvider.YouTube when YouTubeId().IsMatch(id) => $"https://www.youtube-nocookie.com/embed/{id}",
        EmbedProvider.Vimeo when VimeoParts(id) is (var number, var hash) => hash is null
            ? $"https://player.vimeo.com/video/{number}?dnt=1"
            : $"https://player.vimeo.com/video/{number}?dnt=1&h={hash}",
        EmbedProvider.Matterport when MatterportId().IsMatch(id) => $"https://my.matterport.com/show/?m={id}",
        _ => null,
    };

    /// <summary>The provider's own page for the video or tour, for the "open on YouTube" fallback link.</summary>
    public static string? WatchUrl(EmbedProvider provider, string id) => provider switch
    {
        EmbedProvider.YouTube when YouTubeId().IsMatch(id) => $"https://www.youtube.com/watch?v={id}",
        EmbedProvider.Vimeo when VimeoParts(id) is (var number, var hash) => hash is null ? $"https://vimeo.com/{number}" : $"https://vimeo.com/{number}/{hash}",
        EmbedProvider.Matterport when MatterportId().IsMatch(id) => $"https://my.matterport.com/show/?m={id}",
        _ => null,
    };

    /// <summary>The embed for a stored provider and id, or null when there is none (or the stored id isn't valid).</summary>
    public static EmbedDto? Embed(EmbedProvider? provider, string? id) =>
        provider is { } p && id is not null && EmbedUrl(p, id) is { } embed && WatchUrl(p, id) is { } watch ? new EmbedDto(p, id, embed, watch) : null;

    /// <summary>The embed for a link: its stored provider and id, or (for links saved before tours were embedded) the link read now.</summary>
    public static EmbedDto? Embed(EmbedProvider? provider, string? id, string? url)
    {
        if (provider is not null) return Embed(provider, id);
        var parsed = Parse(url);
        return Embed(parsed.Provider, parsed.Id);
    }

    private static (string Number, string? Hash)? VimeoParts(string id)
    {
        var parts = id.Split(':');
        if (parts.Length > 2 || !VimeoNumber().IsMatch(parts[0])) return null;
        if (parts.Length == 2 && !VimeoHash().IsMatch(parts[1])) return null;
        return (parts[0], parts.Length == 2 ? parts[1] : null);
    }

    private static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var key = Uri.UnescapeDataString(pair[..eq]);
            result.TryAdd(key, Uri.UnescapeDataString(pair[(eq + 1)..]));
        }
        return result;
    }
}
