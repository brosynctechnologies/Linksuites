using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Sms;

/// <summary>
/// <c>Sms</c> settings (env <c>SMS_*</c> on the VPS). Off by default: until <see cref="Enabled"/> is set nothing is queued, no credit can
/// be bought and the delivery job doesn't run.
/// </summary>
public sealed class SmsOptions
{
    public const string Section = "Sms";
    public const string Termii = "Termii";
    public const string Log = "Log";

    public bool Enabled { get; set; }
    /// <summary><see cref="Termii"/> or <see cref="Log"/> (development: texts are only written to the log).</summary>
    public string Provider { get; set; } = Log;
    /// <summary>Termii API key (a secret: env only).</summary>
    public string? ApiKey { get; set; }
    /// <summary>The account's own base URL from the Termii dashboard.</summary>
    public string BaseUrl { get; set; } = "https://api.ng.termii.com";
    /// <summary>The registered sender ID (3 to 11 letters or digits) every text comes from.</summary>
    public string SenderId { get; set; } = "LinkSuite";
    /// <summary>Termii route: "dnd" (transactional, reaches numbers on Do-Not-Disturb) or "generic".</summary>
    public string Channel { get; set; } = "dnd";
    /// <summary>What a business is charged per SMS page, in kobo (500 = ₦5).</summary>
    public long PriceMinor { get; set; } = 500;
    /// <summary>The owner is emailed once when the credit falls below this many pages.</summary>
    public int LowBalancePages { get; set; } = 20;
    public long MinTopUpMinor { get; set; } = 100_000;
    public long MaxTopUpMinor { get; set; } = 50_000_000;
    /// <summary>Sign-in codes by SMS per account per hour (on top of the 3 codes per 10 minutes every sign-in code shares).</summary>
    public int SignInCodesPerHour { get; set; } = 2;
    /// <summary>How often the delivery job runs.</summary>
    public int DeliverySeconds { get; set; } = 15;
    /// <summary>
    /// Security pass (SMS pumping): the most platform-paid texts (sign-in and phone-check codes) queued across the platform in a UTC day.
    /// Past it they are refused (429 where a person waits on it) and a warning is logged.
    /// </summary>
    public int DailyCap { get; set; } = 2000;

    public long LowBalanceMinor => LowBalancePages * PriceMinor;

