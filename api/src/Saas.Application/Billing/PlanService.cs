using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Billing;

public static class Products
{
    public const string WhatsAppOrders = "whatsapp-orders";
    public const string Invoices = "invoices";
    public const string Bookings = "bookings";
    public const string Courses = "courses";
    public const string Property = "property";
    public const string School = "school";
    public const string Care = "care";

    public static readonly HashSet<string> All = [WhatsAppOrders, Invoices, Bookings, Courses, Property, School, Care];

    /// <summary>The name shown for platform emails that belong to no single product (admin console, an account on several products).</summary>
    public const string PlatformBrand = "LinkSuite";

    private static readonly Dictionary<string, string> Brands = new()
    {
        [WhatsAppOrders] = "OrderLink", [Invoices] = "InvoiceLink", [Bookings] = "BookLink", [Courses] = "LearnLink",
        [Property] = "PropertyLink", [School] = "SchoolLink", [Care] = "CareLink",
    };

    /// <summary>The product's own name (CareLink, InvoiceLink, ...), or <see cref="PlatformBrand"/> for none or an unknown code.</summary>
    public static string Brand(string? product) =>
        product is not null && Brands.TryGetValue(product.Trim().ToLowerInvariant(), out var name) ? name : PlatformBrand;
}

/// <summary>Pay as you go: the plan code and the units it charges for (each a <see cref="LimitKeys"/> key).</summary>
public static class PaygUnits
{
    public const string PlanCode = "payg";
    public const string Students = LimitKeys.Students;
    public const string Staff = LimitKeys.TeamSeats;
    public const string Patients = LimitKeys.Patients;

    /// <summary>The units each product charges for, in display order.</summary>
    public static IReadOnlyList<string> For(string product) => product switch
    {
        Products.School => [Students, Staff],
        Products.Care => [Staff, Patients],
        _ => [],
    };
}

public static class LimitKeys
{
    public const string RemoveBranding = "remove_branding";
    public const string CustomDomain = "custom_domain";

    // WhatsApp Order System
    public const string Products = "products";
    public const string DeliveryZones = "delivery_zones";
    public const string DiscountCodes = "discount_codes";
    /// <summary>OrderLink stock tracking, "Only N left" and low-stock alerts (also uses <see cref="OnlinePayments"/> and <see cref="TeamSeats"/>).</summary>
    public const string Inventory = "inventory";

    // Invoice Generator
    public const string InvoicesPerMonth = "invoices_per_month";
    public const string PremiumTemplates = "premium_templates";
    /// <summary>Logo, signature and stamp images: uploading them, and printing them on documents.</summary>
    public const string BrandImages = "brand_images";
    public const string Reminders = "reminders";
    public const string Recurring = "recurring";
    public const string PaymentLinks = "payment_links";
    public const string Expenses = "expenses";
    public const string Reports = "reports";
    public const string TeamSeats = "team_seats";
    /// <summary>CareLink pay as you go: the month's patient allowance. Counted, never enforced (patients are never refused).</summary>
    public const string Patients = "patients";

    // Booking System
    public const string StaffMembers = "staff_members";
    public const string BookingsPerMonth = "bookings_per_month";
    public const string Deposits = "deposits";
    public const string BookingReminders = "reminders";

    // Property Listing Website
    public const string Listings = "listings";
    public const string ListingExpiryDays = "listing_expiry_days";
    public const string ListingStats = "listing_stats";
    /// <summary>How many developer project pages may be live, in review or hidden at once (0 = none, -1 = unlimited).</summary>
    public const string Projects = "projects";

    // Online Course Platform
    public const string Courses = "courses";
    public const string VideoStorageMb = "video_storage_mb";
    public const string AcademyFeePercent = "academy_fee_pct";
    public const string Coupons = "coupons";
    public const string Certificates = "certificates";

    // SchoolLink
    public const string Students = "students";
    public const string OnlineFees = "online_fees";

    // CareLink
    public const string Beds = "beds";
    public const string OnlinePayments = "online_payments";

    // SchoolLink and CareLink (wave 4 multi-branch)
    /// <summary>How many branches (the head office included) a group may have; 0 = no groups. Read from the head office's plan.</summary>
    public const string Branches = "branches";
}

/// <summary>
/// The one rule for which subscription a business is on, used by billing, entitlements and the admin console alike: of the
/// subscriptions whose period is running now, the one whose period ends last (an open-ended one first). None running means the
/// product's free plan.
/// </summary>
public static class CurrentSubscription
{
    public const string CompProvider = "comp";

    /// <summary>
    /// Active subscriptions whose period hasn't ended, the current one first: the highest plan in force wins (so a
    /// comp of a lower plan never takes away a plan the business paid for), then the one that runs longest.
    /// </summary>
    public static IOrderedQueryable<Subscription> Current(this IQueryable<Subscription> subscriptions, DateTimeOffset now) =>
        // A period paid ahead (a pay-as-you-go renewal bought before the running one ends) counts from its start.
        subscriptions.Where(s => s.Status == SubscriptionStatus.Active && s.CurrentPeriodStart <= now && (s.CurrentPeriodEnd == null || s.CurrentPeriodEnd > now))
            .OrderByDescending(s => s.Plan!.SortOrder).ThenByDescending(s => s.Plan!.PriceMinor)
            .ThenByDescending(s => s.CurrentPeriodEnd == null).ThenByDescending(s => s.CurrentPeriodEnd).ThenByDescending(s => s.CurrentPeriodStart);
}

