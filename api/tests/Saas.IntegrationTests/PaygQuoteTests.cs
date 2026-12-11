using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Care;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go: what a period costs and how long it runs.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PaygQuoteTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Lagos = TimeSpan.FromHours(1);

    private async Task<PaygQuote> QuoteAsync(Guid tenantId, string product, PaygPlaces? wanted, DateTimeOffset now)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PaygService>().QuoteAsync(tenantId, product, wanted, now, Ct);
    }

    /// <summary>Makes the school's current term end on <paramref name="end"/> (creating one when there is none); null: no current term.</summary>
    private Task SetCurrentTermAsync(Guid tenantId, DateOnly? end) => api.WithDbAsync(async db =>
    {
        var terms = await db.Terms.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.IsCurrent).ToListAsync(Ct);
        if (end is null)
        {
            foreach (var t in terms) t.IsCurrent = false;
            return await db.SaveChangesAsync(Ct);
        }
        if (terms.Count > 0)
        {
            terms[0].EndDate = end.Value;
            terms[0].StartDate = end.Value.AddMonths(-3);
            return await db.SaveChangesAsync(Ct);
        }
        var session = new AcademicSession { TenantId = tenantId, Name = $"S-{Guid.NewGuid():N}"[..12], StartDate = end.Value.AddMonths(-8), EndDate = end.Value.AddMonths(4) };
        db.AcademicSessions.Add(session);
        db.Terms.Add(new Term { TenantId = tenantId, SessionId = session.Id, Number = 1, Name = "First term", StartDate = end.Value.AddMonths(-3), EndDate = end.Value, IsCurrent = true });
        return await db.SaveChangesAsync(Ct);
    });

    private static DateOnly LagosDate(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Lagos).DateTime);

    [Fact]
    public async Task School_quote_is_places_times_prices_to_the_term_end()
    {
        var school = await new SchoolKit(api).SchoolAsync("Quote Academy");
        var now = DateTimeOffset.UtcNow;
        var termEnd = LagosDate(now).AddDays(60);
        await SetCurrentTermAsync(school.TenantId, termEnd);

        var quote = await QuoteAsync(school.TenantId, Products.School, new PaygPlaces(300, 25, null), now);

        Assert.Equal([(PaygUnits.Students, 300, 50_000L, 15_000_000L), (PaygUnits.Staff, 25, 200_000L, 5_000_000L)],
            quote.Lines.Select(l => (l.Unit, l.Places, l.UnitPriceMinor, l.AmountMinor)));
        Assert.Equal(20_000_000, quote.TotalMinor);
        Assert.Equal(new DateTimeOffset(termEnd.ToDateTime(new TimeOnly(23, 59, 59)), Lagos), quote.PeriodEnd); // same instant, any offset
        Assert.Equal(now, quote.PeriodStart);
        Assert.False(quote.FallbackPeriod);
        Assert.Equal(50_000, quote.UnitPrices[PaygUnits.Students]);
    }

    [Fact]
    public async Task Minimum_applies()
    {
        var school = await new SchoolKit(api).SchoolAsync("Quote Minimum");
        var quote = await QuoteAsync(school.TenantId, Products.School, new PaygPlaces(5, 1, null), DateTimeOffset.UtcNow);
        Assert.Equal(5 * 50_000 + 200_000, quote.Lines.Sum(l => l.AmountMinor));
        Assert.Equal(1_000_000, quote.MinimumMinor);
        Assert.Equal(1_000_000, quote.TotalMinor);
    }

    [Fact]
    public async Task No_current_term_or_a_term_ending_within_14_days_gives_4_months()
    {
        var school = await new SchoolKit(api).SchoolAsync("Quote Fallback");
        var now = DateTimeOffset.UtcNow;

        await SetCurrentTermAsync(school.TenantId, null);
        var none = await QuoteAsync(school.TenantId, Products.School, null, now);
        Assert.True(none.FallbackPeriod);
        Assert.Equal(now.AddMonths(4), none.PeriodEnd);

        await SetCurrentTermAsync(school.TenantId, LagosDate(now).AddDays(10));
        var soon = await QuoteAsync(school.TenantId, Products.School, null, now);
        Assert.True(soon.FallbackPeriod);
        Assert.Equal(now.AddMonths(4), soon.PeriodEnd);

        await SetCurrentTermAsync(school.TenantId, LagosDate(now).AddDays(-1)); // ended yesterday, still marked current
        var ended = await QuoteAsync(school.TenantId, Products.School, null, now);
        Assert.True(ended.FallbackPeriod);
        Assert.Equal(now.AddMonths(4), ended.PeriodEnd);
    }

    [Fact]
    public async Task Wanted_places_below_the_count_are_raised_to_the_count()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Quote Raise");
        var classId = await kit.ClassAsync(school);
        foreach (var name in new[] { "Ada", "Bola", "Chidi" }) await kit.StudentAsync(school, classId, name);

        var quote = await QuoteAsync(school.TenantId, Products.School, new PaygPlaces(1, 0, null), DateTimeOffset.UtcNow);
        Assert.Equal(3, quote.Lines.Single(l => l.Unit == PaygUnits.Students).Places);
        Assert.Equal(0, quote.Lines.Single(l => l.Unit == PaygUnits.Staff).Places);

        var counted = await QuoteAsync(school.TenantId, Products.School, null, DateTimeOffset.UtcNow);
        Assert.Equal(3, counted.Lines.Single(l => l.Unit == PaygUnits.Students).Places);
    }

    [Fact]
    public async Task Special_rate_wins()
    {
        var school = await new SchoolKit(api).SchoolAsync("Quote Special");
        var owner = await new SchoolKit(api).OwnerIdAsync(school);
        await api.WithDbAsync(async db =>
        {
            db.PaygRates.Add(new PaygRate
            {
                TenantId = school.TenantId, Product = Products.School, UnitPrices = new() { [PaygUnits.Students] = 30_000, [PaygUnits.Staff] = 150_000 },
                MinimumMinor = 200_000, SetByUserId = owner,
            });
            return await db.SaveChangesAsync(Ct);
        });

        var quote = await QuoteAsync(school.TenantId, Products.School, new PaygPlaces(5, 1, null), DateTimeOffset.UtcNow);
        Assert.Equal(30_000, quote.Lines.Single(l => l.Unit == PaygUnits.Students).UnitPriceMinor);
        Assert.Equal(200_000, quote.MinimumMinor);
        Assert.Equal(5 * 30_000 + 150_000, quote.TotalMinor);
    }

    private async Task SeeAsync(CareKit.Clinic clinic, IEnumerable<Guid> patients, DateTimeOffset at) => await api.WithDbAsync(async db =>
    {
        foreach (var p in patients) db.Visits.Add(new Visit { TenantId = clinic.TenantId, PatientId = p, ArrivedAt = at });
        return await db.SaveChangesAsync(Ct);
    });

    private async Task<List<Guid>> PatientsAsync(CareKit kit, CareKit.Clinic clinic, int n)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < n; i++) ids.Add((await kit.PatientAsync(clinic, $"Pat{i}")).GetProperty("id").GetGuid());
        return ids;
    }

    [Fact]
    public async Task Care_quote_prefills_the_patient_allowance_from_last_month()
    {
        var kit = new CareKit(api);
        var now = DateTimeOffset.UtcNow;
        var firstOfThisMonth = new DateTimeOffset(LagosDate(now).Year, LagosDate(now).Month, 1, 0, 0, 0, Lagos).ToUniversalTime();

        var quiet = await kit.ClinicAsync("Quote Quiet Clinic");
        var empty = await QuoteAsync(quiet.TenantId, Products.Care, null, now);
        Assert.Equal(1, empty.Lines.Single(l => l.Unit == PaygUnits.Patients).Places);
        Assert.Equal(now.AddMonths(1), empty.PeriodEnd);
        Assert.False(empty.FallbackPeriod);

        var busy = await kit.ClinicAsync("Quote Busy Clinic");
        var ids = await PatientsAsync(kit, busy, 4);
        await SeeAsync(busy, ids.Take(3), firstOfThisMonth.AddDays(-3)); // last month
        await SeeAsync(busy, ids.Skip(3), firstOfThisMonth.AddMonths(-2)); // two months ago: not counted
        var quote = await QuoteAsync(busy.TenantId, Products.Care, null, now);
        var patients = quote.Lines.Single(l => l.Unit == PaygUnits.Patients);
        Assert.Equal(3, patients.Places);
        Assert.Equal(10_000, patients.UnitPriceMinor);

        var chosen = await QuoteAsync(busy.TenantId, Products.Care, new PaygPlaces(null, null, 50), now);
        Assert.Equal(50, chosen.Lines.Single(l => l.Unit == PaygUnits.Patients).Places);
    }

    [Fact]
    public async Task Care_overage_from_an_ended_unsettled_month_is_added()
    {
        var kit = new CareKit(api);
        var clinic = await kit.ClinicAsync("Quote Overage Clinic");
        var ids = await PatientsAsync(kit, clinic, 3);
        var now = DateTimeOffset.UtcNow;
        var start = now.AddDays(-40);
        var end = now.AddDays(-10);
        var subId = await api.WithDbAsync(async db =>
        {
            var plan = await db.Plans.FirstAsync(p => p.Product == Products.Care && p.Code == PaygUnits.PlanCode, Ct);
            var sub = new Subscription
            {
                TenantId = clinic.TenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = start, CurrentPeriodEnd = end,
                PriceMinor = 1_000_000, Currency = "NGN", Limits = new() { [PaygUnits.Patients] = 1, [PaygUnits.Staff] = 1 },
                UnitPrices = new() { [PaygUnits.Patients] = 10_000, [PaygUnits.Staff] = 200_000 }, Features = [],
            };
            db.Subscriptions.Add(sub);
            await db.SaveChangesAsync(Ct);
            return sub.Id;
        });
        await SeeAsync(clinic, ids, start.AddDays(5));

        var quote = await QuoteAsync(clinic.TenantId, Products.Care, null, now);
        Assert.Equal(2, quote.OveragePatients);
        Assert.Equal(20_000, quote.OverageMinor);
        Assert.Equal([subId], quote.OverageFromSubscriptionIds);
        Assert.Equal(Math.Max(quote.Lines.Sum(l => l.AmountMinor) + 20_000, quote.MinimumMinor), quote.TotalMinor);

        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.Id == subId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.OverageSettledAt, now), Ct));
        var settled = await QuoteAsync(clinic.TenantId, Products.Care, null, now);
        Assert.Equal(0, settled.OverageMinor);
        Assert.Empty(settled.OverageFromSubscriptionIds);
    }

    [Fact]
    public async Task Early_renewal_starts_when_the_running_period_ends()
    {
        var clinic = await new CareKit(api).ClinicAsync("Quote Early Renewal");
        var now = DateTimeOffset.UtcNow;
        var runningEnd = DateTimeOffset.FromUnixTimeSeconds(now.AddDays(5).ToUnixTimeSeconds()); // whole seconds: the database keeps microseconds
        await api.WithDbAsync(async db =>
        {
            var plan = await db.Plans.FirstAsync(p => p.Product == Products.Care && p.Code == PaygUnits.PlanCode, Ct);
            db.Subscriptions.Add(new Subscription
            {
                TenantId = clinic.TenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = now.AddDays(-25), CurrentPeriodEnd = runningEnd,
                PriceMinor = 1_000_000, Currency = "NGN", Limits = new() { [PaygUnits.Patients] = 5, [PaygUnits.Staff] = 1 },
                UnitPrices = new() { [PaygUnits.Patients] = 10_000, [PaygUnits.Staff] = 200_000 }, Features = [],
            });
            return await db.SaveChangesAsync(Ct);
        });

        var quote = await QuoteAsync(clinic.TenantId, Products.Care, null, now);
        Assert.Equal(runningEnd, quote.PeriodStart);
        Assert.Equal(runningEnd.AddMonths(1), quote.PeriodEnd);
    }
}
