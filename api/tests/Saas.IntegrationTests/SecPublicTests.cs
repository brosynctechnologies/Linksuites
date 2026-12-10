using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Saas.IntegrationTests;

/// <summary>
/// Security pass (sec-auth): public order pages are found by an unguessable token, anonymous public reads are limited per IP (the web apps'
/// own server renders exempt by a shared secret), and X-Forwarded-For is believed only from the proxy networks.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SecPublicTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RenderKey = "render-secret-for-tests";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {r.RequestMessage?.Method} {r.RequestMessage?.RequestUri} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private async Task<(string Slug, JsonElement Placed)> PlaceOrderAsync(string name)
    {
        var (seller, auth) = await api.SignupAsync(name);
        var slug = auth.GetProperty("tenant").GetProperty("slug").GetString()!;
        var product = await Json(await seller.PostAsJsonAsync("/api/products", new { name = "Rice", priceMinor = 1_000 }, Ct));
        var placed = await Json(await api.CreateClient().PostAsJsonAsync($"/api/public/stores/{slug}/orders", new
        {
            items = new[] { new { productId = product.GetProperty("id").GetGuid(), quantity = 1 } }, fulfilment = "Pickup", customerName = "Bola", phone = "0803 000 0000",
        }, Ct));
        return (slug, placed);
    }

    /// <summary>The 6-character code is guessable, so the public page, pay and verify routes answer 404 for it; the link token works.</summary>
    [Fact]
    public async Task Public_order_page_needs_the_link_token()
    {
        var (_, placed) = await PlaceOrderAsync("SecOrder");
        var code = placed.GetProperty("code").GetString()!;
        var token = placed.GetProperty("token").GetString()!;
        Assert.Equal(32, token.Length);
        Assert.EndsWith($"/o/{token}", placed.GetProperty("orderUrl").GetString());
        Assert.Contains($"/o/{token}", Uri.UnescapeDataString(placed.GetProperty("whatsappUrl").GetString()!));
        Assert.DoesNotContain($"/o/{code}", Uri.UnescapeDataString(placed.GetProperty("whatsappUrl").GetString()!));

        var anon = api.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/api/public/orders/{code}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/api/public/orders/{code.ToLowerInvariant()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.PostAsJsonAsync($"/api/public/orders/{code}/pay", new { email = "a@example.com" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.PostAsJsonAsync($"/api/public/orders/{code}/verify", new { reference = "ol_x" }, Ct)).StatusCode);

        var page = await Json(await anon.GetAsync($"/api/public/orders/{token}", Ct));
        Assert.Equal(code, page.GetProperty("code").GetString());
        Assert.Equal(token, page.GetProperty("token").GetString());
        Assert.Equal(code, (await Json(await anon.GetAsync($"/api/public/orders/{token.ToUpperInvariant()}", Ct))).GetProperty("code").GetString());
    }

    /// <summary>The order page is limited per IP; the web app's own server render (with the shared secret) is not.</summary>
    [Fact]
    public async Task Public_order_page_is_limited_per_ip_except_internal_renders()
    {
        var (_, placed) = await PlaceOrderAsync("SecOrderLimit");
        var token = placed.GetProperty("token").GetString()!;
        await using var limited = api.WithWebHostBuilder(b => b.UseSetting("RateLimits:PublicOrdersPerMinute", "3").UseSetting("InternalRender:Key", RenderKey));
        var client = limited.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/public/orders/{token}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/public/orders/{token}", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(client, $"/api/public/orders/{token}", "wrong-secret")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, $"/api/public/orders/{token}", RenderKey)).StatusCode);
    }

    /// <summary>
    /// Anonymous public reads (stores, listings, catalogue, availability, school pages) share a per-IP limit; signed-in requests and the web
    /// apps' renders with the right secret are not limited, and with no secret configured the header exempts nothing.
    /// </summary>
    [Fact]
    public async Task Anonymous_public_reads_are_limited_per_ip()
    {
        var (slug, _) = await PlaceOrderAsync("SecReads");
        await using var limited = api.WithWebHostBuilder(b => b.UseSetting("RateLimits:PublicReadsPerMinute", "4").UseSetting("InternalRender:Key", RenderKey));
        var client = limited.CreateClient();
        var paths = new[] { $"/api/public/stores/{slug}", "/api/listings", "/api/catalog/categories", $"/api/public/stores/{slug}" };
        foreach (var path in paths) Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/public/stores/{slug}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/school/anything/public", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(client, $"/api/public/stores/{slug}", "wrong-secret")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, $"/api/public/stores/{slug}", RenderKey)).StatusCode);
        // Not a public read: untouched by this limit.
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.GetAsync("/health", Ct)).StatusCode);

        // With no secret configured, nothing is exempt (an empty header doesn't match an empty key).
        await using var noKey = api.WithWebHostBuilder(b => b.UseSetting("RateLimits:PublicReadsPerMinute", "1").UseSetting("InternalRender:Key", ""));
        var bare = noKey.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await bare.GetAsync($"/api/public/stores/{slug}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(bare, $"/api/public/stores/{slug}", "")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(bare, $"/api/public/stores/{slug}", RenderKey)).StatusCode);
    }

    /// <summary>X-Forwarded-For is believed only from loopback and the Docker bridge networks, not from anyone.</summary>
    [Fact]
    public void Forwarded_headers_are_believed_only_from_the_proxy_networks()
    {
        var options = api.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.NotEmpty(options.KnownIPNetworks);
        Assert.Contains(options.KnownIPNetworks, n => n.Contains(IPAddress.Parse("172.18.0.5")));
        Assert.Contains(options.KnownIPNetworks, n => n.Contains(IPAddress.Loopback));
        Assert.DoesNotContain(options.KnownIPNetworks, n => n.Contains(IPAddress.Parse("203.0.113.9")));
        Assert.DoesNotContain(options.KnownIPNetworks, n => n.Contains(IPAddress.Parse("10.1.2.3")));
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string path, string secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("X-Internal-Render", secret);
        return client.SendAsync(request, Ct);
    }
}
