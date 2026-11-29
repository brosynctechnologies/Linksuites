using System.Text.RegularExpressions;
using Saas.Application.Property;

namespace Saas.UnitTests;

/// <summary>The guides' markdown renderer: whatever an author types, the HTML has no attribute but the renderer's own.</summary>
public sealed partial class GuideMarkdownTests
{
    [GeneratedRegex("href=\"([^\"]*)\"")]
    private static partial Regex Href();

    // Every tag's attributes: only href, rel, target, src, alt and loading, each as name="value".
    [GeneratedRegex("<[a-z0-9]+((?:\\s+[a-z]+=\"[^\"]*\")*)\\s*>")]
    private static partial Regex Tag();
    [GeneratedRegex("\\s+([a-z]+)=\"")]
    private static partial Regex AttributeName();

    private static string Html(string markdown) =>
        string.Concat(GuideMarkdown.Render(markdown, new HashSet<string>()).Select(p => p.Html ?? ""));

    private static void AssertSafe(string html)
    {
        // "onclick" may show as text (encoded, inside a path), never as an attribute.
        Assert.DoesNotMatch("<[^>]*[\\s\"']on[a-z]+\\s*=", html);
        Assert.DoesNotContain("\u0001", html, StringComparison.Ordinal);
        foreach (Match m in Href().Matches(html))
        {
            Assert.DoesNotContain("'", m.Groups[1].Value);
            Assert.DoesNotContain("<", m.Groups[1].Value);
            Assert.DoesNotContain(">", m.Groups[1].Value);
        }
        // Each tag is well formed: name="value" pairs only, and only the renderer's attribute names.
        foreach (var tag in Regex.Matches(html, "<[a-z][^>]*>").Select(m => m.Value))
        {
            var match = Tag().Match(tag);
            Assert.True(match.Success && match.Value == tag, $"malformed tag {tag} in {html}");
            foreach (Match a in AttributeName().Matches(match.Groups[1].Value))
                Assert.Contains(a.Groups[1].Value, new[] { "href", "rel", "target", "src", "alt", "loading" });
        }
    }

    [Fact]
    public void A_typed_placeholder_inside_a_link_cannot_put_a_quote_into_an_href()
    {
        var html = Html("[a](/x/onclick=location=&#39;javascript:alert%281%29&#39;//) [b](/\u00010\u0001)");
        AssertSafe(html);
    }

    [Theory]
    [InlineData("[a](/\u00010\u0001)")]
    [InlineData("`x` [b](/\u00010\u0001)")]
    [InlineData("[a](https://ex.com/\u00011\u0001) `\"onclick=\"x` [c](/y)")]
    [InlineData("**\u00010\u0001** [a](/p\") [b](/q')")]
    [InlineData("`a\"b` [l](/\u00010\u0001) \u0002\u0003\u001f text")]
    [InlineData("[x](/a'b) [y](https://a.example.com/'onclick='z)")]
    [InlineData("\u00010\u0001 [z](/\u0001) `\u0001`")]
    public void Control_characters_and_quotes_never_reach_an_attribute(string markdown)
    {
        AssertSafe(Html(markdown));
        Assert.DoesNotContain("\u0002", Html(markdown), StringComparison.Ordinal);
        Assert.DoesNotContain("\u001f", Html(markdown), StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_markdown_still_renders()
    {
        var html = Html("Read **this** and _that_, `code` and [the guide](/guides/x) or [site](https://a.example.com/p?q=1&r=2).");
        Assert.Contains("<strong>this</strong>", html);
        Assert.Contains("<em>that</em>", html);
        Assert.Contains("<code>code</code>", html);
        Assert.Contains("<a href=\"/guides/x\">the guide</a>", html);
        Assert.Contains("<a href=\"https://a.example.com/p?q=1&amp;r=2\" rel=\"noopener\" target=\"_blank\">site</a>", html);
        AssertSafe(html);
    }
}
