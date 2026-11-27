using Saas.Application.Property;
using Saas.Domain.Property;

namespace Saas.UnitTests;

public sealed class TourLinksTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?feature=share&v=dQw4w9WgXcQ&t=30")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abc")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("http://youtu.be/dQw4w9WgXcQ")]
    public void YouTube_links_become_the_privacy_enhanced_player(string url)
    {
        var link = TourLinks.Parse(url);
        Assert.Equal(EmbedProvider.YouTube, link.Provider);
        Assert.Equal("dQw4w9WgXcQ", link.Id);
        Assert.Equal("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", TourLinks.EmbedUrl(link.Provider!.Value, link.Id!));
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", link.CanonicalUrl);
    }

    [Theory]
    [InlineData("https://vimeo.com/76979871", "76979871", "https://player.vimeo.com/video/76979871?dnt=1")]
    [InlineData("https://player.vimeo.com/video/76979871", "76979871", "https://player.vimeo.com/video/76979871?dnt=1")]
    [InlineData("https://vimeo.com/76979871/ab12cd34ef", "76979871:ab12cd34ef", "https://player.vimeo.com/video/76979871?dnt=1&h=ab12cd34ef")]
    [InlineData("https://player.vimeo.com/video/76979871?h=ab12cd34ef&badge=0", "76979871:ab12cd34ef", "https://player.vimeo.com/video/76979871?dnt=1&h=ab12cd34ef")]
    public void Vimeo_links_keep_the_unlisted_hash(string url, string id, string embed)
    {
        var link = TourLinks.Parse(url);
        Assert.Equal(EmbedProvider.Vimeo, link.Provider);
        Assert.Equal(id, link.Id);
        Assert.Equal(embed, TourLinks.EmbedUrl(EmbedProvider.Vimeo, link.Id!));
    }

    [Theory]
    [InlineData("https://my.matterport.com/show/?m=SxQL3iGyoDo")]
    [InlineData("https://my.matterport.com/show?m=SxQL3iGyoDo&play=1&qs=1")]
    [InlineData("https://matterport.com/discover/space/SxQL3iGyoDo")]
    public void Matterport_links_become_the_showcase(string url)
    {
        var link = TourLinks.Parse(url);
        Assert.Equal(EmbedProvider.Matterport, link.Provider);
        Assert.Equal("SxQL3iGyoDo", link.Id);
        Assert.Equal("https://my.matterport.com/show/?m=SxQL3iGyoDo", TourLinks.EmbedUrl(EmbedProvider.Matterport, "SxQL3iGyoDo"));
        Assert.Equal("https://my.matterport.com/show/?m=SxQL3iGyoDo", link.CanonicalUrl);
    }

    [Theory]
    [InlineData("https://www.youtube.com/channel/UC123")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://youtu.be/")]
    [InlineData("https://vimeo.com/channels/staffpicks")]
    [InlineData("https://my.matterport.com/show/?m=../../x")]
    [InlineData("https://my.matterport.com/")]
    public void Known_hosts_without_a_video_are_errors(string url)
    {
        var link = TourLinks.Parse(url);
        Assert.Null(link.Provider);
        Assert.NotNull(link.Error);
    }

    [Theory]
    [InlineData("https://kuula.co/share/collection/7abc")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil.example/?u=https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://user:pw@youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://youtu.be:8443/dQw4w9WgXcQ")]
    public void Other_hosts_are_never_embedded(string url)
    {
        var link = TourLinks.Parse(url);
        Assert.Null(link.Provider);
        Assert.Null(link.Error);
    }

    [Fact]
    public void Stored_ids_are_checked_again_before_an_embed_url_is_built() =>
        Assert.Null(TourLinks.EmbedUrl(EmbedProvider.YouTube, "\"><script>"));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ%0A")]
    [InlineData("https://my.matterport.com/show/?m=SxQL3iGyoDo%0A")]
    [InlineData("https://player.vimeo.com/video/76979871?h=ab12cd34ef%0A")]
    public void A_trailing_newline_is_not_part_of_a_valid_id(string url)
    {
        var link = TourLinks.Parse(url);
        Assert.False(link.Id is not null && link.Id.Contains('\n'), $"id {link.Id} kept the newline");
    }

    [Theory]
    [InlineData(EmbedProvider.YouTube, "dQw4w9WgXcQ\n")]
    [InlineData(EmbedProvider.Vimeo, "76979871\n")]
    [InlineData(EmbedProvider.Vimeo, "76979871:ab12cd34ef\n")]
    [InlineData(EmbedProvider.Matterport, "SxQL3iGyoDo\n")]
    public void Stored_ids_with_a_trailing_newline_get_no_embed(EmbedProvider provider, string id)
    {
        Assert.Null(TourLinks.EmbedUrl(provider, id));
        Assert.Null(TourLinks.WatchUrl(provider, id));
    }
}
