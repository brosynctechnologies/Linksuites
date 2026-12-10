using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Saas.IntegrationTests;

/// <summary>
/// The public sitemap lists (store slugs, booking page slugs) are rate limited per IP with the public read policy and cached for a short
/// while, so a crawler (or anyone) paging through them can't keep the database busy.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class PublicListCacheTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/public/stores")]
    [InlineData("/api/public/book")]
    public void Public_lists_use_the_public_read_rate_limit(string route)
    {
        _ = api.CreateClient();
        var endpoint = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == route && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
        Assert.Equal("preview", endpoint.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName);
    }

    [Fact]
    public async Task The_store_list_is_served_from_a_short_cache()
    {
        var anon = api.CreateClient();
        const string url = "/api/public/stores?page=1&pageSize=499";
        var first = await anon.GetStringAsync(url, Ct);

        var (seller, _) = await api.SignupAsync("CachedList");
        (await seller.PostAsJsonAsync("/api/products", new { name = "Zobo", priceMinor = 50_000, inStock = true, isActive = true }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(first, await anon.GetStringAsync(url, Ct));
    }

    [Fact]
    public async Task The_booking_page_list_is_served_from_a_short_cache()
    {
        var anon = api.CreateClient();
        const string url = "/api/public/book?page=1&pageSize=499";
        var first = await anon.GetStringAsync(url, Ct);

        (await api.SignUpAsync(api.CreateClient(), "/api/auth/signup", new
        {
            fullName = "Cached Owner", email = $"cached-book-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
            country = "NG", product = "bookings", businessName = "Cached Salon",
        }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(first, await anon.GetStringAsync(url, Ct));
    }
}
