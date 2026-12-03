using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;

namespace Saas.Application.Sms;

public sealed record SmsTypeDto(SmsType Type, string Label, bool Enabled);
public sealed record SmsMessageDto(Guid Id, SmsType Type, string To, string Text, int Pages, long CostMinor, long ChargedMinor, SmsStatus Status,
    string? Error, DateTimeOffset CreatedAt, DateTimeOffset? SentAt);
public sealed record SmsLedgerDto(Guid Id, SmsLedgerKind Kind, long AmountMinor, long BalanceAfterMinor, string? Note, DateTimeOffset CreatedAt);
public sealed record SmsOverviewDto(bool Enabled, long BalanceMinor, string Currency, long PriceMinor, long TextsLeft, bool LowBalance,
    long MinTopUpMinor, long MaxTopUpMinor, IReadOnlyList<SmsTypeDto> Types, IReadOnlyList<SmsMessageDto> Recent, IReadOnlyList<SmsLedgerDto> Ledger);
public sealed record SaveSmsSettingsRequest(IReadOnlyList<SmsType>? EnabledTypes);
public sealed record BuySmsCreditRequest(long AmountMinor);
public sealed record SmsPurchaseStartDto(Guid PurchaseId, string AuthorizationUrl, long AmountMinor);
public sealed record VerifySmsPurchaseRequest(string? Reference);
public sealed record SmsPurchaseDto(Guid Id, string Reference, long AmountMinor, SmsPurchaseStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? PaidAt);

