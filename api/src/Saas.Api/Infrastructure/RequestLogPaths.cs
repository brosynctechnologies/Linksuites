using Microsoft.AspNetCore.Diagnostics;
using Serilog.AspNetCore;
using Serilog.Events;

namespace Saas.Api.Infrastructure;

/// <summary>
/// The path the request log records: the matched route's pattern (<c>/api/public/invoices/{token}</c>), never the raw path, so tokens and
/// signed links in URLs (public invoice links, signed file links, invite tokens) don't end up in the logs. Requests no route matched
/// (static files, 404s) keep their path without the query string.
/// </summary>
public static class RequestLogPaths
{
    public static string For(HttpContext http)
    {
        // The exception handler clears the endpoint before it runs; its feature keeps the one that failed.
        var endpoint = http.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? http.GetEndpoint();
        return (endpoint as RouteEndpoint)?.RoutePattern.RawText is { } raw ? "/" + raw.TrimStart('/') : http.Request.Path.Value ?? "/";
    }

    public static void Configure(RequestLoggingOptions options)
    {
        options.IncludeQueryInRequestPath = false;
        options.GetMessageTemplateProperties = (http, _, elapsedMs, statusCode) =>
        [
            new LogEventProperty("RequestMethod", new ScalarValue(http.Request.Method)),
            new LogEventProperty("RequestPath", new ScalarValue(For(http))),
            new LogEventProperty("StatusCode", new ScalarValue(statusCode)),
            new LogEventProperty("Elapsed", new ScalarValue(elapsedMs)),
        ];
    }
}
