using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Property;
using Saas.Infrastructure.Property;
using static Saas.IntegrationTests.PropertyKit;

namespace Saas.IntegrationTests;

/// <summary>Wave 4 (4d): guides written in the admin console, rendered safely, with listing and area embeds, public once published.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PropertyGuideTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    private async Task<JsonElement> SaveAsync(HttpClient admin, object body, Guid? id = null)
    {
        var response = id is null ? await admin.PostAsJsonAsync("/api/admin/property/articles", body, Ct) : await admin.PutAsJsonAsync($"/api/admin/property/articles/{id}", body, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    private async Task<JsonElement> ImageAsync(HttpClient admin)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(PropertyMediaTests.Photo(5, 1600, 900)), "file", "cover.png" } };
        var response = await admin.PostAsync("/api/admin/property/article-images", form, Ct);
        response.EnsureSuccessStatusCode();
        var id = (await Json(response)).GetProperty("id").GetGuid();
        using (var scope = api.Services.CreateScope())
        {
            var processor = ActivatorUtilities.CreateInstance<PhotoProcessor>(scope.ServiceProvider);
            while (await processor.ProcessNextAsync(Ct)) { }
        }
        return await Json(await admin.GetAsync($"/api/admin/property/article-images/{id}", Ct));
    }

    private static string Unique(string s) => $"{s} {Guid.NewGuid().ToString("N")[..6]}";

    [Fact]
    public async Task A_guide_is_public_once_published_and_renders_safely_with_its_embeds()
    {
        var admin = await kit.AdminAsync();
        var image = await ImageAsync(admin);
        Assert.Equal("Ready", image.GetProperty("status").GetString());
        var agency = await kit.AgencyAsync("Guide Agency", verified: true);
        var listing = await kit.LiveListingAsync(agency.Client, await kit.ListingBodyAsync(title: "Embedded flat in Lekki"));
        var title = Unique("Renting in Lekki");
        var body = string.Join('\n',
            "## What rent costs",
            "Rents are paid **yearly**, see [the search](/rent/lekki-lagos) or [the agency](https://agency.example.com).",
            "<script>alert('x')</script>",
            "[bad](javascript:alert(1)) and <img src=x onerror=alert(1)>",
            $"![A street in Lekki]({image.GetProperty("url").GetString()})",
            "![Tracking pixel](https://evil.example.com/pixel.png)",
            "",
            "- Agency fee",
            "- Caution deposit",
            $"[[listing:{listing}]]",
            $"[[listing:{Guid.NewGuid()}]]",
            "[[area:lekki-lagos]]",
            "> Never pay before you inspect.");

        var saved = await SaveAsync(admin, new
        {
            title, summary = "What renting in Lekki costs, and what to check.", body, coverImageId = image.GetProperty("id").GetGuid(),
            tags = new[] { "Renting Tips", "lekki" }, areaSlugs = new[] { "lekki-lagos" },
        });
        Assert.Equal("Draft", saved.GetProperty("status").GetString());
        Assert.Equal(["renting-tips", "lekki"], saved.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        var slug = saved.GetProperty("slug").GetString()!;
        var id = saved.GetProperty("id").GetGuid();
        var visitor = api.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/guides/{slug}", Ct)).StatusCode);

        (await admin.PostAsync($"/api/admin/property/articles/{id}/publish", null, Ct)).EnsureSuccessStatusCode();
        var guide = await Json(await visitor.GetAsync($"/api/guides/{slug}", Ct));
        Assert.Equal(title, guide.GetProperty("title").GetString());
        Assert.Equal(image.GetProperty("url").GetString(), guide.GetProperty("coverUrl").GetString());
        Assert.Equal("lekki-lagos", guide.GetProperty("areas")[0].GetProperty("slug").GetString());
        var blocks = guide.GetProperty("blocks").EnumerateArray().ToList();
        Assert.Equal(["html", "listing", "area", "html"], blocks.Select(b => b.GetProperty("type").GetString()));
        var html = blocks[0].GetProperty("html").GetString()!;
        Assert.Contains("<h2>What rent costs</h2>", html);
        Assert.Contains("<strong>yearly</strong>", html);
        Assert.Contains("<a href=\"/rent/lekki-lagos\">the search</a>", html);
        Assert.Contains("<a href=\"https://agency.example.com\" rel=\"noopener\" target=\"_blank\">the agency</a>", html);
        Assert.DoesNotContain("<script", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("href=\"javascript", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains($"<img src=\"{image.GetProperty("url").GetString()}\" alt=\"A street in Lekki\"", html);
        Assert.DoesNotContain("evil.example.com", html);
        Assert.Contains("<ul><li>Agency fee</li><li>Caution deposit</li></ul>", html);
        Assert.Equal(listing, blocks[1].GetProperty("listing").GetProperty("id").GetGuid()); // the unknown listing dropped out
        Assert.Equal("lekki-lagos", blocks[2].GetProperty("area").GetProperty("slug").GetString());
        Assert.True(blocks[2].GetProperty("listings").GetArrayLength() > 0);
        Assert.Contains("<blockquote>", blocks[3].GetProperty("html").GetString());

        var list = await Json(await visitor.GetAsync("/api/guides?tag=renting-tips&pageSize=48", Ct));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), g => g.GetProperty("slug").GetString() == slug);
        Assert.Contains((await Json(await visitor.GetAsync("/api/guides?area=lagos&pageSize=48", Ct))).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("slug").GetString() == slug); // a guide about Lekki is listed on Lagos too
        Assert.DoesNotContain((await Json(await visitor.GetAsync("/api/guides?area=abuja&pageSize=48", Ct))).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("slug").GetString() == slug);

        (await admin.PostAsync($"/api/admin/property/articles/{id}/unpublish", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/guides/{slug}", Ct)).StatusCode);
        var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityId == id.ToString()).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["article.create", "article.publish", "article.unpublish"], audit.Order());
    }

    [Fact]
    public async Task Guides_are_checked_and_slugs_are_unique()
    {
        var admin = await kit.AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/articles", new { title = "Hi" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/articles",
            new { title = "A guide to nowhere", areaSlugs = new[] { "atlantis" } }, Ct)).StatusCode);
        var slug = $"moving-checklist-{Guid.NewGuid():N}"[..30];
        var first = await SaveAsync(admin, new { title = "Moving checklist", slug });
        Assert.Equal(slug, first.GetProperty("slug").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/articles", new { title = "Another checklist", slug }, Ct)).StatusCode);
        // Publishing needs a body and a summary.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/admin/property/articles/{first.GetProperty("id").GetGuid()}/publish", null, Ct)).StatusCode);

        var id = first.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/property/articles/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/property/articles/{id}", Ct)).StatusCode);
        var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityId == id.ToString()).Select(a => a.Action).ToListAsync(Ct));
        Assert.Contains("article.delete", audit);
    }

    [Fact]
    public async Task The_preview_renders_like_the_public_page()
    {
        var admin = await kit.AdminAsync();
        var blocks = await Json(await admin.PostAsJsonAsync("/api/admin/property/articles/preview",
            new { body = "# Title\n_Quick_ tips with `code`\n1. One\n2. Two\n[[area:yaba-lagos]]" }, Ct));
        Assert.Equal("<h2>Title</h2><p><em>Quick</em> tips with <code>code</code></p><ol><li>One</li><li>Two</li></ol>", blocks[0].GetProperty("html").GetString());
        Assert.Equal("area", blocks[1].GetProperty("type").GetString());
    }

    [Fact]
    public void The_markdown_never_lets_html_through()
    {
        var parts = GuideMarkdown.Render("<b onclick=\"x\">hi</b> [x](https://a.example.com/\"onmouseover=\"y) **<i>**", new HashSet<string>());
        var html = Assert.Single(parts).Html!;
        Assert.DoesNotContain("<b ", html);
        Assert.DoesNotContain("<i>", html);
        Assert.DoesNotContain("\"onmouseover", html);
        foreach (var offsite in new[] { "[x](//evil.example.com)", "[x](/\\evil.example.com)", "[x](http://evil.example.com)" })
            Assert.DoesNotContain("<a ", Assert.Single(GuideMarkdown.Render(offsite, new HashSet<string>())).Html);
    }
}
