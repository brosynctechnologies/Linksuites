using Saas.Domain.Common;

namespace Saas.Domain.Core;

public class Plan : Entity
{
    /// <summary>Product key, e.g. "whatsapp-orders". The plans table is shared by all six products.</summary>
    public required string Product { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public long PriceMinor { get; set; }
    public string Currency { get; set; } = "NGN";
    public BillingInterval Interval { get; set; } = BillingInterval.Month;
    /// <summary>Numeric limits; -1 means unlimited, 0/1 act as feature flags.</summary>
    public Dictionary<string, long> Limits { get; set; } = [];
    public List<string> Features { get; set; } = [];
    public bool IsDefault { get; set; }
    /// <summary>Not offered to new customers; existing subscribers keep it. Plans are never deleted.</summary>
    public bool IsHidden { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Fixed: one price per period (every plan before pay as you go). PerPerson: priced from <see cref="UnitPrices"/>.</summary>
    public PlanPricing Pricing { get; set; } = PlanPricing.Fixed;
    /// <summary>Pay as you go: the price per person per period for each counted unit (a limit key), in minor units.</summary>
    public Dictionary<string, long> UnitPrices { get; set; } = [];
    /// <summary>Pay as you go: the least one period can cost.</summary>
    public long MinimumMinor { get; set; }

    public long Limit(string key) => Limits.TryGetValue(key, out var v) ? v : 0;
}

public enum PlanPricing { Fixed, PerPerson }

/// <summary>Term is four months, the billing period of school plans.</summary>
public enum BillingInterval { Month, Year, Term }

[Audited]
public class Subscription : TenantEntity
{
    public Guid PlanId { get; set; }
    public Plan? Plan { get; set; }
    public SubscriptionStatus Status { get; set; }
    public DateTimeOffset CurrentPeriodStart { get; set; }
    public DateTimeOffset? CurrentPeriodEnd { get; set; }
    public string? Provider { get; set; }
    public string? ProviderRef { get; set; }
    public DateTimeOffset? CancelAt { get; set; }

    /// <summary>The period end the last "your plan ends soon" email was about, and how many days ahead it was (7 or 1).</summary>
    public DateTimeOffset? EndingNoticeFor { get; set; }
    public int? EndingNoticeDays { get; set; }

    // What the business bought, frozen when the period was paid (or comped). Plan edits reach it at the next renewal.
    public long? PriceMinor { get; set; }
    public string? Currency { get; set; }
    public Dictionary<string, long>? Limits { get; set; }
    public List<string>? Features { get; set; }

    /// <summary>Pay as you go: the per-person prices of this period, so a top-up in the same period uses them whatever admin changes.</summary>
    public Dictionary<string, long>? UnitPrices { get; set; }
    /// <summary>Pay as you go (CareLink): when the patients seen over this period's allowance were added to a later payment.</summary>
    public DateTimeOffset? OverageSettledAt { get; set; }

    /// <summary>Freezes the plan's current price, limits and features onto this subscription.</summary>
    public void Snapshot(Plan plan, long priceMinor, string currency)
    {
        PriceMinor = priceMinor;
        Currency = currency;
        Limits = new Dictionary<string, long>(plan.Limits);
        Features = [.. plan.Features];
    }
}

/// <summary>
/// Pay as you go: special per-person prices for one business (one row per business and product), set in the admin console. They
/// replace the product's prices for that business from its next payment. Changes are audited by the admin service.
/// </summary>
public class PaygRate : TenantEntity
{
    public required string Product { get; set; }
    public Dictionary<string, long> UnitPrices { get; set; } = [];
    public long MinimumMinor { get; set; }
    public string? Note { get; set; }
    public Guid SetByUserId { get; set; }
}

public enum SubscriptionStatus { Active, PastDue, Cancelled }

public class Payment : TenantEntity
{
    public Guid? PayerUserId { get; set; }
    public long AmountMinor { get; set; }
    public required string Currency { get; set; }
    public required string Provider { get; set; }
    /// <summary>Our reference sent to the provider; unique, which makes webhooks idempotent.</summary>
    public required string ProviderRef { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    /// <summary>What the payment is for, e.g. "subscription".</summary>
    public required string Purpose { get; set; }
    public Dictionary<string, string> Metadata { get; set; } = [];
    public DateTimeOffset? PaidAt { get; set; }
    /// <summary>When the plan-payment re-check last asked the provider about this payment (throttles it to every 10 minutes).</summary>
    public DateTimeOffset? RecheckedAt { get; set; }

    // Wave 4 (admin console): a plan payment refunded by Finance, in full or in part, once. Status becomes Refunded either way;
    // RefundedMinor says how much went back.
    public long RefundedMinor { get; set; }
    public DateTimeOffset? RefundedAt { get; set; }
    public Guid? RefundedByUserId { get; set; }
    public string? RefundReason { get; set; }
    /// <summary>A bank-transfer payment's refund is sent by hand: how and when the money went back.</summary>
    public string? RefundNote { get; set; }
    /// <summary>Refunds sent to the provider; the provider's refund reference is derived from it, so a retry never refunds twice.</summary>
    public int RefundAttempts { get; set; }
    /// <summary>The provider gave no clear answer to the refund: the sales re-check asks it until it confirms (or Finance is told).</summary>
    public DateTimeOffset? RefundPendingSince { get; set; }
    public DateTimeOffset? RefundAlertedAt { get; set; }
}

/// <summary>
/// The platform's payment settings: one row (<see cref="SingletonId"/>), edited in the admin console. Whether new payments may go
/// through the platform's online provider at all, which provider plan checkouts use (null: <c>Billing:PlanProvider</c> from config),
/// and the company account businesses pay plans into by bank transfer while online payment is off. Provider keys stay in config.
/// </summary>
public class PlatformPaymentSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public bool OnlinePaymentsEnabled { get; set; }
    public string? PlanProvider { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountName { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>
/// Abandoned: a plan checkout the provider never confirmed within 24 hours, so the re-check stopped asking. It is soft: a later
/// confirmation (callback or return check) is still applied. Stored as text, so adding it needs no data change.
/// </summary>
public enum PaymentStatus { Pending, Succeeded, Failed, Refunded, Abandoned }
