using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go: one hidden per-person plan per product (SchoolLink, CareLink), seeded with the spec's prices.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PaygModelTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Payg_plans_are_seeded_hidden_with_the_spec_prices()
    {
        var plans = await api.WithDbAsync(db => db.Plans.AsNoTracking().ToListAsync(Ct));

        var school = Assert.Single(plans, p => p.Product == Products.School && p.Code == PaygUnits.PlanCode);
        Assert.Equal(PlanPricing.PerPerson, school.Pricing);
        Assert.True(school.IsHidden);
        Assert.Equal(new Dictionary<string, long> { [LimitKeys.Students] = 50_000, [LimitKeys.TeamSeats] = 200_000 }, school.UnitPrices);
        Assert.Equal(1_000_000, school.MinimumMinor);
        Assert.Equal(0, school.PriceMinor);
        Assert.Equal(BillingInterval.Term, school.Interval);
        var premium = plans.Single(p => p.Product == Products.School && p.Code == "premium");
        Assert.Equal(premium.Features, school.Features);

        var care = Assert.Single(plans, p => p.Product == Products.Care && p.Code == PaygUnits.PlanCode);
        Assert.Equal(PlanPricing.PerPerson, care.Pricing);
        Assert.True(care.IsHidden);
        Assert.Equal(new Dictionary<string, long> { [LimitKeys.TeamSeats] = 200_000, [LimitKeys.Patients] = 10_000 }, care.UnitPrices);
        Assert.Equal(1_000_000, care.MinimumMinor);
        Assert.Equal(BillingInterval.Month, care.Interval);
        var hospital = plans.Single(p => p.Product == Products.Care && p.Code == "hospital");
        Assert.Equal(hospital.Features, care.Features);
    }

    [Fact]
    public async Task Existing_plans_are_fixed()
    {
        var plans = await api.WithDbAsync(db => db.Plans.AsNoTracking().Where(p => p.Code != PaygUnits.PlanCode).ToListAsync(Ct));
        Assert.NotEmpty(plans);
        Assert.All(plans, p => Assert.Equal(PlanPricing.Fixed, p.Pricing));
    }

    [Fact]
    public async Task A_business_has_at_most_one_special_rate_per_product()
    {
        var (_, auth) = await api.SignupAsync("PaygRateUnique");
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var userId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.UserId).FirstAsync(Ct));
        PaygRate Rate() => new()
        {
            TenantId = tenantId, Product = Products.School, UnitPrices = new() { [LimitKeys.Students] = 30_000 }, MinimumMinor = 0, SetByUserId = userId,
        };
        await api.WithDbAsync(async db => { db.PaygRates.Add(Rate()); return await db.SaveChangesAsync(Ct); });
        await Assert.ThrowsAsync<DbUpdateException>(() => api.WithDbAsync(async db => { db.PaygRates.Add(Rate()); return await db.SaveChangesAsync(Ct); }));
    }
}
