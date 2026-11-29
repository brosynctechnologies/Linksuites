using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Property;

namespace Saas.Application.Property;

// Wave 4 (4d): guides (area guides and renting tips) written by platform admins, public at /guides and /guides/{slug}.

public sealed record ArticleCardDto(Guid Id, string Title, string Slug, string Summary, string? CoverUrl, IReadOnlyList<string> Tags,
    DateTimeOffset? PublishedAt, DateTimeOffset? UpdatedAt);
/// <summary>
/// A piece of a rendered guide. <c>html</c>: safe HTML made from the markdown (every character of the source is encoded; only the
/// renderer's own tags are added). <c>listing</c>: an embedded live listing card. <c>area</c>: a place with its best live listings.
/// </summary>
public sealed record GuideBlockDto(string Type, string? Html = null, ListingCardDto? Listing = null, LocationDto? Area = null,
    IReadOnlyList<ListingCardDto>? Listings = null);
public sealed record ArticleDto(Guid Id, string Title, string Slug, string Summary, string? CoverUrl, IReadOnlyList<string> Tags,
    DateTimeOffset? PublishedAt, DateTimeOffset? UpdatedAt, string AuthorName, IReadOnlyList<LocationDto> Areas, IReadOnlyList<GuideBlockDto> Blocks);

public sealed record ArticleSummaryDto(Guid Id, string Title, string Slug, ArticleStatus Status, IReadOnlyList<string> Tags, DateTimeOffset? PublishedAt,
    DateTimeOffset? UpdatedAt, DateTimeOffset CreatedAt);
public sealed record AdminArticleDto(Guid Id, string Title, string Slug, ArticleStatus Status, IReadOnlyList<string> Tags, DateTimeOffset? PublishedAt,
    DateTimeOffset? UpdatedAt, DateTimeOffset CreatedAt, string Summary, string Body, Guid? CoverImageId, string? CoverUrl, IReadOnlyList<string> AreaSlugs,
    string AuthorName, string PublicUrl);
public sealed record SaveArticleRequest(string? Title, string? Slug, string? Summary, string? Body, Guid? CoverImageId, IReadOnlyList<string>? Tags,
    IReadOnlyList<string>? AreaSlugs);
public sealed record PreviewArticleRequest(string? Body);
public sealed record ArticleImageDto(Guid Id, MediaStatus Status, string? Url, string? CardUrl, int Width, int Height, string? Error);

/// <summary>
/// The guides' markdown: <c>#</c>/<c>##</c> and <c>###</c> headings, paragraphs, <c>-</c> and <c>1.</c> lists, <c>&gt;</c> quotes,
/// <c>**bold**</c>, <c>_italic_</c>, <c>`code`</c>, links to https or site paths, images uploaded for guides (<c>![alt](url)</c> on its own
/// line), and embeds on their own line: <c>[[listing:{id}]]</c> and <c>[[area:{slug}]]</c>. Raw HTML is never passed through: the source
/// is encoded first, so <c>&lt;script&gt;</c> shows as text.
/// </summary>
public static partial class GuideMarkdown
{
    public sealed record Embed(string Kind, string Value);
    public sealed record Part(string? Html, Embed? Embed);

    [GeneratedRegex(@"^\[\[(listing|area):([A-Za-z0-9-]{1,80})\]\]$")]
    private static partial Regex EmbedLine();
    // Images may be http(s): only URLs of uploaded guide images are ever shown, whatever the storage serves them from.
    [GeneratedRegex(@"^!\[([^\]\r\n]*)\]\((https?://[^\s)]+)\)$")]
    private static partial Regex ImageLine();
    // A site path can't start with // or /\ (browsers read both as another host).
    // Placeholder characters (U+0001, never left in the source) can't be part of a link target.
    [GeneratedRegex(@"\[([^\]\r\n]+)\]\(((?:https://|/(?![/\\]))[^\s)\\\u0001]*)\)")]
    private static partial Regex Link();
    // C0 control characters other than tab and newline, and DEL: stripped from the source before rendering, so the renderer's
    // U+0001 placeholders can't be typed.
    [GeneratedRegex(@"[\u0000-\u0008\u000B-\u001F\u007F]")]
    private static partial Regex Controls();
    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();
    [GeneratedRegex(@"(?<![\w])_(.+?)_(?![\w])")]
    private static partial Regex Italic();
    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex Code();
    [GeneratedRegex(@"^\d{1,3}\. ")]
    private static partial Regex Numbered();
    [GeneratedRegex(@"!\[[^\]\r\n]*\]\((https?://[^\s)]+)\)")]
    private static partial Regex AnyImage();

