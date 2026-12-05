using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;

namespace Saas.Application.Platform;

/// <summary>
/// The rules for demo businesses (<see cref="Saas.Domain.Core.Tenant.IsDemo"/>), made by the demo seeder in production. They are left out
/// of the platform's money and revenue views, the report builder, email campaigns, SMS (sending and credit), partner leads and plan
/// billing, and they send no email except sign-in and account codes.
/// </summary>
public static class DemoRules
{
    /// <summary>Addresses on this domain belong to demo records (most parents, students, patients). Nothing is ever sent to them.</summary>
    public const string UndeliverableDomain = "demo.linksuite.invalid";

    /// <summary>The emails a demo business's people still get: sign-in and account codes, so the demo logins work.</summary>
    public static readonly IReadOnlySet<string> AuthTemplates = new HashSet<string>(StringComparer.Ordinal)
    {
        "otp", "account.exists", "email.change_code", "email.changed", "password.reset", "password.changed", "admin.code",
    };

    public const string BillingRefused = "This is a demo business. Its plan is a demo plan and is never charged.";
    public const string SmsRefused = "This is a demo business. It doesn't send texts or hold SMS credit.";
    /// <summary>A demo business takes no real money: online checkouts of its orders, bookings, courses, stays, boosts and banners are refused (409 <c>demo_business</c>).</summary>
    public const string PaymentRefused = "This is a demo business. It doesn't take real payments.";

    /// <summary>True for an address that can never receive mail (any <c>.invalid</c> domain, RFC 2606).</summary>
    public static bool IsUndeliverable(string? address) =>
        address is not null && address.Trim().TrimEnd('.').EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);

    public static Task<bool> IsDemoAsync(this IAppDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == tenantId && t.IsDemo, ct);
}
