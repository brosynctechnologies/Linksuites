using Saas.Api.Infrastructure;
using Saas.Application.Auth;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Invoices;
using Saas.Application.Team;
using Saas.Infrastructure.Auth;
using Saas.Infrastructure.Payments;

namespace Saas.Api.Endpoints;

/// <summary>Shared core used by every product: auth, account, billing, payment webhooks.</summary>
public static class CoreEndpoints
{
    public static void MapCoreEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").WithTags("Auth").RequireRateLimiting(RateLimits.Auth);
        // Final fix pass B: a sign-up answers { confirmationRequired, email } and emails a code; /signup/confirm (code + the same password)
        // issues the session. An address that already has a confirmed account gets the same answer (no session) and an emailed notice.
        auth.MapPost("/signup", async (SignupRequest r, AuthService s, CancellationToken ct) =>
        {
            var outcome = await s.SignupAsync(r, ct);
            return outcome.Session is { } session ? Results.Ok(session) : Results.Ok(outcome.Pending);
        }).Validate<SignupRequest>().RequireTurnstile();
        auth.MapPost("/signup/confirm", (ConfirmSignupRequest r, AuthService s, CancellationToken ct) => s.ConfirmSignupAsync(r, customer: false, ct))
            .Validate<ConfirmSignupRequest>().RequireRateLimiting(RateLimits.Otp);
        auth.MapPost("/login", (LoginRequest r, AuthService s, CancellationToken ct) => s.LoginAsync(r, ct)).Validate<LoginRequest>()
            .RequireTurnstile(TurnstileMode.AfterFailedLogin);
        auth.MapPost("/refresh", (RefreshRequest r, AuthService s, CancellationToken ct) => s.RefreshAsync(r, ct));
        auth.MapPost("/logout", async (RefreshRequest r, AuthService s, CancellationToken ct) =>
        {
            await s.LogoutAsync(r, ct);
            return Results.NoContent();
        });
        // Security pass: only queued (AccountEmailQueue), so the answer takes the same time whether or not the address has an account.
        auth.MapPost("/otp/request", (OtpRequest r, AccountEmailQueue queue) =>
        {
            queue.EnqueueCode(r);
            return Results.NoContent();
        }).Validate<OtpRequest>().RequireRateLimiting(RateLimits.Otp).RequireTurnstile();
        auth.MapPost("/otp/verify", (OtpVerifyRequest r, AuthService s, CancellationToken ct) => s.VerifyOtpAsync(r, ct))
            .Validate<OtpVerifyRequest>().RequireRateLimiting(RateLimits.Otp);

        app.MapGet("/api/me", (ICurrentUser user, AuthService s, CancellationToken ct) => s.MeAsync(user.UserId!.Value, ct))
            .RequireAuthorization().WithTags("Auth");

        app.MapGet("/api/me/businesses", (ICurrentUser user, AuthService s, CancellationToken ct) => s.BusinessesAsync(user.UserId!.Value, ct))
            .RequireAuthorization().WithTags("Auth");
        // Wave 3: the owner starts another business under the same sign-in; answers a session for the new business.
        // A fresh scope: this request's tenant is the current business, and the new one is written under its own tenant context.
        app.MapPost("/api/me/businesses", async (AddBusinessRequest r, ICurrentUser user, ITenantContext tenant, IServiceScopeFactory scopes,
                CancellationToken ct) =>
            {
                var currentId = tenant.TenantId ?? throw new ForbiddenException();
                using var scope = scopes.CreateScope();
                return await scope.ServiceProvider.GetRequiredService<AuthService>().AddBusinessAsync(user.UserId!.Value, currentId, r, ct);
            })
            .Validate<AddBusinessRequest>().RequireAuthorization(Policies.Owner).RequireRateLimiting(RateLimits.Admin).WithTags("Auth");
        var notes = app.MapGroup("/api/me/notifications").WithTags("Notifications").RequireAuthorization();
        notes.MapGet("/", (bool? unread, int? page, InAppNotifications s, CancellationToken ct) => s.ListAsync(unread == true, page ?? 1, ct));
        notes.MapGet("/unread-count", (InAppNotifications s, CancellationToken ct) => s.UnreadCountAsync(ct));
        notes.MapPost("/{id:guid}/read", async (Guid id, InAppNotifications s, CancellationToken ct) =>
        {
            await s.MarkReadAsync(id, ct);
            return Results.NoContent();
        });
        notes.MapPost("/read-all", async (InAppNotifications s, CancellationToken ct) =>
        {
            await s.MarkAllReadAsync(ct);
            return Results.NoContent();
        });