/// <summary>
/// A business's SMS page: its credit, the kinds of text it has switched on, recent texts and credit movements, and buying credit online
/// (paid to the platform through the provider chosen in Payment settings, confirmed like a boost: the return check, the webhook and the
/// background re-check, each asking the provider that took it).
/// </summary>
public sealed class SmsService(IAppDbContext db, ITenantContext tenant, ICurrentUser user, SmsOptions options, SmsCredit credit, SalesGateways gateways,
    AppUrls urls, Saas.Application.Payouts.FinanceAlerts finance, TimeProvider clock, ILogger<SmsService> logger)
{
    public const string OffMessage = "SMS isn't switched on yet. Please try again later.";
    public const string NotOffered = "SMS isn't offered for this product.";

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    private async Task<string> ProductAsync(CancellationToken ct) =>
        await db.Tenants.Where(t => t.Id == TenantId).Select(t => t.Product).FirstAsync(ct);

    public async Task<SmsOverviewDto> GetAsync(CancellationToken ct)
    {
        var tenantId = TenantId;
        var product = await ProductAsync(ct);
        await credit.EnsureAccountAsync(tenantId, ct);
        var account = await db.SmsAccounts.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.TenantId == tenantId, ct);
        var recent = await db.SmsMessages.AsNoTracking().Where(m => m.TenantId == tenantId).OrderByDescending(m => m.CreatedAt).Take(30)
            .Select(m => new SmsMessageDto(m.Id, m.Type, m.To, m.Text, m.Pages, m.CostMinor, m.ChargedMinor, m.Status, m.Error, m.CreatedAt, m.SentAt))
            .ToListAsync(ct);
        var ledger = await db.SmsLedger.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenantId).OrderByDescending(l => l.CreatedAt).Take(30)
            .Select(l => new SmsLedgerDto(l.Id, l.Kind, l.AmountMinor, l.BalanceAfterMinor, l.Note, l.CreatedAt)).ToListAsync(ct);
        return new SmsOverviewDto(options.Enabled, account.BalanceMinor, account.Currency, options.PriceMinor, account.BalanceMinor / options.PriceMinor,
            account.BalanceMinor < options.LowBalanceMinor, options.MinTopUpMinor, options.MaxTopUpMinor,
            SmsRules.TypesFor(product).Select(t => new SmsTypeDto(t, SmsRules.Label(t), SmsRules.IsOn(account, t))).ToList(), recent, ledger);
    }

    /// <summary>Switches each kind of text this product offers on or off (the listed ones on, the rest off).</summary>
    public async Task<SmsOverviewDto> SaveSettingsAsync(SaveSmsSettingsRequest r, CancellationToken ct)
    {
        if (r.EnabledTypes is null) throw BadRequestException.Field("enabledTypes", "List the kinds of text to switch on (an empty list switches them all off).");
        var offered = SmsRules.TypesFor(await ProductAsync(ct));
        var stray = r.EnabledTypes.Where(t => !offered.Contains(t)).ToList();
        if (stray.Count > 0) throw BadRequestException.Field("enabledTypes", $"{SmsRules.Label(stray[0])} aren't offered for this product.");
        var tenantId = TenantId;
        await credit.EnsureAccountAsync(tenantId, ct);
        bool On(SmsType t) => r.EnabledTypes.Contains(t);
        var now = clock.GetUtcNow();
        await db.SmsAccounts.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.AppointmentReminders, On(SmsType.AppointmentReminder))
            .SetProperty(a => a.AbsenceAlerts, On(SmsType.AbsenceAlert))
            .SetProperty(a => a.OrderUpdates, On(SmsType.OrderUpdate))
            .SetProperty(a => a.UpdatedAt, now), ct);
        return await GetAsync(ct);
    }

    public async Task<Paged<SmsMessageDto>> MessagesAsync(int page, CancellationToken ct)
    {
        var tenantId = TenantId;
        page = Math.Max(1, page);
        var q = db.SmsMessages.AsNoTracking().Where(m => m.TenantId == tenantId);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.CreatedAt).Skip((page - 1) * 50).Take(50)
            .Select(m => new SmsMessageDto(m.Id, m.Type, m.To, m.Text, m.Pages, m.CostMinor, m.ChargedMinor, m.Status, m.Error, m.CreatedAt, m.SentAt))
            .ToListAsync(ct);
        return new Paged<SmsMessageDto>(items, page, 50, total);
    }

    /// <summary>Starts an online payment for <paramref name="r"/>'s amount of credit. Refused (503) while SMS or online payment is off.</summary>
    public async Task<SmsPurchaseStartDto> BuyAsync(BuySmsCreditRequest r, CancellationToken ct)
    {
        if (!options.Enabled) throw new ServiceUnavailableException(OffMessage);
        if (await db.IsDemoAsync(TenantId, ct)) throw new ConflictException(DemoRules.SmsRefused, "demo_business");
        var product = await ProductAsync(ct);
        if (SmsRules.TypesFor(product).Count == 0) throw new ConflictException(NotOffered, "sms_not_offered");
        if (r.AmountMinor < options.MinTopUpMinor || r.AmountMinor > options.MaxTopUpMinor)
            throw BadRequestException.Field("amountMinor",
                $"Buy between {Money.Format(options.MinTopUpMinor, "NGN")} and {Money.Format(options.MaxTopUpMinor, "NGN")} of credit.");
        var gateway = await gateways.ForCheckoutAsync(ct);
        var me = user.UserId ?? throw new ForbiddenException();
        var purchase = new SmsPurchase { AmountMinor = r.AmountMinor, Currency = "NGN", Reference = "", Provider = gateway.Name, BuyerUserId = me };
        purchase.Reference = $"sms_{purchase.Id:N}";
        db.SmsPurchases.Add(purchase);
        await db.SaveChangesAsync(ct);
        var email = await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstAsync(ct);
        var business = await db.Tenants.Where(t => t.Id == TenantId).Select(t => t.Name).FirstAsync(ct);
        var page = $"{urls.Web(product)}{SmsRules.SettingsPath(product)}";
        var url = await gateway.InitializeAsync(new PaymentInit(email!, purchase.AmountMinor, purchase.Currency, purchase.Reference,
            SalesGateways.ReturnUrl(gateway, page, purchase.Reference),
            new()
            {
                ["smsCredit"] = Money.Format(purchase.AmountMinor, "NGN"), ["tenantId"] = TenantId.ToString(),
                ["productName"] = $"{Products.Brand(product)} SMS credit", ["productDescription"] = business,
            }), ct);
        return new SmsPurchaseStartDto(purchase.Id, url, purchase.AmountMinor);
    }

    /// <summary>The return page's check: asks the provider that took the payment and adds the credit when it was paid.</summary>
    public async Task<SmsPurchaseDto> VerifyAsync(VerifySmsPurchaseRequest r, CancellationToken ct)
    {
        var reference = r.Reference?.Trim() ?? "";
        var purchase = await db.SmsPurchases.AsNoTracking().FirstOrDefaultAsync(p => p.Reference == reference, ct) ?? throw new NotFoundException("Purchase");
        if (purchase.Status == SmsPurchaseStatus.Pending && await gateways.PaidAsync(purchase.Provider, purchase.Reference, ct) is { } charge)
            await ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
        var p = await db.SmsPurchases.AsNoTracking().FirstAsync(x => x.Id == purchase.Id, ct);
        return new SmsPurchaseDto(p.Id, p.Reference, p.AmountMinor, p.Status, p.CreatedAt, p.PaidAt);
    }

    /// <summary>
    /// Adds bought credit (return page, webhook or re-check). The status flip is one conditional update, so racing confirmations add the
    /// credit once, in the same transaction as the credit. The amount and currency must match; a mismatch is reported to Finance once.
    /// </summary>
    public async Task ConfirmAsync(string reference, long amountMinor, string currency, CancellationToken ct)
    {
        var purchase = await db.SmsPurchases.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(p => p.Reference == reference, ct);
        if (purchase is null || purchase.Status != SmsPurchaseStatus.Pending) return;
        if (amountMinor != purchase.AmountMinor || !string.Equals(currency, purchase.Currency, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("SMS credit {Reference}: paid {Amount} {Currency}, expected {Total} {Expected}", reference, amountMinor, currency,
                purchase.AmountMinor, purchase.Currency);
            var now0 = clock.GetUtcNow();
            if (await db.SmsPurchases.IgnoreQueryFilters().Where(p => p.Id == purchase.Id && p.MismatchAlertedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.MismatchAlertedAt, now0), ct) == 0) return;
            var business = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == purchase.TenantId).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? "a business";
            await finance.QueueAsync("payments.mismatch", new()
            {
                ["kind"] = "SMS credit", ["listing"] = business, ["paid"] = Money.Format(amountMinor, currency.ToUpperInvariant()),
                ["expected"] = Money.Format(purchase.AmountMinor, purchase.Currency), ["reference"] = reference,
            }, ct);
            await db.SaveChangesAsync(ct);
            return;
        }
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.SmsPurchases.IgnoreQueryFilters().Where(p => p.Id == purchase.Id && p.Status == SmsPurchaseStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, SmsPurchaseStatus.Paid).SetProperty(p => p.PaidAt, now).SetProperty(p => p.UpdatedAt, now), ct);
        if (claimed == 0) return;
        await credit.MoveAsync(purchase.TenantId, purchase.AmountMinor, SmsLedgerKind.TopUp, ct, purchaseId: purchase.Id, note: reference);
        await tx.CommitAsync(ct);
    }
}

