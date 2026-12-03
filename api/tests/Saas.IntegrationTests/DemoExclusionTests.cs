using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Application.Sms;
using Saas.Domain.Core;
using Saas.Infrastructure.Notifications;

namespace Saas.IntegrationTests;

/// <summary>
/// A demo business (Tenant.IsDemo) stays out of the platform's money and revenue views, the report builder, email campaigns, SMS, plan
/// billing and reminders, and sends no email but sign-in codes. Each check compares the same real-vs-demo pair.
/// </summary>
[Collection(nameof(DemoCollection))]
public sealed class DemoExclusionTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private T Scoped<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    [Fact]
    public async Task A_demo_business_is_left_out_of_money_reports_campaigns_sms_billing_and_email()
    {
        var kit = new SchoolKit(api);
        var real = await kit.SchoolAsync("Exclusion Real School");
        var demo = await kit.SchoolAsync("Exclusion Demo School");
        try
        {
            await SetDemoAsync(demo.TenantId, true);

            // Overview: the demo school is not a business in the figures; plan payments of it are not money.
            OverviewDto before;
            using (var scope = api.Services.CreateScope()) before = await Scoped<PlatformOverviewService>(scope).GetAsync(Ct);
            var realPay = await PaymentAsync(real.TenantId, 1_234_500);
            var demoPay = await PaymentAsync(demo.TenantId, 9_876_500);
            using (var scope = api.Services.CreateScope())
            {
                var after = await Scoped<PlatformOverviewService>(scope).GetAsync(Ct);
                Assert.Equal(before.Products.Single(p => p.Product == "school").Businesses, after.Products.Single(p => p.Product == "school").Businesses);
                var money = await Scoped<PlatformMoneyService>(scope).PaymentsAsync("school", null, null, null, 1, 100, Ct);
                Assert.Contains(money.Items, p => p.Id == realPay);
                Assert.DoesNotContain(money.Items, p => p.Id == demoPay);

                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var report = await Scoped<PlatformReportService>(scope).RunAsync(new ReportDefinition(
                    [ReportMeasures.PaymentsAmount, ReportMeasures.Signups], ["school"], ReportPeriods.Day, today, today, false), Ct);
                var row = report.Rows.Single(r => r.Start == today);
                Assert.True(row.Values[ReportMeasures.PaymentsAmount] >= 1_234_500);
                Assert.True(row.Values[ReportMeasures.PaymentsAmount] < 9_876_500, "the demo payment is not counted");
                await SetDemoAsync(demo.TenantId, false);
                var withDemo = await Scoped<PlatformReportService>(scope).RunAsync(new ReportDefinition(
                    [ReportMeasures.PaymentsAmount, ReportMeasures.Signups], ["school"], ReportPeriods.Day, today, today, false), Ct);
                var realRow = withDemo.Rows.Single(r => r.Start == today);
                Assert.Equal(row.Values[ReportMeasures.PaymentsAmount] + 9_876_500, realRow.Values[ReportMeasures.PaymentsAmount]);
                Assert.Equal(row.Values[ReportMeasures.Signups] + 1, realRow.Values[ReportMeasures.Signups]);
                await SetDemoAsync(demo.TenantId, true);
            }

            // Campaigns: the demo school's owner is not in a SchoolLink audience.
            int Count(IServiceScope s) => Scoped<PlatformCampaignService>(s).CountAsync(new CampaignAudienceRequest(["school"], null, null, true), Ct).Result.Count;
            using (var scope = api.Services.CreateScope())
            {
                var demoCount = Count(scope);
                await SetDemoAsync(demo.TenantId, false);
                Assert.Equal(demoCount + 1, Count(scope));
                await SetDemoAsync(demo.TenantId, true);
            }

            // SMS: no texts queued, no credit adjusted, not listed among SMS businesses.
            await api.WithDbAsync(async db =>
            {
                db.SmsAccounts.AddRange(
                    new SmsAccount { TenantId = real.TenantId, BalanceMinor = 1_000_000, AbsenceAlerts = true },
                    new SmsAccount { TenantId = demo.TenantId, BalanceMinor = 1_000_000, AbsenceAlerts = true });
                return await db.SaveChangesAsync(Ct);
            });
            using (var scope = api.Services.CreateScope())
            {
                var outbox = ActivatorUtilities.CreateInstance<SmsOutbox>(scope.ServiceProvider, new SmsOptions { Enabled = true });
                Assert.True(await outbox.AbsenceAlertAsync(real.TenantId, "08031234567", "Ada", "Real", "today", Ct));
                Assert.False(await outbox.AbsenceAlertAsync(demo.TenantId, "08031234567", "Ada", "Demo", "today", Ct));
                var admin = Scoped<SmsAdminService>(scope);
                var ex = await Assert.ThrowsAsync<ConflictException>(() => admin.AdjustAsync(demo.TenantId, new SmsAdjustRequest(50_000, "Goodwill credit"), Ct));
                Assert.Equal(DemoRules.SmsRefused, ex.Message);
                var listed = await admin.BusinessesAsync("Exclusion", 1, Ct);
                Assert.Contains(listed.Items, b => b.TenantId == real.TenantId);
                Assert.DoesNotContain(listed.Items, b => b.TenantId == demo.TenantId);
            }

            // Plan billing: a demo business can't be charged or claim a transfer, and gets no "plan ends soon" reminder.
            var checkout = await demo.Owner.PostAsJsonAsync("/api/billing/checkout", new { planCode = "standard" }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, checkout.StatusCode);
            Assert.Contains("demo_business", await checkout.Content.ReadAsStringAsync(Ct));
            await api.WithDbAsync(async db =>
            {
                var standard = await db.Plans.FirstAsync(p => p.Product == "school" && p.Code == "standard", Ct);
                foreach (var t in new[] { real.TenantId, demo.TenantId })
                    db.Subscriptions.Add(new Subscription
                    {
                        TenantId = t, PlanId = standard.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = DateTimeOffset.UtcNow.AddDays(-100),
                        CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(2), Provider = "paystack",
                    });
                return await db.SaveChangesAsync(Ct);
            });
            using (var scope = api.Services.CreateScope()) await Scoped<PlanReminderJobs>(scope).RunOnceAsync(DateTimeOffset.UtcNow, Ct);
            Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "plan.ending" && n.TenantId == real.TenantId, Ct)));
            Assert.False(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "plan.ending" && n.TenantId == demo.TenantId, Ct)));

            // Email: a demo business's emails are suppressed except sign-in codes; .invalid addresses never get mail.
            var ids = await api.WithDbAsync(async db =>
            {
                Notification N(Guid? tenant, string template, string to) => new() { TenantId = tenant, TemplateKey = template, Recipient = to, Channel = NotificationChannel.Email, Payload = new() { ["code"] = "123456", ["name"] = "X" } };
                var rows = new[]
                {
                    N(demo.TenantId, "fees.reminder", "guysky19+parent01@gmail.com"), N(demo.TenantId, "otp", "guysky19+principal@gmail.com"),
                    N(null, "otp", "parent0001@demo.linksuite.invalid"), N(real.TenantId, "welcome", "real-owner@example.com"),
                };
                db.Notifications.AddRange(rows);
                await db.SaveChangesAsync(Ct);
                return rows.Select(r => r.Id).ToList();
            });
            var dispatcher = ActivatorUtilities.CreateInstance<NotificationDispatcher>(api.Services);
            while (await api.WithDbAsync(db => db.Notifications.AnyAsync(n => ids.Contains(n.Id) && n.Status == NotificationStatus.Pending, Ct)))
                await dispatcher.SendBatchAsync(Ct);
            var statuses = await api.WithDbAsync(db => db.Notifications.Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Status, Ct));
            Assert.Equal([NotificationStatus.Suppressed, NotificationStatus.Sent, NotificationStatus.Suppressed, NotificationStatus.Sent], ids.Select(i => statuses[i]).ToArray());
        }
        finally
        {
            await SetDemoAsync(demo.TenantId, false);
        }
    }

    private Task SetDemoAsync(Guid tenantId, bool demo) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, demo), Ct));

    private Task<Guid> PaymentAsync(Guid tenantId, long amount) => api.WithDbAsync(async db =>
    {
        var p = new Payment
        {
            TenantId = tenantId, AmountMinor = amount, Currency = "NGN", Provider = "paystack", ProviderRef = $"sub_demo_{Guid.NewGuid():N}",
            Purpose = "subscription", Status = PaymentStatus.Succeeded, PaidAt = DateTimeOffset.UtcNow,
        };
        db.Payments.Add(p);
        await db.SaveChangesAsync(Ct);
        return p.Id;
    });
}