        auth.MapPost("/switch", (SwitchRequest r, ICurrentUser user, AuthService s, CancellationToken ct) => s.SwitchAsync(user.UserId!.Value, r, ct))
            .RequireAuthorization();
        auth.MapPost("/invites/{token}/accept", (string token, AcceptInviteRequest r, AuthService s, CancellationToken ct) =>
            s.AcceptInviteAsync(token, r, ct)).Validate<AcceptInviteRequest>();
        app.MapGet("/api/public/invites/{token}", (string token, AuthService s, CancellationToken ct) => s.GetInviteAsync(token, ct))
            .WithTags("Team");

        var team = app.MapGroup("/api/team").WithTags("Team").RequireAuthorization(Policies.Admin);
        team.MapGet("/", (TeamService s, CancellationToken ct) => s.GetAsync(ct));
        team.MapPost("/invites", (InviteRequest r, TeamService s, CancellationToken ct) => s.InviteAsync(r, ct)).Validate<InviteRequest>();
        team.MapPost("/invites/{id:guid}/resend", (Guid id, TeamService s, CancellationToken ct) => s.ResendAsync(id, ct));
        team.MapDelete("/invites/{id:guid}", async (Guid id, TeamService s, CancellationToken ct) =>
        {
            await s.CancelInviteAsync(id, ct);
            return Results.NoContent();
        });
        team.MapPatch("/members/{id:guid}", (Guid id, ChangeRoleRequest r, TeamService s, CancellationToken ct) => s.ChangeRoleAsync(id, r, ct))
            .Validate<ChangeRoleRequest>();
        team.MapDelete("/members/{id:guid}", async (Guid id, TeamService s, CancellationToken ct) =>
        {
            await s.RemoveAsync(id, ct);
            return Results.NoContent();
        });