    public void Validate()
    {
        if (!Enabled) return;
        var termii = string.Equals(Provider, Termii, StringComparison.OrdinalIgnoreCase);
        if (!termii && !string.Equals(Provider, Log, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Sms:Provider (SMS_PROVIDER) is \"{Provider}\". Set it to \"{Termii}\" or \"{Log}\".");
        if (termii && string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException("Sms:ApiKey (SMS_API_KEY) is required when Sms:Provider is Termii.");
        if (SenderId.Length is < 3 or > 11 || !SenderId.All(char.IsAsciiLetterOrDigit))
            throw new InvalidOperationException("Sms:SenderId (SMS_SENDER_ID) must be 3 to 11 letters or digits.");
        if (Channel is not ("dnd" or "generic")) throw new InvalidOperationException("Sms:Channel (SMS_CHANNEL) must be \"dnd\" or \"generic\".");
        if (PriceMinor <= 0) throw new InvalidOperationException("Sms:PriceMinor (SMS_PRICE_MINOR) must be more than 0.");
    }
}

/// <summary>What the provider said about a sent text.</summary>
public sealed record SmsSendResult(string? ProviderMessageId);

/// <summary>The provider's own wallet (what the platform has left to send with).</summary>
public sealed record SmsProviderBalance(decimal Amount, string Currency);

/// <summary>
/// A send the provider refused or couldn't take. <see cref="Permanent"/>: trying again won't help (a 4xx such as a bad number); otherwise
/// (5xx, 429, network, timeout) the delivery job tries again later.
/// </summary>
public sealed class SmsSendException(string message, bool permanent) : Exception(message)
{
    public bool Permanent { get; } = permanent;
}

/// <summary>The one SMS provider every product sends through (Termii in production, a logging fake in development and tests).</summary>
public interface ISmsSender
{
    string Name { get; }
    /// <summary>Sends <paramref name="text"/> to <paramref name="to"/> (international digits). Throws <see cref="SmsSendException"/> when it didn't go.</summary>
    Task<SmsSendResult> SendAsync(string to, string text, CancellationToken ct);
    /// <summary>The provider's wallet; null when it can't say.</summary>
    Task<SmsProviderBalance?> BalanceAsync(CancellationToken ct);
}

/// <summary>
/// A business's SMS credit. Every change is one conditional SQL update that can't take the balance below zero (concurrent debits are
/// serialised by the row lock and each re-checks the balance), plus its ledger row, in one transaction.
/// </summary>
public sealed class SmsCredit(IAppDbContext db, SmsOptions options, TimeProvider clock, NotificationQueue notifications, AppUrls urls)
{
    /// <summary>Makes the business's account row if it has none (all switches off, no credit). Safe to race.</summary>
    public async Task EnsureAccountAsync(Guid tenantId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.SqlQuery<int>($"""
            INSERT INTO sms_accounts (id, tenant_id, balance_minor, currency, appointment_reminders, absence_alerts, order_updates, created_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, 0, 'NGN', FALSE, FALSE, FALSE, {now})
            ON CONFLICT (tenant_id) DO NOTHING
            RETURNING 1 AS "Value"
            """).ToListAsync(ct);
    }

    /// <summary>
    /// Adds <paramref name="delta"/> (negative to take) to the credit and writes the ledger row. Null, and nothing changed, when it would
    /// leave the balance below zero. Joins the caller's transaction when there is one.
    /// </summary>
    public async Task<long?> MoveAsync(Guid tenantId, long delta, SmsLedgerKind kind, CancellationToken ct, Guid? messageId = null,
        Guid? purchaseId = null, Guid? actorUserId = null, string? note = null)
    {
        await EnsureAccountAsync(tenantId, ct);
        var now = clock.GetUtcNow();
        var threshold = options.LowBalanceMinor;
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            var balance = await db.SqlQuery<long>($"""
                UPDATE sms_accounts SET balance_minor = balance_minor + {delta}, updated_at = {now},
                  low_balance_alerted_at = CASE WHEN balance_minor + {delta} >= {threshold} THEN NULL ELSE low_balance_alerted_at END
                WHERE tenant_id = {tenantId} AND balance_minor + {delta} >= 0
                RETURNING balance_minor AS "Value"
                """).ToListAsync(ct);
            if (balance.Count == 0)
            {
                if (own is not null) await own.RollbackAsync(ct);
                return null;
            }
            var kindText = kind.ToString();
            await db.SqlQuery<int>($"""
                INSERT INTO sms_ledger (id, tenant_id, kind, amount_minor, balance_after_minor, message_id, purchase_id, actor_user_id, note, created_at)
                VALUES ({Guid.CreateVersion7()}, {tenantId}, {kindText}, {delta}, {balance[0]}, {messageId}, {purchaseId}, {actorUserId}, {note}, {now})
                RETURNING 1 AS "Value"
                """).ToListAsync(ct);
            if (own is not null) await own.CommitAsync(ct);
            return balance[0];
        }
        finally
        {
            if (own is not null) await own.DisposeAsync();
        }
    }

    /// <summary>
    /// Emails the business's owners once when <paramref name="balance"/> is below the low-balance mark (claimed with a conditional update;
    /// the mark is cleared when credit is added). Saves the email itself.
    /// </summary>
    public async Task AlertIfLowAsync(Guid tenantId, long balance, CancellationToken ct)
    {
        if (balance >= options.LowBalanceMinor) return;
        var now = clock.GetUtcNow();
        var claimed = await db.SmsAccounts.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && a.LowBalanceAlertedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LowBalanceAlertedAt, now), ct);
        if (claimed == 0) return;
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == tenantId).Select(t => new { t.Name, t.Product }).FirstAsync(ct);
        var owners = await db.Memberships.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active && m.User!.Email != null)
            .Select(m => new { m.UserId, Email = m.User!.Email!, m.User.FullName }).ToListAsync(ct);
        foreach (var owner in owners)
            notifications.Email(owner.Email, "sms.low_balance", new()
            {
                ["name"] = owner.FullName, ["business"] = tenant.Name, ["balance"] = Money.Format(balance, "NGN"),
                ["texts"] = (balance / options.PriceMinor).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["link"] = $"{urls.Web(tenant.Product)}{SmsRules.SettingsPath(tenant.Product)}",
            }, tenantId, owner.UserId);
        await db.SaveChangesAsync(ct);
    }
}
