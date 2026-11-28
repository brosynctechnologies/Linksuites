using System.Net;
using Saas.Api.Infrastructure;
using Saas.Application.Platform;

namespace Saas.Api.Endpoints;

/// <summary>Admin console (Wave 4, 4e.3 and 4e.4): email campaigns with their public unsubscribe link, and the report builder.</summary>
public static class GrowthEndpoints
{
    public static void MapGrowthEndpoints(this IEndpointRouteBuilder app)
    {
        var platform = app.MapGroup("/api/platform").WithTags("Platform").RequireAuthorization(Policies.PlatformSession, Policies.PlatformAdmin)
            .RequireRateLimiting(RateLimits.Admin);

        // Announcements to the people who run businesses: a super admin only.
        var campaigns = platform.MapGroup("/campaigns").RequireAuthorization(Policies.PlatformSuper);
        campaigns.MapGet("/", (PlatformCampaignService s, CancellationToken ct) => s.ListAsync(ct));
        campaigns.MapPost("/", (SaveCampaignRequest r, PlatformCampaignService s, CancellationToken ct) => s.CreateAsync(r, ct));
        campaigns.MapPost("/audience", (CampaignAudienceRequest r, PlatformCampaignService s, CancellationToken ct) => s.CountAsync(r, ct));
        campaigns.MapGet("/{id:guid}", (Guid id, PlatformCampaignService s, CancellationToken ct) => s.GetAsync(id, ct));
        campaigns.MapPut("/{id:guid}", (Guid id, SaveCampaignRequest r, PlatformCampaignService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));
        campaigns.MapPost("/{id:guid}/test", async (Guid id, PlatformCampaignService s, CancellationToken ct) =>
        {
            await s.TestAsync(id, ct);
            return Results.NoContent();
        });
        campaigns.MapPost("/{id:guid}/send", (Guid id, SendCampaignRequest? r, PlatformCampaignService s, CancellationToken ct) => s.SendAsync(id, r, ct));
        campaigns.MapPost("/{id:guid}/cancel", (Guid id, PlatformCampaignService s, CancellationToken ct) => s.CancelAsync(id, ct));

        // The report builder: Finance (and super admins). Definitions go in the body; measures come from the fixed set only.
        var reports = platform.MapGroup("/reports").RequireAuthorization(Policies.PlatformFinance);
        reports.MapGet("/", (PlatformReportService s, CancellationToken ct) => s.HomeAsync(ct));
        reports.MapPost("/", (SaveReportRequest r, PlatformReportService s, CancellationToken ct) => s.SaveAsync(r, ct));
        reports.MapDelete("/{id:guid}", async (Guid id, PlatformReportService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        reports.MapPost("/run", (ReportDefinition r, PlatformReportService s, CancellationToken ct) => s.RunAsync(r, ct));
        reports.MapPost("/run.csv", async (ReportDefinition r, PlatformReportService s, CancellationToken ct) =>
            Results.File(System.Text.Encoding.UTF8.GetBytes(await s.CsvAsync(r, ct)), "text/csv", "report.csv"));

        // The link in every campaign email: no sign-in, the signed token names the person. GET (the link) only answers a confirmation page
        // with an Unsubscribe button, because mail scanners open links on their own; nothing changes until that button is pressed. POST opts
        // out: the button (form field confirm=page, answered with a page) and the mail client's RFC 8058 one-click unsubscribe
        // (List-Unsubscribe-Post, answered 204).
        var unsubscribe = app.MapGroup("/api/email/unsubscribe").WithTags("Email").RequireRateLimiting(RateLimits.PublicWrite);
        unsubscribe.MapGet("/", async (string? token, UnsubscribeService s, CancellationToken ct) =>
            await s.IsValidAsync(token, ct)
                ? Html(Page("Unsubscribe from announcements?", "You'll stop getting LinkSuite announcement emails. Emails about your account, " +
                    "sign-in, payments and your business still come as usual.",
                    $"<form method=\"post\" action=\"?token={WebUtility.HtmlEncode(Uri.EscapeDataString(token!.Trim()))}\">" +
                    "<input type=\"hidden\" name=\"confirm\" value=\"page\">" +
                    "<button type=\"submit\" style=\"font:inherit;padding:.6rem 1.2rem;border:0;border-radius:.4rem;background:#111827;color:#fff;cursor:pointer\">" +
                    "Unsubscribe</button></form>"))
                : Invalid());
        unsubscribe.MapPost("/", async (string? token, HttpRequest request, UnsubscribeService s, CancellationToken ct) =>
        {
            var fromPage = request.HasFormContentType && (await request.ReadFormAsync(ct))["confirm"] == "page";
            var done = await s.UnsubscribeAsync(token, ct);
            if (!fromPage) return done ? Results.NoContent() : Results.BadRequest();
            return done
                ? Html(Page("You're unsubscribed", "You won't get LinkSuite announcement emails any more. Emails about your account, " +
                    "sign-in, payments and your business still come as usual."))
                : Invalid();
        });
    }

    private static IResult Html(string page, int status = 200) => Results.Content(page, "text/html; charset=utf-8", statusCode: status);

    private static IResult Invalid() =>
        Html(Page("This link doesn't work", "This unsubscribe link isn't valid. Use the link from the email exactly as it came."), 400);

    private static string Page(string title, string text, string extra = "") =>
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        "<meta name=\"robots\" content=\"noindex\">" +
        $"<title>{title}</title></head><body style=\"font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem;line-height:1.5\">" +
        $"<h1 style=\"font-size:1.4rem\">{title}</h1><p>{text}</p>{extra}</body></html>";
}