        var billing = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization();
        billing.MapGet("/", (BillingService s, CancellationToken ct) => s.GetAsync(ct));
        billing.MapPost("/checkout", (CheckoutRequest r, BillingService s, CancellationToken ct) => s.CheckoutAsync(r, ct))
            .RequireAuthorization(Policies.Owner);
        // The return check every billing page calls on ?ref=: any signed-in member, for their own business's payment only.
        // Rate limited per signed-in user (the per-user policy the admin routes use); the web page sends about 11 in 30 seconds.
        billing.MapPost("/verify", (VerifyPaymentRequest r, BillingService s, CancellationToken ct) => s.VerifyAsync(r, ct))
            .RequireRateLimiting(RateLimits.Admin);
        // Bank transfer for plans while online payment is off: "I've sent the transfer" and its cancel; a platform admin confirms it.
        billing.MapPost("/transfer", (TransferRequest r, BillingService s, CancellationToken ct) => s.ClaimTransferAsync(r, ct))
            .RequireAuthorization(Policies.Owner).RequireRateLimiting(RateLimits.TransferClaim);
        billing.MapDelete("/transfer", async (BillingService s, CancellationToken ct) =>
        {
            await s.CancelTransferAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Owner);

        // Pay as you go (SchoolLink, CareLink): status for any member; buying a period or topping up places is the owner's.
        var payg = billing.MapGroup("/payg");
        payg.MapGet("/", (PaygBillingService s, CancellationToken ct) => s.GetAsync(ct));
        payg.MapPost("/checkout", (PaygPurchaseRequest r, PaygBillingService s, CancellationToken ct) => s.CheckoutAsync(r, ct))
            .RequireAuthorization(Policies.Owner);
        payg.MapPost("/transfer", (PaygPurchaseRequest r, PaygBillingService s, CancellationToken ct) => s.TransferAsync(r, ct))
            .RequireAuthorization(Policies.Owner).RequireRateLimiting(RateLimits.TransferClaim);
        payg.MapPost("/topup/checkout", (PaygPurchaseRequest r, PaygBillingService s, CancellationToken ct) => s.TopUpCheckoutAsync(r, ct))
            .RequireAuthorization(Policies.Owner);
        payg.MapPost("/topup/transfer", (PaygPurchaseRequest r, PaygBillingService s, CancellationToken ct) => s.TopUpTransferAsync(r, ct))
            .RequireAuthorization(Policies.Owner).RequireRateLimiting(RateLimits.TransferClaim);

        // A web app's error page reports the crash here. Anonymous (crashes happen signed out too), so per-IP rate limited, and
        // only for known apps. Browser errors are listed in the admin console but never email anyone.
        app.MapPost("/api/client-errors", async (Saas.Application.Platform.IErrorLog errorLog, HttpContext http) =>
        {
            // Read by hand with a hard size limit: binding would buffer any size of body before this code runs.
            var max = Saas.Application.Platform.ErrorRules.MaxClientReportBytes;
            if (http.Request.ContentLength is not { } length || length > max) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            Saas.Application.Platform.ClientErrorRequest? r;
            try { r = await http.Request.ReadFromJsonAsync<Saas.Application.Platform.ClientErrorRequest>(); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
            if (r is null) return Results.BadRequest();
            var appKey = r.App?.Trim().ToLowerInvariant();
            if (appKey is null || !Saas.Application.Platform.ErrorRules.ClientApps.Contains(appKey) || string.IsNullOrWhiteSpace(r.Message))
                return Results.BadRequest();
            var stack = string.IsNullOrWhiteSpace(r.Stack) ? (r.Digest is { Length: > 0 } d ? $"Server digest {Saas.Application.Platform.ErrorRules.Cap(d, 100)}" : null) : r.Stack;
            var reporter = $"{http.Connection.RemoteIpAddress}|{appKey}";
            await errorLog.RecordAsync($"web:{appKey}", "client", r.Message.Trim(), r.Path, stack, CancellationToken.None, reporter);
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting(RateLimits.ClientError).WithTags("Errors")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(Saas.Application.Platform.ErrorRules.MaxClientReportBytes));

        // OPay's callback for plan payments, course orders (crs_), stays (stay_), boosts (bst_), SMS credit (sms_) and banner ads (ban_). Only the reference is read: the record's
        // own provider is then asked for the status, so the body's status and signature are never trusted. Always 200 (unknown or
        // unreadable bodies are logged), so OPay doesn't retry what can't succeed.
        app.MapPost("/api/webhooks/opay", async (HttpRequest request, ILogger<BillingService> logger, CancellationToken ct) =>
        {
            // An anonymous body is read at most 64 KB; OPay's callbacks are under 2 KB.
            if (await ReadWebhookBodyAsync(request, ct) is not { } body) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var reference = OpayCallbackReference(body);
            if (reference is null)
            {
                logger.LogWarning("Ignored an OPay callback without a readable reference");
                return Results.Ok();
            }
            var services = request.HttpContext.RequestServices;
            if (Saas.Application.Billing.SalesPaymentChecks.IsSale(reference))
                await services.GetRequiredService<Saas.Application.Billing.SalesPaymentChecks>()
                    .CheckAsync(reference, Saas.Application.Billing.SalesPaymentChecks.CallbackCooldown, ct);
            else
                await services.GetRequiredService<BillingService>().ConfirmFromProviderAsync(reference, ct);
            return Results.Ok();
        }).AllowAnonymous().RequireRateLimiting(RateLimits.Webhook).WithTags("Webhooks").ExcludeFromDescription();

        // Paystack's webhooks are anonymous too: rate limited, and read at most 64 KB before the signature is checked.
        app.MapPost("/api/webhooks/paystack", async (HttpRequest request, PaystackGateway paystack, BillingService billingService,
            ILogger<PaystackGateway> logger, CancellationToken ct) =>
        {
            if (await ReadWebhookBodyAsync(request, ct) is not { } body) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!paystack.IsValidSignature(body, request.Headers["x-paystack-signature"]))
            {
                logger.LogWarning("Rejected Paystack webhook with an invalid signature");
                return Results.Unauthorized();
            }
            // Automatic payouts: Paystack reports each transfer's outcome on the same webhook.
            if (PaystackClient.ParseTransferEvent(body) is { } transfer)
            {
                await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Payouts.PayoutAdminService>().ApplyTransferEventAsync(transfer, ct);
                return Results.Ok();
            }
            if (PaystackClient.ParseChargeSuccess(body) is { } charge)
            {
                // Course purchases (crs_...) and plan subscriptions both arrive on the platform account.
                if (charge.Reference.StartsWith("crs_", StringComparison.Ordinal))
                    await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Courses.CourseCore>()
                        .ConfirmOrderAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
                else if (charge.Reference.StartsWith("bst_", StringComparison.Ordinal))
                    await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Property.BoostService>()
                        .ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
                else if (charge.Reference.StartsWith("ban_", StringComparison.Ordinal))
                    await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Property.BannerService>()
                        .ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
                else if (charge.Reference.StartsWith("sms_", StringComparison.Ordinal))
                    await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Sms.SmsService>()
                        .ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
                else if (charge.Reference.StartsWith("stay_", StringComparison.Ordinal))
                    await request.HttpContext.RequestServices.GetRequiredService<Saas.Application.Property.StayService>()
                        .ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
                else
                    await billingService.ConfirmPaymentAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
            }
            return Results.Ok();
        }).RequireRateLimiting(RateLimits.Webhook).WithTags("Webhooks").ExcludeFromDescription();

        // Each invoices business points its own Paystack webhook here; it is signed with that business's key.
        app.MapPost("/api/webhooks/paystack/invoices/{tenantId:guid}", async (Guid tenantId, HttpRequest request,
            PublicDocumentsService documents, CancellationToken ct) =>
        {
            if (await ReadWebhookBodyAsync(request, ct) is not { } body) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var ok = await documents.HandleWebhookAsync(tenantId, body, request.Headers["x-paystack-signature"],
                PaystackClient.IsValidSignature, PaystackClient.ParseChargeSuccess, ct);
            return ok ? Results.Ok() : Results.Unauthorized();
        }).RequireRateLimiting(RateLimits.Webhook).WithTags("Webhooks").ExcludeFromDescription();
    }

    /// <summary>The largest OPay callback body read (64 KB); bigger ones are answered 413 without asking OPay.</summary>
    public const int OpayCallbackMaxChars = 64 * 1024;

    /// <summary>The largest webhook body read (64 KB, as characters); Paystack's and OPay's are a few KB.</summary>
    public const int WebhookMaxChars = OpayCallbackMaxChars;

    /// <summary>
    /// An anonymous webhook's body, read at most <see cref="WebhookMaxChars"/> characters (a declared length over it is refused before
    /// reading); null when it is bigger, for a 413.
    /// </summary>
    public static async Task<string?> ReadWebhookBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > WebhookMaxChars) return null;
        using var reader = new StreamReader(request.Body);
        var buffer = new char[WebhookMaxChars + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await reader.ReadAsync(buffer.AsMemory(read), ct)) > 0) read += n;
        return read > WebhookMaxChars ? null : new string(buffer, 0, read);
    }

    /// <summary><c>payload.reference</c> from an OPay callback (or a top-level <c>reference</c>); null when the body can't be read.</summary>
    public static string? OpayCallbackReference(string body)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            var holder = root.TryGetProperty("payload", out var payload) && payload.ValueKind == System.Text.Json.JsonValueKind.Object ? payload : root;
            var reference = holder.TryGetProperty("reference", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.String ? r.GetString()?.Trim() : null;
            return string.IsNullOrEmpty(reference) || reference.Length > 100 ? null : reference;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

public static class RateLimits
{
    public const string Auth = "auth";
    public const string Otp = "otp";
    public const string PublicWrite = "public-write";
    /// <summary>Security pass: the public order page, per IP (RateLimits:PublicOrdersPerMinute, default 30).</summary>
    public const string PublicOrder = "public-order";
    /// <summary>Payment provider webhooks: per IP but high, because one provider sends every business's webhooks from a few IPs.</summary>
    public const string Webhook = "webhook";
    public const string Preview = "preview";
    /// <summary>Bank transfer claims for plans: a few per business per hour (RateLimits:TransferClaimsPerHour, default 5).</summary>
    public const string TransferClaim = "transfer-claim";
    public const string Admin = "admin";
    /// <summary>Import previews (Excel/CSV files): per signed-in user (RateLimits:ImportPreviewsPerMinute, default 20).</summary>
    public const string ImportPreview = "import-preview";
    /// <summary>Browser error reports from the web apps: per IP (RateLimits:ClientErrorsPerMinute, default 10).</summary>
    public const string ClientError = "client-error";
    /// <summary>Banner impressions and clicks: per IP, apart from other public writes so browsing never uses up the enquiry budget (RateLimits:AdEventsPerMinute, default 120).</summary>
    public const string AdEvent = "ad-event";

    /// <summary>
    /// The public sitemap lists (store and booking page slugs): kept a minute per page and page size, so paging through them can't keep
    /// the database busy. They are also limited per IP with <see cref="Preview"/>, the public read policy. The builder keeps ASP.NET's
    /// default policy, which neither serves nor stores a cached answer for a signed-in caller (an Authorization header or an authenticated
    /// user): a demo account or a demo business's owner sees its demo businesses in these lists, the public doesn't, so only the public's
    /// answer may ever be cached.
    /// </summary>
    public static void PublicListCache(Microsoft.AspNetCore.OutputCaching.OutputCachePolicyBuilder p) =>
        p.Expire(TimeSpan.FromMinutes(1)).SetVaryByQuery("page", "pageSize");
}

public static class Policies
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    /// <summary>Profit report and CSV exports: Owner, Admin, Accountant.</summary>
    public const string Reports = "reports";
    public const string OrdersProduct = "product:whatsapp-orders";
    public const string InvoicesProduct = "product:invoices";
    public const string BookingsProduct = "product:bookings";
    public const string CoursesProduct = "product:courses";
    public const string PropertyProduct = "product:property";
    public const string SchoolProduct = "product:school";
    public const string CareProduct = "product:care";
    public const string PlatformAdmin = "platform-admin"; // any admin role
    /// <summary>Any admin role, also while they must still set up an authenticator app (their security page and "who am I").</summary>
    public const string PlatformAdminSetup = "platform-admin:setup";
    public const string PlatformModerator = "platform:moderator";
    public const string PlatformFinance = "platform:finance";
    public const string PlatformSupport = "platform:support";
    public const string PlatformSuper = "platform:super";
    /// <summary>Signed in through the admin panel (password + emailed code).</summary>
    public const string PlatformSession = "platform:session";
    public const string PlatformSupportOrFinance = "platform:support-finance";
}
