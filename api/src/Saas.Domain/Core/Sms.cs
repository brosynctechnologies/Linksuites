using Saas.Domain.Common;

namespace Saas.Domain.Core;

/// <summary>
/// Wave 4 (paid SMS): a business's prepaid SMS credit, in naira kobo, and which kinds of text it has switched on. One row per business,
/// made the first time its SMS page or a hook needs it. <see cref="BalanceMinor"/> only ever changes through single conditional SQL
/// updates (never a save of a loaded row), and a check constraint keeps it at zero or more.
/// </summary>
public class SmsAccount : TenantEntity
{
    public long BalanceMinor { get; set; }
    public string Currency { get; set; } = "NGN";
    /// <summary>BookLink and CareLink: appointment reminders to customers and patients.</summary>
    public bool AppointmentReminders { get; set; }
    /// <summary>SchoolLink: absence alerts to the primary guardian.</summary>
    public bool AbsenceAlerts { get; set; }
    /// <summary>OrderLink: order status updates to the customer.</summary>
    public bool OrderUpdates { get; set; }
    /// <summary>When the owner was last told the credit is low; cleared when credit is added.</summary>
    public DateTimeOffset? LowBalanceAlertedAt { get; set; }
}

/// <summary>One movement of a business's SMS credit: a top-up, a send, a refund of a failed send, or an adjustment by Finance.</summary>
public class SmsLedgerEntry : TenantEntity
{
    public SmsLedgerKind Kind { get; set; }
    /// <summary>Signed: positive adds credit, negative takes it.</summary>
    public long AmountMinor { get; set; }
    public long BalanceAfterMinor { get; set; }
    public Guid? MessageId { get; set; }
    public Guid? PurchaseId { get; set; }
    /// <summary>Who made an adjustment (a platform admin); null for top-ups and sends.</summary>
    public Guid? ActorUserId { get; set; }
    public string? Note { get; set; }
}

public enum SmsLedgerKind { TopUp, Send, Refund, Adjustment }

/// <summary>
/// One text: queued by a hook (saved with the caller's own SaveChanges, like an outbox email), then sent by the delivery job. A business's
/// text is charged when the job sends it (<see cref="ChargedMinor"/>), never at queue time; a sign-in code (<see cref="TenantId"/> null)
/// is paid by the platform. Not a tenant entity, so platform texts can live here too; business reads filter on the tenant explicitly.
/// </summary>
public class SmsMessage : Entity
{
    public Guid? TenantId { get; set; }
    /// <summary>The account a sign-in code was sent for.</summary>
    public Guid? UserId { get; set; }
    public SmsType Type { get; set; }
    /// <summary>International digits without "+", e.g. 2348031234567.</summary>
    public required string To { get; set; }
    public required string Text { get; set; }
    public int Pages { get; set; }
    /// <summary>What the text costs at queue time (pages × price), charged or not.</summary>
    public long CostMinor { get; set; }
    /// <summary>What was actually taken from the business's credit (0 until sent; given back when it finally fails).</summary>
    public long ChargedMinor { get; set; }
    /// <summary>Sign-in codes: sent at any hour. Everything else waits out the quiet hours (21:00 to 07:00 Lagos).</summary>
    public bool Urgent { get; set; }
    public SmsStatus Status { get; set; } = SmsStatus.Queued;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    /// <summary>Not sent by then (quiet hours, retries, an appointment already started): dropped, never charged.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

/// <summary><see cref="PhoneCode"/>: the code that confirms a new phone number on an account (platform-paid, like sign-in codes).</summary>
public enum SmsType { SignInCode, AppointmentReminder, AbsenceAlert, OrderUpdate, PhoneCode }

/// <summary>Refused: the business had no credit left when it was due. Expired: it couldn't go before <see cref="SmsMessage.ExpiresAt"/>.</summary>
public enum SmsStatus { Queued, Sending, Sent, Failed, Refused, Expired }

/// <summary>Credit bought online, paid to the platform through the provider chosen in Payment settings (as boosts are).</summary>
public class SmsPurchase : TenantEntity
{
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "NGN";
    /// <summary><c>sms_</c> and the id.</summary>
    public required string Reference { get; set; }
    public required string Provider { get; set; }
    public SmsPurchaseStatus Status { get; set; } = SmsPurchaseStatus.Pending;
    public Guid? BuyerUserId { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public DateTimeOffset? RecheckedAt { get; set; }
    public DateTimeOffset? MismatchAlertedAt { get; set; }
}

public enum SmsPurchaseStatus { Pending, Paid }