public sealed class PlanService(IAppDbContext db, ITenantContext tenant, TimeProvider clock, Platform.FeatureGate features)
{
    /// <summary>The current tenant's current subscription (see <see cref="CurrentSubscription"/>), with its plan; null on the free plan.</summary>
    public async Task<Subscription?> GetCurrentSubscriptionAsync(CancellationToken ct = default) => await CurrentSubscriptionAsync(await ProductAsync(ct), ct);

    private async Task<string> ProductAsync(CancellationToken ct)
    {
        var tenantId = tenant.TenantId ?? throw new ForbiddenException();
        return await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.Product).FirstAsync(ct);
    }

    private Task<Subscription?> CurrentSubscriptionAsync(string product, CancellationToken ct) =>
        db.Subscriptions.AsNoTracking().Include(s => s.Plan).Where(s => s.Plan!.Product == product)
            .Current(clock.GetUtcNow()).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The plan the current tenant is on: its current subscription (what it paid for this period), or the product's free plan. Its on/off
    /// limits follow the admin console's feature switches (<see cref="Platform.FeatureGate.EffectiveLimitsAsync"/>): a feature an admin
    /// turned on or off for the business or everyone reads as included or not (never per user: the limits belong to the whole business);
    /// numeric limits are the plan's.
    /// </summary>
    public async Task<Plan> GetCurrentPlanAsync(CancellationToken ct = default)
    {
        var tenantId = tenant.TenantId ?? throw new ForbiddenException();
        var product = await ProductAsync(ct);
        var plan = await Platform.PlanLookup.CurrentAsync(db, tenantId, product, clock.GetUtcNow(), ct);
        // The business's limits, the same for every caller: decided with no user (user overrides are refused on plan-switch features).
        plan.Limits = await features.EffectiveLimitsAsync(plan, tenantId, product, userId: null, ct);
        return plan;
    }

    /// <summary>Throws a 402 when adding one more item would exceed the plan's limit.</summary>
    public async Task EnsureCanAddAsync(string limitKey, int currentCount, string itemName, CancellationToken ct = default)
    {
        var plan = await GetCurrentPlanAsync(ct);
        var limit = plan.Limit(limitKey);
        if (limit < 0 || currentCount < limit) return;
        if (PlacesFull(plan, limitKey, currentCount, adding: 1) is { } full) throw new PlanLimitException(PlacesFullMessage(full)) { Extensions = full };
        throw new PlanLimitException(limit == 0
            ? $"{itemName} are not included in the {plan.Name} plan. Upgrade to use them."
            : $"The {plan.Name} plan allows up to {limit} {itemName.ToLowerInvariant()}. Upgrade to add more.");
    }

    /// <summary>
    /// On a pay-as-you-go plan, the 402 (or an import's 409) says which places are full and how many more are needed, so the page can
    /// offer a top-up: <c>reason: "places_full"</c>, <c>unit</c> ("students" or "staff"), <c>paid</c>, <c>used</c>, <c>needed</c>. Staff
    /// counts leave out the owner, whose seat is free. Null on a fixed plan (its answer is unchanged) or for any other limit.
    /// </summary>
    public static Dictionary<string, object?>? PlacesFull(Plan plan, string limitKey, long currentCount, long adding)
    {
        if (plan.Pricing != PlanPricing.PerPerson || limitKey is not (PaygUnits.Students or PaygUnits.Staff)) return null;
        var limit = plan.Limit(limitKey);
        var staff = limitKey == PaygUnits.Staff;
        return new Dictionary<string, object?>
        {
            ["reason"] = "places_full",
            ["unit"] = staff ? "staff" : "students",
            ["paid"] = staff ? PaygPayment.StaffPlaces(limit) : limit,
            ["used"] = staff ? Math.Max(0, currentCount - 1) : currentCount,
            ["needed"] = Math.Max(1, currentCount + adding - limit),
        };
    }

    public static string PlacesFullMessage(IReadOnlyDictionary<string, object?> full) =>
        $"You've used all {full["paid"]} paid {full["unit"]} places. Top up {full["needed"]} more to add {(Equals(full["needed"], 1L) ? "this one" : "them")}.";

    public async Task<bool> HasFeatureAsync(string limitKey, CancellationToken ct = default) =>
        (await GetCurrentPlanAsync(ct)).Limit(limitKey) != 0;
}

/// <summary>Adds outbox rows; they are saved with the caller's SaveChanges and sent by the dispatcher.</summary>
public sealed class NotificationQueue(IAppDbContext db, PushSettings push)
{
    /// <summary>
    /// Wave 4 (PWA): queues a Web Push for one user's browsers in one product's app, sent after the caller's SaveChanges commits. Does
    /// nothing when push is not configured; users without a subscription for the product are skipped by the dispatcher. In-app
    /// notifications (<see cref="InAppNotifications.Add"/>) call this; so does OrderLink for a new order.
    /// </summary>
    public bool PushEnabled => push.Enabled;

    public void Push(Guid userId, string product, string title, string body, string link)
    {
        if (!push.Enabled) return;
        static string Cut(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;
        db.WebPushMessages.Add(new WebPushMessage
        {
            UserId = userId,
            Product = product,
            Title = Cut(title, 200),
            Body = product == Products.Care ? WebPushRules.CareBody : Cut(body, 1000),
            // Only a path inside the app: the service worker opens it on its own origin.
            Link = link.StartsWith('/') && !link.StartsWith("//") && link.Length <= 500 ? link : "/",
        });
    }

    public void Email(string to, string templateKey, Dictionary<string, string> payload, Guid? tenantId = null, Guid? userId = null) =>
        db.Notifications.Add(new Notification
        {
            TenantId = tenantId,
            UserId = userId,
            Channel = NotificationChannel.Email,
            Recipient = to,
            TemplateKey = templateKey,
            Payload = payload,
        });
}