    /// <summary>Every image URL the markdown refers to, so the caller can say which are uploaded guide images.</summary>
    public static IReadOnlyList<string> ImageUrls(string? markdown) => AnyImage().Matches(markdown ?? "").Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>Splits the markdown into safe HTML and embeds. Images not in <paramref name="images"/> are dropped (their alt text stays).</summary>
    public static IReadOnlyList<Part> Render(string? markdown, IReadOnlySet<string> images)
    {
        var parts = new List<Part>();
        var html = new StringBuilder();
        var paragraph = new List<string>();
        var list = new List<string>();
        var ordered = false;
        var quote = new List<string>();

        void Flush()
        {
            if (paragraph.Count > 0) html.Append("<p>").Append(string.Join("<br>", paragraph)).Append("</p>");
            if (list.Count > 0) html.Append(ordered ? "<ol>" : "<ul>").Append(string.Concat(list.Select(i => $"<li>{i}</li>"))).Append(ordered ? "</ol>" : "</ul>");
            if (quote.Count > 0) html.Append("<blockquote><p>").Append(string.Join("<br>", quote)).Append("</p></blockquote>");
            paragraph.Clear();
            list.Clear();
            quote.Clear();
        }
        void FlushHtml()
        {
            Flush();
            if (html.Length > 0) parts.Add(new Part(html.ToString(), null));
            html.Clear();
        }

        foreach (var raw in Controls().Replace((markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n'), "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }
            if (EmbedLine().Match(line) is { Success: true } embed)
            {
                FlushHtml();
                parts.Add(new Part(null, new Embed(embed.Groups[1].Value, embed.Groups[2].Value.ToLowerInvariant())));
                continue;
            }
            if (ImageLine().Match(line) is { Success: true } image)
            {
                Flush();
                var alt = WebUtility.HtmlEncode(image.Groups[1].Value.Trim());
                if (images.Contains(image.Groups[2].Value))
                    html.Append($"<figure><img src=\"{WebUtility.HtmlEncode(image.Groups[2].Value)}\" alt=\"{alt}\" loading=\"lazy\">")
                        .Append(alt.Length > 0 ? $"<figcaption>{alt}</figcaption>" : "").Append("</figure>");
                else if (alt.Length > 0) html.Append($"<p>{alt}</p>");
                continue;
            }
            if (line.StartsWith("### ")) { Flush(); html.Append($"<h3>{Inline(line[4..])}</h3>"); continue; }
            if (line.StartsWith("## ")) { Flush(); html.Append($"<h2>{Inline(line[3..])}</h2>"); continue; }
            if (line.StartsWith("# ")) { Flush(); html.Append($"<h2>{Inline(line[2..])}</h2>"); continue; }
            if (line.StartsWith("> ") || line == ">")
            {
                if (paragraph.Count > 0 || list.Count > 0) Flush();
                quote.Add(Inline(line.Length > 2 ? line[2..] : ""));
                continue;
            }
            var bullet = line.StartsWith("- ") || line.StartsWith("* ");
            var number = Numbered().Match(line);
            if (bullet || number.Success)
            {
                if (paragraph.Count > 0 || quote.Count > 0 || (list.Count > 0 && ordered != number.Success)) Flush();
                ordered = number.Success;
                list.Add(Inline(bullet ? line[2..] : line[number.Length..]));
                continue;
            }
            if (list.Count > 0 || quote.Count > 0) Flush();
            paragraph.Add(Inline(line));
        }
        FlushHtml();
        return parts;
    }

    private static string Inline(string text)
    {
        var encoded = WebUtility.HtmlEncode(text.Trim());
        // Code and links first, set aside so bold and italics never reach inside them.
        var kept = new List<string>();
        string Keep(string s)
        {
            kept.Add(s);
            return $"\u0001{kept.Count - 1}\u0001";
        }
        encoded = Code().Replace(encoded, m => Keep($"<code>{m.Groups[1].Value}</code>"));
        encoded = Link().Replace(encoded, m =>
        {
            var href = m.Groups[2].Value;
            // The href is encoded text, so it can't hold a quote, a tag or a placeholder; if it somehow does, the link stays text.
            if (href.IndexOfAny(['"', '\'', '<', '>', '\u0001']) >= 0) return m.Value;
            var external = href.StartsWith("https://", StringComparison.Ordinal);
            return Keep(external ? $"<a href=\"{href}\" rel=\"noopener\" target=\"_blank\">{m.Groups[1].Value}</a>" : $"<a href=\"{href}\">{m.Groups[1].Value}</a>");
        });
        encoded = Bold().Replace(encoded, "<strong>$1</strong>");
        encoded = Italic().Replace(encoded, "<em>$1</em>");
        for (var i = kept.Count - 1; i >= 0; i--) encoded = encoded.Replace($"\u0001{i}\u0001", kept[i]);
        // Placeholders are never in the source (control characters are stripped), so none can be left; drop any just in case.
        return encoded.Replace("\u0001", "");
    }
}

/// <summary>Public guides: the list (by tag or area) and a guide with its embeds filled in. Published guides only.</summary>
public sealed class GuideService(IAppDbContext db, LocationTree locations, PropertySearchService search)
{
    public const int MaxListed = 2000;

    public async Task<Paged<ArticleCardDto>> ListAsync(string? tag, string? area, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 48);
        var rows = await db.Articles.AsNoTracking().Where(a => a.Status == ArticleStatus.Published).OrderByDescending(a => a.PublishedAt).Take(MaxListed)
            .Select(a => new { a.Id, a.Title, a.Slug, a.Summary, a.CoverUrl, a.Tags, a.AreaIds, a.PublishedAt, a.UpdatedAt }).ToListAsync(ct);
        var t = tag?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(t)) rows = rows.Where(r => r.Tags.Contains(t)).ToList();
        if (!string.IsNullOrWhiteSpace(area))
        {
            var tree = await locations.GetAsync(ct);
            // A guide about a place is listed on that place's page and on the pages of the places it sits in.
            var node = tree.Find(area) ?? throw new NotFoundException("Area");
            var subtree = tree.Subtree(node.Id);
            rows = rows.Where(r => r.AreaIds.Any(subtree.Contains)).ToList();
        }
        var items = rows.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new ArticleCardDto(r.Id, r.Title, r.Slug, r.Summary, r.CoverUrl, r.Tags, r.PublishedAt, r.UpdatedAt)).ToList();
        return new Paged<ArticleCardDto>(items, page, pageSize, rows.Count);
    }

    public async Task<ArticleDto> GetAsync(string slug, CancellationToken ct)
    {
        var s = slug.Trim().ToLowerInvariant();
        var a = await db.Articles.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == s && x.Status == ArticleStatus.Published, ct) ?? throw new NotFoundException("Guide");
        var tree = await locations.GetAsync(ct);
        var areas = a.AreaIds.Select(tree.Find).Where(n => n is not null).Select(n => PropertySearchService.ToDto(n!, tree)).ToList();
        return new ArticleDto(a.Id, a.Title, a.Slug, a.Summary, a.CoverUrl, a.Tags, a.PublishedAt, a.UpdatedAt, a.AuthorName, areas,
            await BlocksAsync(db, locations, search, a.Body, ct));
    }

    /// <summary>Renders a guide's markdown and fills its embeds: live listings only (others drop out), and each area's best four.</summary>
    public static async Task<IReadOnlyList<GuideBlockDto>> BlocksAsync(IAppDbContext db, LocationTree locations, PropertySearchService search, string body,
        CancellationToken ct)
    {
        var urls = GuideMarkdown.ImageUrls(body).ToList();
        var allowed = new HashSet<string>();
        if (urls.Count > 0)
            foreach (var i in await db.ArticleImages.AsNoTracking()
                         .Where(i => i.Status == MediaStatus.Ready && ((i.Url != null && urls.Contains(i.Url)) || (i.CardUrl != null && urls.Contains(i.CardUrl))))
                         .Select(i => new { i.Url, i.CardUrl }).ToListAsync(ct))
            {
                if (i.Url is not null) allowed.Add(i.Url);
                if (i.CardUrl is not null) allowed.Add(i.CardUrl);
            }
        var parts = GuideMarkdown.Render(body, allowed);
        var listingIds = parts.Where(p => p.Embed?.Kind == "listing").Select(p => Guid.TryParse(p.Embed!.Value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().ToList();
        var cards = new Dictionary<Guid, ListingCardDto>();
        if (listingIds.Count > 0) foreach (var c in await search.CardsForAsync(listingIds, ct)) cards[c.Id] = c;
        var tree = await locations.GetAsync(ct);
        var blocks = new List<GuideBlockDto>();
        foreach (var part in parts)
        {
            if (part.Html is { } html) blocks.Add(new GuideBlockDto("html", Html: html));
            else if (part.Embed is { Kind: "listing" } listing)
            {
                if (Guid.TryParse(listing.Value, out var id) && cards.TryGetValue(id, out var card)) blocks.Add(new GuideBlockDto("listing", Listing: card));
            }
            else if (part.Embed is { Kind: "area" } area && tree.Find(area.Value) is { } node)
                blocks.Add(new GuideBlockDto("area", Area: PropertySearchService.ToDto(node, tree), Listings: await search.BestInAsync(node.Id, 4, ct)));
        }
        return blocks;
    }
}

/// <summary>Guides in the admin console: write, preview, upload images, publish and unpublish. Every change is audited.</summary>
public sealed class GuideAdminService(IAppDbContext db, PlatformAudit audit, LocationTree locations, PropertySearchService search, IFileStorage storage,
    ICurrentUser user, AppUrls urls, TimeProvider clock)
{
    public const int MaxBody = 50_000;
    public const int MaxTags = 10;
    public const int MaxAreas = 10;
    public const long MaxImageBytes = 15 * 1024 * 1024;

    public async Task<IReadOnlyList<ArticleSummaryDto>> ListAsync(CancellationToken ct) =>
        await db.Articles.AsNoTracking().OrderByDescending(a => a.UpdatedAt ?? a.CreatedAt).Take(500)
            .Select(a => new ArticleSummaryDto(a.Id, a.Title, a.Slug, a.Status, a.Tags, a.PublishedAt, a.UpdatedAt, a.CreatedAt)).ToListAsync(ct);

    public async Task<AdminArticleDto> GetAsync(Guid id, CancellationToken ct) =>
        await ToDtoAsync(await db.Articles.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Guide"), ct);

    public async Task<AdminArticleDto> SaveAsync(Guid? id, SaveArticleRequest r, CancellationToken ct)
    {
        var title = r.Title?.Trim() ?? "";
        if (title.Length is < 3 or > 150) throw BadRequestException.Field("title", "Give the guide a title of 3 to 150 characters.");
        var slug = Slugs.From(string.IsNullOrWhiteSpace(r.Slug) ? title : r.Slug);
        if (slug.Length is < 3 or > 160) throw BadRequestException.Field("slug", "Use 3 to 160 lowercase letters, digits and dashes.");
        if (await db.Articles.AnyAsync(a => a.Slug == slug && a.Id != id, ct)) throw BadRequestException.Field("slug", "Another guide uses this address. Choose another.");
        var summary = r.Summary?.Trim() ?? "";
        if (summary.Length > 300) throw BadRequestException.Field("summary", "Keep the summary to 300 characters.");
        var body = r.Body ?? "";
        if (body.Length > MaxBody) throw BadRequestException.Field("body", $"Keep the guide to {MaxBody:N0} characters.");
        var tags = (r.Tags ?? []).Select(t => Slugs.From(t)).Where(t => t.Length > 0).Distinct().ToList();
        if (tags.Count > MaxTags || tags.Any(t => t.Length > 30)) throw BadRequestException.Field("tags", $"Use up to {MaxTags} tags of up to 30 characters.");
        var tree = await locations.GetAsync(ct);
        var areas = new List<Guid>();
        foreach (var s in (r.AreaSlugs ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
            areas.Add((tree.Find(s) ?? throw BadRequestException.Field("areaSlugs", $"Unknown place \"{s}\".")).Id);
        if (areas.Count > MaxAreas) throw BadRequestException.Field("areaSlugs", $"Link up to {MaxAreas} places.");
        string? coverUrl = null;
        if (r.CoverImageId is { } coverId)
        {
            var cover = await db.ArticleImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == coverId, ct);
            if (cover is not { Status: MediaStatus.Ready }) throw BadRequestException.Field("coverImageId", "Upload the cover image and wait until it's ready.");
            coverUrl = cover.Url;
        }

        Article article;
        object? before = null;
        if (id is null)
        {
            article = new Article { Title = title, Slug = slug, AuthorUserId = user.UserId };
            article.AuthorName = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "";
            db.Articles.Add(article);
        }
        else
        {
            article = await db.Articles.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Guide");
            before = Snapshot(article);
        }
        article.Title = title;
        article.Slug = slug;
        article.Summary = summary;
        article.Body = body;
        article.CoverImageId = r.CoverImageId;
        article.CoverUrl = coverUrl;
        article.Tags = tags;
        article.AreaIds = areas;
        audit.Log(id is null ? "article.create" : "article.update", nameof(Article), article.Id.ToString(), before: before, after: Snapshot(article));
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(article, ct);
    }

    public async Task<AdminArticleDto> PublishAsync(Guid id, bool publish, CancellationToken ct)
    {
        var article = await db.Articles.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Guide");
        if (publish)
        {
            if (string.IsNullOrWhiteSpace(article.Body)) throw BadRequestException.Field("body", "Write the guide before publishing it.");
            if (string.IsNullOrWhiteSpace(article.Summary)) throw BadRequestException.Field("summary", "Add a summary: it shows in search results and the guides list.");
            article.Status = ArticleStatus.Published;
            article.PublishedAt ??= clock.GetUtcNow();
        }
        else article.Status = ArticleStatus.Draft;
        audit.Log(publish ? "article.publish" : "article.unpublish", nameof(Article), id.ToString(), after: new { article.Slug, status = article.Status.ToString() });
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(article, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var article = await db.Articles.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Guide");
        db.Articles.Remove(article);
        audit.Log("article.delete", nameof(Article), id.ToString(), before: Snapshot(article));
        await db.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<GuideBlockDto>> PreviewAsync(PreviewArticleRequest r, CancellationToken ct)
    {
        if ((r.Body?.Length ?? 0) > MaxBody) throw BadRequestException.Field("body", $"Keep the guide to {MaxBody:N0} characters.");
        return GuideService.BlocksAsync(db, locations, search, r.Body ?? "", ct);
    }

    public async Task<ArticleImageDto> UploadImageAsync(Upload file, CancellationToken ct)
    {
        if (file.Length == 0) throw BadRequestException.Field("file", "That file is empty.");
        if (file.Length > MaxImageBytes) throw BadRequestException.Field("file", "Images can be up to 15 MB.");
        var head = new byte[12];
        var read = await file.Content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        var ext = ListingMediaService.Sniff(head.AsSpan(0, read)) ?? throw BadRequestException.Field("file", "Upload a JPEG, PNG or WebP image.");
        var image = new ArticleImage { FileName = Path.GetFileName(file.FileName), OriginalKey = "", UploadedBy = user.UserId };
        image.OriginalKey = $"guides/{image.Id:N}-original.{ext}";
        using (var content = new MemoryStream())
        {
            content.Write(head, 0, read);
            await file.Content.CopyToAsync(content, ct);
            content.Position = 0;
            await storage.SaveAsync(image.OriginalKey, content, ListingMediaService.ContentTypeFor(ext), ct);
        }
        db.ArticleImages.Add(image);
        audit.Log("article.image_upload", nameof(ArticleImage), image.Id.ToString(), after: new { image.FileName });
        await db.SaveChangesAsync(ct);
        return ToDto(image);
    }

    public async Task<ArticleImageDto> ImageAsync(Guid id, CancellationToken ct) =>
        ToDto(await db.ArticleImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Image"));

    private static ArticleImageDto ToDto(ArticleImage i) => new(i.Id, i.Status, i.Url, i.CardUrl, i.Width, i.Height, i.Error);

    private static object Snapshot(Article a) => new
    {
        a.Title, a.Slug, a.Summary, bodyLength = a.Body.Length, a.CoverImageId, tags = a.Tags.ToList(), areaIds = a.AreaIds.ToList(), status = a.Status.ToString(),
    };

    private async Task<AdminArticleDto> ToDtoAsync(Article a, CancellationToken ct)
    {
        var tree = await locations.GetAsync(ct);
        return new AdminArticleDto(a.Id, a.Title, a.Slug, a.Status, a.Tags, a.PublishedAt, a.UpdatedAt, a.CreatedAt, a.Summary, a.Body, a.CoverImageId,
            a.CoverUrl, a.AreaIds.Select(tree.Find).Where(n => n is not null).Select(n => n!.Slug).ToList(), a.AuthorName,
            $"{urls.Web(Saas.Application.Billing.Products.Property)}/guides/{a.Slug}");
    }
}
