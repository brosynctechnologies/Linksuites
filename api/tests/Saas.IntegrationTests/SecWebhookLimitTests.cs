using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Saas.IntegrationTests;

/// <summary>Security review (money): the Paystack webhooks are rate limited and read at most 64 KB, like the OPay callback.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecWebhookLimitTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Webhooks() => new()
    {
        "/api/webhooks/paystack",
        $"/api/webhooks/paystack/invoices/{Guid.NewGuid()}",
        $"/api/webhooks/paystack/bookings/{Guid.NewGuid()}",
    };

    [Theory]
    [MemberData(nameof(Webhooks))]
    public async Task An_oversized_webhook_body_is_refused_before_it_is_read(string path)
    {
        var body = "{\"event\":\"charge.success\",\"pad\":\"" + new string('x', 70 * 1024) + "\"}";
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("x-paystack-signature", "00");
        var response = await api.CreateClient().SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/webhooks/paystack")]
    [InlineData("/api/webhooks/paystack/invoices/{tenantId:guid}")]
    [InlineData("/api/webhooks/paystack/bookings/{tenantId:guid}")]
    public void Each_Paystack_webhook_is_rate_limited(string pattern)
    {
        var endpoint = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == pattern && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);
        Assert.Equal("webhook", endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
    }
}
