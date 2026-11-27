using Saas.Api.Infrastructure;
using Saas.Application.Auth;
using Saas.Application.Sms;
using Saas.Infrastructure.Auth;

namespace Saas.Api.Endpoints;

/// <summary>
/// Paid SMS (Wave 4): a business's SMS page in each app that sends texts (shared routes, like billing), the "SMS me the code" sign-in
/// fallback, and the admin console's SMS page.
/// </summary>
public static class SmsEndpoints
{
    public static void MapSmsEndpoints(this IEndpointRouteBuilder app)
    {
        // Owners and admins see and switch the texts; only the owner buys credit (billing), as with plans.
        var sms = app.MapGroup("/api/sms").WithTags("SMS").RequireAuthorization(Policies.Admin);
        sms.MapGet("/", (SmsService s, CancellationToken ct) => s.GetAsync(ct));
        sms.MapPut("/settings", (SaveSmsSettingsRequest r, SmsService s, CancellationToken ct) => s.SaveSettingsAsync(r, ct));
        sms.MapGet("/messages", (int? page, SmsService s, CancellationToken ct) => s.MessagesAsync(page ?? 1, ct));
        sms.MapPost("/purchases", (BuySmsCreditRequest r, SmsService s, CancellationToken ct) => s.BuyAsync(r, ct))
            .RequireAuthorization(Policies.Owner);
        // The return page's check (?reference=), per signed-in user like the billing return check.
        sms.MapPost("/purchases/verify", (VerifySmsPurchaseRequest r, SmsService s, CancellationToken ct) => s.VerifyAsync(r, ct))
            .RequireRateLimiting(RateLimits.Admin);

        // "SMS me the code": the sign-in code to the account's confirmed phone, when the email didn't come. Always 204 at once: the lookup
        // and the text happen in the background, so neither the answer nor its timing says whether an account or a phone exists. Shares
        // the per-IP code limit with the emailed code, plus a per-account hourly limit.
        app.MapPost("/api/auth/otp/sms", (OtpRequest r, AuthService s) =>
        {
            s.RequestOtpBySms(r);
            return Results.NoContent();
        }).Validate<OtpRequest>().RequireRateLimiting(RateLimits.Otp).WithTags("Auth");

        var platform = app.MapGroup("/api/platform/sms").WithTags("Platform")
            .RequireAuthorization(Policies.PlatformSession, Policies.PlatformAdmin, Policies.PlatformFinance).RequireRateLimiting(RateLimits.Admin);
        platform.MapGet("/", (SmsAdminService s, CancellationToken ct) => s.GetAsync(ct));
        platform.MapGet("/businesses", (string? q, int? page, SmsAdminService s, CancellationToken ct) => s.BusinessesAsync(q, page ?? 1, ct));
        platform.MapGet("/businesses/{id:guid}/ledger", (Guid id, SmsAdminService s, CancellationToken ct) => s.LedgerAsync(id, ct));
        platform.MapPost("/businesses/{id:guid}/adjust", (Guid id, SmsAdjustRequest r, SmsAdminService s, CancellationToken ct) => s.AdjustAsync(id, r, ct));
    }
}
