using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Sms;

/// <summary>
/// Sends queued texts. Each run: drops texts past their <see cref="SmsMessage.ExpiresAt"/>, puts back texts stuck in Sending (a crash
/// mid-send), then sends what is due, oldest first, sign-in codes before anything else. Non-urgent texts are not sent in the quiet hours
/// (21:00 to 07:00 Lagos). Each text is claimed with a conditional update (Queued to Sending), so two runs never send it twice.
/// A business text is checked again when due (the business active, that kind of text still switched on; otherwise refused, never charged),
/// charged when it is first sent (refused when the credit is empty), and given back if it finally fails.
/// Failures are retried after 1, 5, 15 and 60 minutes; a permanent refusal (a bad number) or a fifth failure ends it.
/// </summary>
public sealed class SmsDelivery(IAppDbContext db, ISmsSender sender, SmsCredit credit, ILogger<SmsDelivery> logger)
{
    public const int MaxAttempts = 5;
    public const int BatchSize = 100;
    public const string NoCredit = "No SMS credit left.";
    public const string TooLate = "Couldn't be sent in time.";
    public const string NotWanted = "This kind of text was switched off, or the business isn't active.";
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)];

    /// <summary>Returns how many texts were sent.</summary>
    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken ct)
    {
        now = now.ToUniversalTime(); // PostgreSQL timestamptz takes UTC only
        var stuck = now - StuckAfter;
        await db.SmsMessages.Where(m => m.Status == SmsStatus.Sending && m.UpdatedAt < stuck)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, SmsStatus.Queued).SetProperty(m => m.UpdatedAt, now), ct);
        // A text that can't go in time is dropped; one already charged (it failed and was waiting to try again) gets its credit back.
        var expiring = await db.SmsMessages.AsNoTracking().Where(m => m.Status == SmsStatus.Queued && m.ExpiresAt <= now)
            .OrderBy(m => m.ExpiresAt).Take(BatchSize * 5).Select(m => new { m.Id, m.TenantId, m.ChargedMinor }).ToListAsync(ct);
        foreach (var m in expiring)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var dropped = await db.SmsMessages.Where(x => x.Id == m.Id && x.Status == SmsStatus.Queued).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SmsStatus.Expired).SetProperty(x => x.Error, TooLate).SetProperty(x => x.ChargedMinor, 0L)
                .SetProperty(x => x.UpdatedAt, now), ct);
            if (dropped == 1 && m.TenantId is { } tenantId && m.ChargedMinor > 0)
                await credit.MoveAsync(tenantId, m.ChargedMinor, SmsLedgerKind.Refund, ct, messageId: m.Id, note: "Not delivered");
            await tx.CommitAsync(ct);
        }

        var quiet = SmsRules.IsQuiet(now);
        var due = await db.SmsMessages.AsNoTracking()
            .Where(m => m.Status == SmsStatus.Queued && m.NextAttemptAt <= now && (m.Urgent || !quiet))
            .OrderByDescending(m => m.Urgent).ThenBy(m => m.CreatedAt).Take(BatchSize).Select(m => m.Id).ToListAsync(ct);
        var sent = 0;
        foreach (var id in due)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await SendOneAsync(id, now, ct)) sent++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "SMS {Id}: delivery failed", id);
            }
        }
        return sent;
    }

    private async Task<bool> SendOneAsync(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var claimed = await db.SmsMessages.Where(m => m.Id == id && m.Status == SmsStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, SmsStatus.Sending).SetProperty(m => m.UpdatedAt, now), ct);
        if (claimed == 0) return false;
        var message = await db.SmsMessages.AsNoTracking().FirstAsync(m => m.Id == id, ct);

        // A business text is checked again before it is charged or sent: the owner may have switched that kind of text off, or the business
        // may have been suspended or closed, since it was queued. Then it is refused, never charged (one already charged gets it back).
        if (message.TenantId is { } business && !await StillWantedAsync(business, message.Type, ct))
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, SmsStatus.Refused)
                .SetProperty(m => m.Error, NotWanted).SetProperty(m => m.ChargedMinor, 0L).SetProperty(m => m.UpdatedAt, now), ct);
            if (message.ChargedMinor > 0)
                await credit.MoveAsync(business, message.ChargedMinor, SmsLedgerKind.Refund, ct, messageId: id, note: "Not delivered");
            await tx.CommitAsync(ct);
            return false;
        }

        if (message.TenantId is { } tenantId && message.ChargedMinor == 0 && message.CostMinor > 0)
        {
            long? balance;
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                balance = await credit.MoveAsync(tenantId, -message.CostMinor, SmsLedgerKind.Send, ct, messageId: id);
                if (balance is null)
                {
                    await tx.RollbackAsync(ct);
                    await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, SmsStatus.Refused)
                        .SetProperty(m => m.Error, NoCredit).SetProperty(m => m.UpdatedAt, now), ct);
                    return false;
                }
                await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.ChargedMinor, message.CostMinor), ct);
                await tx.CommitAsync(ct);
            }
            message.ChargedMinor = message.CostMinor;
            await credit.AlertIfLowAsync(tenantId, balance.Value, ct);
        }

        string? error;
        var permanent = false;
        try
        {
            var result = await sender.SendAsync(message.To, message.Text, ct);
            await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, SmsStatus.Sent).SetProperty(m => m.SentAt, now).SetProperty(m => m.Attempts, m => m.Attempts + 1)
                .SetProperty(m => m.ProviderMessageId, result.ProviderMessageId).SetProperty(m => m.Error, (string?)null)
                .SetProperty(m => m.UpdatedAt, now), ct);
            return true;
        }
        catch (SmsSendException ex)
        {
            error = ex.Message;
            permanent = ex.Permanent;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            error = ex.Message;
        }
        error = error.Length > 500 ? error[..500] : error;
        var attempts = message.Attempts + 1;
        var next = attempts <= Backoff.Length ? now + Backoff[attempts - 1] : now;
        if (!message.Urgent) next = SmsRules.QuietEnds(next);
        logger.LogWarning("SMS {Id} to the provider failed (attempt {Attempts}, permanent {Permanent}): {Error}", id, attempts, permanent, error);
        if (permanent || attempts >= MaxAttempts || next >= message.ExpiresAt)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, SmsStatus.Failed).SetProperty(m => m.Attempts, attempts).SetProperty(m => m.Error, error)
                .SetProperty(m => m.ChargedMinor, 0L).SetProperty(m => m.UpdatedAt, now), ct);
            if (message.TenantId is { } owner && message.ChargedMinor > 0)
                await credit.MoveAsync(owner, message.ChargedMinor, SmsLedgerKind.Refund, ct, messageId: id, note: "Not delivered");
            await tx.CommitAsync(ct);
            return false;
        }
        await db.SmsMessages.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Status, SmsStatus.Queued).SetProperty(m => m.Attempts, attempts).SetProperty(m => m.Error, error)
            .SetProperty(m => m.NextAttemptAt, next).SetProperty(m => m.UpdatedAt, now), ct);
        return false;
    }

    /// <summary>The business is active and still has this kind of text switched on.</summary>
    private async Task<bool> StillWantedAsync(Guid tenantId, SmsType type, CancellationToken ct)
    {
        if (!await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == tenantId && t.Status == TenantStatus.Active, ct)) return false;
        var account = await db.SmsAccounts.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);
        return account is not null && SmsRules.IsOn(account, type);
    }
}