public sealed record SmsTotalsDto(int Sent, int Failed, int Refused, int Expired, int Queued, int Pages, long ChargedMinor, int SignInCodes);
public sealed record SmsAdminOverviewDto(bool Enabled, string Provider, string SenderId, string Channel, long PriceMinor, SmsProviderBalance? ProviderBalance,
    string? ProviderBalanceError, SmsTotalsDto Last30Days, SmsTotalsDto AllTime, long CreditHeldMinor, long TopUpsLast30DaysMinor);
public sealed record SmsBusinessDto(Guid TenantId, string Name, string Product, long BalanceMinor, IReadOnlyList<SmsType> EnabledTypes, int SentLast30Days,
    DateTimeOffset? LastTopUpAt);
public sealed record SmsAdjustRequest(long AmountMinor, string? Reason);

/// <summary>The admin console's SMS page: the provider's balance, what was sent, every business's credit, and Finance's adjustments.</summary>
public sealed class SmsAdminService(IAppDbContext db, SmsOptions options, ISmsSender sender, SmsCredit credit, PlatformAudit audit, ICurrentUser user,
    TimeProvider clock, ILogger<SmsAdminService> logger)
{
    public const long MaxAdjustMinor = 100_000_000;

    public async Task<SmsAdminOverviewDto> GetAsync(CancellationToken ct)
    {
        SmsProviderBalance? balance = null;
        string? error = null;
        try
        {
            balance = await sender.BalanceAsync(ct);
            if (balance is null) error = $"{sender.Name} didn't give a balance.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "SMS provider balance could not be read");
            error = $"{sender.Name} couldn't be asked: {ex.Message}";
        }
        var since = clock.GetUtcNow().AddDays(-30);
        var held = await db.SmsAccounts.IgnoreQueryFilters().SumAsync(a => (long?)a.BalanceMinor, ct) ?? 0;
        var topUps = await db.SmsLedger.IgnoreQueryFilters().Where(l => l.Kind == SmsLedgerKind.TopUp && l.CreatedAt >= since).SumAsync(l => (long?)l.AmountMinor, ct) ?? 0;
        return new SmsAdminOverviewDto(options.Enabled, options.Provider, options.SenderId, options.Channel, options.PriceMinor, balance, error,
            await TotalsAsync(db.SmsMessages.Where(m => m.CreatedAt >= since), ct), await TotalsAsync(db.SmsMessages, ct), held, topUps);
    }

    private static async Task<SmsTotalsDto> TotalsAsync(IQueryable<SmsMessage> q, CancellationToken ct)
    {
        var rows = await q.GroupBy(m => new { m.Status, Code = m.Type == SmsType.SignInCode })
            .Select(g => new { g.Key.Status, g.Key.Code, Count = g.Count(), Pages = g.Sum(m => m.Pages), Charged = g.Sum(m => m.ChargedMinor) }).ToListAsync(ct);
        int N(SmsStatus s) => rows.Where(r => r.Status == s).Sum(r => r.Count);
        var sent = rows.Where(r => r.Status == SmsStatus.Sent).ToList();
        return new SmsTotalsDto(N(SmsStatus.Sent), N(SmsStatus.Failed), N(SmsStatus.Refused), N(SmsStatus.Expired), N(SmsStatus.Queued) + N(SmsStatus.Sending),
            sent.Sum(r => r.Pages), sent.Sum(r => r.Charged), sent.Where(r => r.Code).Sum(r => r.Count));
    }

    public async Task<Paged<SmsBusinessDto>> BusinessesAsync(string? q, int page, CancellationToken ct)
    {
        page = Math.Max(1, page);
        var since = clock.GetUtcNow().AddDays(-30);
        var query = from a in db.SmsAccounts.IgnoreQueryFilters().AsNoTracking()
                    join t in db.Tenants.IgnoreQueryFilters().AsNoTracking() on a.TenantId equals t.Id
                    where !t.IsDemo
                    select new { a, t };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(x => x.t.Name.ToLower().Contains(term) || x.t.Slug.ToLower().Contains(term));
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.a.BalanceMinor).ThenBy(x => x.t.Name).Skip((page - 1) * 50).Take(50)
            .Select(x => new
            {
                x.t.Id, x.t.Name, x.t.Product, x.a.BalanceMinor, x.a.AppointmentReminders, x.a.AbsenceAlerts, x.a.OrderUpdates,
                Sent = db.SmsMessages.Count(m => m.TenantId == x.t.Id && m.Status == SmsStatus.Sent && m.CreatedAt >= since),
                LastTopUp = db.SmsLedger.IgnoreQueryFilters().Where(l => l.TenantId == x.t.Id && l.Kind == SmsLedgerKind.TopUp).Max(l => (DateTimeOffset?)l.CreatedAt),
            }).ToListAsync(ct);
        return new Paged<SmsBusinessDto>(rows.Select(r => new SmsBusinessDto(r.Id, r.Name, r.Product, r.BalanceMinor,
            new[] { (r.AppointmentReminders, SmsType.AppointmentReminder), (r.AbsenceAlerts, SmsType.AbsenceAlert), (r.OrderUpdates, SmsType.OrderUpdate) }
                .Where(x => x.Item1).Select(x => x.Item2).ToList(), r.Sent, r.LastTopUp)).ToList(), page, 50, total);
    }

    public async Task<IReadOnlyList<SmsLedgerDto>> LedgerAsync(Guid tenantId, CancellationToken ct) =>
        await db.SmsLedger.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenantId).OrderByDescending(l => l.CreatedAt).Take(100)
            .Select(l => new SmsLedgerDto(l.Id, l.Kind, l.AmountMinor, l.BalanceAfterMinor, l.Note, l.CreatedAt)).ToListAsync(ct);

    /// <summary>
    /// Finance adds (positive) or takes back (negative) credit, with a reason: one ledger row naming the admin and an audit row, in one
    /// transaction. A take-back that would leave the balance below zero is refused (409).
    /// </summary>
    public async Task<SmsLedgerDto> AdjustAsync(Guid tenantId, SmsAdjustRequest r, CancellationToken ct)
    {
        var reason = Reasons.Require(r.Reason);
        if (r.AmountMinor == 0 || Math.Abs(r.AmountMinor) > MaxAdjustMinor)
            throw BadRequestException.Field("amountMinor", $"Enter an amount other than 0, up to {Money.Format(MaxAdjustMinor, "NGN")} either way.");
        if (!await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == tenantId, ct)) throw new NotFoundException("Business");
        if (await db.IsDemoAsync(tenantId, ct)) throw new ConflictException(DemoRules.SmsRefused, "demo_business");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var balance = await credit.MoveAsync(tenantId, r.AmountMinor, SmsLedgerKind.Adjustment, ct, actorUserId: user.UserId, note: reason)
            ?? throw new ConflictException("That would take the business's SMS credit below zero.", "sms_credit_negative");
        audit.Log("sms.credit_adjusted", nameof(SmsAccount), tenantId.ToString(), tenantId,
            before: new { balanceMinor = balance - r.AmountMinor }, after: new { balanceMinor = balance, amountMinor = r.AmountMinor, reason });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await LedgerAsync(tenantId, ct))[0];
    }
}
