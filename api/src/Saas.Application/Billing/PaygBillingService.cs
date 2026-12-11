using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Application.Platform;

namespace Saas.Application.Billing;

/// <summary>A running pay-as-you-go period: places paid (staff without the owner) against people now, and CareLink patients over the allowance.</summary>
public sealed record PaygRunningDto(Guid SubscriptionId, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, Dictionary<string, long> Paid,
    Dictionary<string, long> UnitPrices, Headcount Used, int PatientsOver);

public sealed record PaygStatusDto(bool Enabled, PaygQuote Quote, PaygRunningDto? Running);

/// <summary>A pay-as-you-go purchase or top-up; for a bank transfer, the reference the page showed.</summary>
public sealed record PaygPurchaseRequest(int? Students, int? Staff, int? Patients, string? Reference = null)
{
    public PaygPlaces Places => new(Students, Staff, Patients);
}

/// <summary>The business side of pay as you go: its status, buying a period and topping up places (online or by bank transfer).</summary>
public sealed class PaygBillingService(IAppDbContext db, ITenantContext tenant, PaygService payg, HeadcountService headcount, BillingService billing,
    TimeProvider clock)
{
    private async Task<(Guid TenantId, string Product)> BusinessAsync(CancellationToken ct)
    {
        var tenantId = tenant.TenantId ?? throw new ForbiddenException();
        var product = await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.Product).FirstAsync(ct);
        if (!PaygService.Supports(product)) throw new BadRequestException("Pay as you go is for SchoolLink and CareLink.");
        return (tenantId, product);
    }

    public async Task<PaygStatusDto> GetAsync(CancellationToken ct)
    {
        var (tenantId, product) = await BusinessAsync(ct);
        var now = clock.GetUtcNow();
        var plan = await payg.PlanAsync(product, ct) ?? throw new NotFoundException("Pay-as-you-go plan");
        var quote = await payg.QuoteAsync(tenantId, product, null, now, ct);
        var running = await payg.RunningAsync(tenantId, product, now, ct);
        return new PaygStatusDto(!plan.IsHidden, quote, running is null ? null : await RunningDtoAsync(running, now, ct));
    }

    public async Task<PaygRunningDto> RunningDtoAsync(Subscription s, DateTimeOffset now, CancellationToken ct)
    {
        var limits = s.Limits ?? [];
        var paid = new Dictionary<string, long>();
        foreach (var unit in PaygUnits.For(s.Plan?.Product ?? ""))
            paid[unit] = unit == PaygUnits.Staff ? PaygPayment.StaffPlaces(limits.GetValueOrDefault(unit)) : limits.GetValueOrDefault(unit);
        var end = s.CurrentPeriodEnd ?? now;
        var used = await headcount.CountAsync(s.TenantId, s.Plan!.Product, s.CurrentPeriodStart, now < end ? now : end, ct);
        var over = paid.TryGetValue(PaygUnits.Patients, out var allowance) ? (int)Math.Max(0, used.PatientsSeen - allowance) : 0;
        return new PaygRunningDto(s.Id, s.CurrentPeriodStart, end, paid, new Dictionary<string, long>(s.UnitPrices ?? []), used, over);
    }

    private async Task<(Plan Plan, long Amount, Dictionary<string, string> Metadata)> PeriodAsync(PaygPlaces wanted, CancellationToken ct)
    {
        var (tenantId, product) = await BusinessAsync(ct);
        if (await db.IsDemoAsync(tenantId, ct)) throw new ConflictException(DemoRules.BillingRefused, "demo_business");
        var plan = await payg.PlanAsync(product, ct) ?? throw new NotFoundException("Pay-as-you-go plan");
        if (plan.IsHidden) throw new ConflictException("Pay as you go isn't available right now. Choose a plan instead.", "payg_off");
        if (wanted.Students < 0 || wanted.Staff < 0 || wanted.Patients < 0) throw new BadRequestException("Places can't be negative.");
        var quote = await payg.QuoteAsync(tenantId, product, wanted, clock.GetUtcNow(), ct);
        var metadata = Base(plan, PaygPayment.Start);
        foreach (var line in quote.Lines)
        {
            metadata[PaygPayment.PlacesKey(line.Unit)] = line.Places.ToString(CultureInfo.InvariantCulture);
        }
        foreach (var (unit, price) in quote.UnitPrices) metadata[PaygPayment.UnitKey(unit)] = price.ToString(CultureInfo.InvariantCulture);
        metadata[PaygPayment.PeriodStartKey] = PaygPayment.Time(quote.PeriodStart);
        metadata[PaygPayment.PeriodEndKey] = PaygPayment.Time(quote.PeriodEnd);
        if (product == Products.School && !quote.FallbackPeriod) metadata[PaygPayment.TermBoundKey] = "true";
        if (quote.OverageFromSubscriptionIds.Count > 0) metadata[PaygPayment.OverageSubsKey] = string.Join(',', quote.OverageFromSubscriptionIds);
        if (quote.OverageMinor > 0) metadata["overageMinor"] = quote.OverageMinor.ToString(CultureInfo.InvariantCulture);
        return (plan, quote.TotalMinor, metadata);
    }

    private async Task<(Plan Plan, long Amount, Dictionary<string, string> Metadata)> TopUpAsync(PaygPlaces extra, CancellationToken ct)
    {
        var (tenantId, product) = await BusinessAsync(ct);
        if (await db.IsDemoAsync(tenantId, ct)) throw new ConflictException(DemoRules.BillingRefused, "demo_business");
        var running = await payg.RunningAsync(tenantId, product, clock.GetUtcNow(), ct)
            ?? throw new ConflictException("You don't have a pay-as-you-go period running. Pay for one first.", "payg_not_running");
        var asked = new Dictionary<string, int?> { [PaygUnits.Students] = extra.Students, [PaygUnits.Staff] = extra.Staff, [PaygUnits.Patients] = extra.Patients };
        var units = PaygUnits.For(product);
        if (asked.Values.Any(v => v < 0)) throw new BadRequestException("Places can't be negative.");
        if (asked.Any(a => a.Value > 0 && !units.Contains(a.Key))) throw new BadRequestException("Choose places this product charges for.");
        if (!asked.Any(a => a.Value > 0)) throw new BadRequestException("Choose how many places to add.");

        var prices = running.UnitPrices ?? [];
        var metadata = Base(running.Plan!, PaygPayment.TopUp);
        metadata[PaygPayment.SubscriptionKey] = running.Id.ToString();
        long amount = 0;
        foreach (var unit in units)
        {
            var count = asked.GetValueOrDefault(unit) ?? 0;
            if (count <= 0) continue;
            var price = prices.GetValueOrDefault(unit);
            amount += count * price;
            metadata[PaygPayment.PlacesKey(unit)] = count.ToString(CultureInfo.InvariantCulture);
            metadata[PaygPayment.UnitKey(unit)] = price.ToString(CultureInfo.InvariantCulture);
        }
        if (amount <= 0) throw new BadRequestException("Choose how many places to add.");
        return (running.Plan!, amount, metadata);
    }

    private static Dictionary<string, string> Base(Plan plan, string kind) => new()
    {
        ["planId"] = plan.Id.ToString(), ["planCode"] = plan.Code, ["planName"] = plan.Name, [PaygPayment.Kind] = kind,
    };

    public async Task<CheckoutResult> CheckoutAsync(PaygPurchaseRequest r, CancellationToken ct)
    {
        var (plan, amount, metadata) = await PeriodAsync(r.Places, ct);
        return await billing.CheckoutForAsync(plan, amount, metadata, ct);
    }

    public async Task<PendingTransferDto> TransferAsync(PaygPurchaseRequest r, CancellationToken ct)
    {
        var (plan, amount, metadata) = await PeriodAsync(r.Places, ct);
        return await billing.ClaimTransferForAsync(plan, amount, metadata, r.Reference, ct);
    }

    public async Task<CheckoutResult> TopUpCheckoutAsync(PaygPurchaseRequest r, CancellationToken ct)
    {
        var (plan, amount, metadata) = await TopUpAsync(r.Places, ct);
        return await billing.CheckoutForAsync(plan, amount, metadata, ct);
    }

    public async Task<PendingTransferDto> TopUpTransferAsync(PaygPurchaseRequest r, CancellationToken ct)
    {
        var (plan, amount, metadata) = await TopUpAsync(r.Places, ct);
        return await billing.ClaimTransferForAsync(plan, amount, metadata, r.Reference, ct);
    }
}
