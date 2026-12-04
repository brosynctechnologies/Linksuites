using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Application.Invoices;
using Saas.Domain.Core;
using Saas.Domain.Invoices;
using Saas.Infrastructure.Notifications;

namespace Saas.IntegrationTests;

/// <summary>The InvoiceLink demo seeder: what it makes, its logins, its numbers adding up, running it again, removing it, and refusals.</summary>
[Collection(nameof(DemoCollection))]
public sealed class InvoiceDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Invoices_seed_makes_a_busy_studio_whose_numbers_add_up_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        // A real InvoiceLink business, which removal must leave alone.
        var (_, realAuth) = await api.SignupInvoicesAsync("RealInvoicer");
        var realId = realAuth.GetProperty("tenant").GetProperty("id").GetGuid();

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "invoices");
        output.WriteLine($"invoices seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        var tenantId = Assert.Single(seeded.TenantIds);

        var tenant = await api.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Id == tenantId, Ct));
        Assert.True(tenant.IsDemo && tenant.DemoSeededAt != null && tenant.Product == "invoices" && tenant.DemoKey == "invoices:main");
        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).SingleAsync(s => s.TenantId == tenantId, Ct));
        Assert.True(sub.Plan!.Code == "business" && sub.CurrentPeriodEnd == null && sub.Provider == "comp" && sub.Status == SubscriptionStatus.Active);

        // The business profile: letterhead, a premium design, brand images where the upload path keeps them, reminders on.
        var business = await api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().SingleAsync(b => b.TenantId == tenantId, Ct));
        Assert.True(InvoiceTemplates.IsPremium(business.DefaultTemplate));
        Assert.True(business.ShowSignature && business.RemindersEnabled && business.Currency == "NGN");
        Assert.False(string.IsNullOrEmpty(business.LogoUrl) || string.IsNullOrEmpty(business.SignatureImageUrl) || string.IsNullOrEmpty(business.StampImageUrl));
        Assert.Null(business.PaystackSecretKeyProtected);
        var files = await api.WithDbAsync(db => db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId).ToListAsync(Ct));
        Assert.Contains(files, f => f.Purpose == "business-logo" && f.Url == business.LogoUrl);
        Assert.Contains(files, f => f.Purpose == "business-signature" && f.Url == business.SignatureImageUrl);
        Assert.Contains(files, f => f.Purpose == "business-stamp" && f.Url == business.StampImageUrl);

        var counts = await Counts(tenantId);
        output.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key}={c.Value}")));
        Assert.InRange(counts["clients"], 55, 65);
        Assert.True(counts["foreign clients"] >= 3);
        Assert.InRange(counts["invoices"], 140, 170);
        foreach (var state in new[] { "Draft", "Sent", "Viewed", "PartiallyPaid", "Paid", "Overdue", "Void" })
            Assert.True(counts[$"shown {state}"] >= 2, $"invoices shown {state}: {counts[$"shown {state}"]}");
        Assert.True(counts["shown Paid"] >= 60);
        Assert.True(counts["overdue part paid"] >= 1);
        Assert.True(counts["USD invoices"] >= 3 && counts["GBP invoices"] >= 3 && counts["EUR invoices"] >= 3);
        Assert.True(counts["NGN invoices"] > counts["invoices"] * 2 / 3);
        Assert.True(counts["discounted lines"] >= 10 && counts["taxed lines"] >= 50);
        Assert.True(counts["payments"] >= 100);
        Assert.True(counts["quotes"] >= 25);
        foreach (var state in new[] { "Draft", "Sent", "Accepted", "Declined", "Converted", "Expired" })
            Assert.True(counts[$"quote {state}"] >= 2, $"quotes shown {state}: {counts[$"quote {state}"]}");
        Assert.True(counts["recurring schedules"] >= 4 && counts["paused schedules"] >= 1);
        Assert.True(counts["recurring invoices"] >= 10);
        Assert.True(counts["reminder events"] >= 5 && counts["reminded invoices"] >= 5);
        Assert.InRange(counts["expenses"], 50, 120);
        Assert.InRange(counts["expense receipts"], 8, 15);
        Assert.True(counts["foreign expenses"] >= 5);
        Assert.Equal(3, counts["team"]);

        await api.WithDbAsync(async db =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
            var invoices = await db.Invoices.IgnoreQueryFilters().Include(i => i.Items).Include(i => i.Payments).Include(i => i.Events)
                .Where(i => i.TenantId == tenantId).AsSplitQuery().ToListAsync(Ct);
            foreach (var i in invoices)
            {
                // Lines and totals as InvoiceMath makes them.
                var results = i.Items.Select(l => InvoiceMath.Line(new LineInput(l.Quantity, l.UnitPriceMinor, l.DiscountPercent, l.TaxRatePercent))).ToList();
                Assert.Equal(results.Select(r => r.LineTotalMinor), i.Items.Select(l => l.LineTotalMinor));
                Assert.Equal(results.Select(r => r.TaxMinor), i.Items.Select(l => l.TaxMinor));
                var totals = InvoiceMath.Totals(results, i.ShippingMinor);
                Assert.Equal((totals.SubtotalMinor, totals.DiscountTotalMinor, totals.TaxTotalMinor, totals.TotalMinor),
                    (i.SubtotalMinor, i.DiscountTotalMinor, i.TaxTotalMinor, i.TotalMinor));
                Assert.True(i.Items.Count > 0 && i.TotalMinor > 0);
                Assert.Equal(Enumerable.Range(0, i.Items.Count), i.Items.Select(l => l.Position).Order());

                // Payments, balance and status agree.
                Assert.Equal(i.Payments.Sum(p => p.AmountMinor), i.AmountPaidMinor);
                Assert.Equal(Math.Max(0, i.TotalMinor - i.AmountPaidMinor), i.BalanceMinor);
                Assert.True(i.AmountPaidMinor <= i.TotalMinor);
                Assert.All(i.Payments, p =>
                {
                    Assert.Equal(ExchangeRateService.ToBase(p.AmountMinor, p.ExchangeRate), p.BaseAmountMinor);
                    Assert.True(p.PaidAt >= i.IssueDate && p.PaidAt <= today);
                    Assert.Null(p.ProviderRef);
                });
                switch (i.Status)
                {
                    case InvoiceStatus.Draft: Assert.True(i.Payments.Count == 0 && i.SentAt == null); break;
                    case InvoiceStatus.Paid: Assert.True(i.BalanceMinor == 0 && i.PaidAt != null); break;
                    case InvoiceStatus.PartiallyPaid: Assert.True(i.AmountPaidMinor > 0 && i.BalanceMinor > 0); break;
                    case InvoiceStatus.Sent: Assert.True(i.AmountPaidMinor == 0 && i.ViewedAt == null && i.SentAt != null); break;
                    case InvoiceStatus.Viewed: Assert.True(i.AmountPaidMinor == 0 && i.ViewedAt != null); break;
                    case InvoiceStatus.Void: break;
                    default: Assert.Fail($"stored status {i.Status}"); break;
                }
                if (i.Currency == "NGN") Assert.Equal(1m, i.ExchangeRate);
                else Assert.True(i.ExchangeRate > 100m, $"{i.Number} {i.Currency} rate {i.ExchangeRate}");
                Assert.True(i.DueDate >= i.IssueDate && i.IssueDate <= today);
                Assert.Contains(i.Events, e => e.Type == InvoiceEventType.Created);
            }

            // Numbering: unique, gap-free, and every counter is past the numbers used.
            var b = await db.BusinessSettings.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId, Ct);
            long N(string number, string prefix) => long.Parse(number[prefix.Length..], CultureInfo.InvariantCulture);
            var invoiceNumbers = invoices.Select(i => N(i.Number, b.InvoicePrefix)).Order().ToList();
            Assert.Equal(Enumerable.Range(1, invoices.Count).Select(x => (long)x), invoiceNumbers);
            Assert.Equal(invoices.Count + 1, b.NextInvoiceNumber);
            var quotes = await db.Quotes.IgnoreQueryFilters().Include(q => q.Items).Where(q => q.TenantId == tenantId).ToListAsync(Ct);
            Assert.Equal(Enumerable.Range(1, quotes.Count).Select(x => (long)x), quotes.Select(q => N(q.Number, b.QuotePrefix)).Order());
            Assert.Equal(quotes.Count + 1, b.NextQuoteNumber);
            var receipts = invoices.SelectMany(i => i.Payments).Select(p => N(p.ReceiptNumber, "RCT-")).Order().ToList();
            Assert.Equal(Enumerable.Range(1, receipts.Count).Select(x => (long)x), receipts);
            Assert.Equal(receipts.Count + 1, b.NextReceiptNumber);

            // Quotes: totals from their lines; a converted quote points at its invoice and back.
            foreach (var q in quotes)
            {
                var results = q.Items.Select(l => InvoiceMath.Line(new LineInput(l.Quantity, l.UnitPriceMinor, l.DiscountPercent, l.TaxRatePercent))).ToList();
                Assert.Equal(InvoiceMath.Totals(results, q.ShippingMinor).TotalMinor, q.TotalMinor);
                if (q.Status == QuoteStatus.Converted)
                {
                    var invoice = Assert.Single(invoices, i => i.Id == q.ConvertedInvoiceId);
                    Assert.Equal(q.Id, invoice.QuoteId);
                    Assert.Equal(q.TotalMinor, invoice.TotalMinor);
                }
                if (q.Status is QuoteStatus.Accepted or QuoteStatus.Declined or QuoteStatus.Converted) Assert.NotNull(q.RespondedAt);
            }

            // Recurring: each schedule's invoice count matches, and no running one is due before tomorrow (the job makes the next one).
            var schedules = await db.RecurringSchedules.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).ToListAsync(Ct);
            foreach (var s in schedules)
            {
                Assert.Equal(s.InvoicesCreated, invoices.Count(i => i.RecurringScheduleId == s.Id));
                Assert.True(!s.IsActive || s.NextRunDate > today);
                Assert.Equal(invoices.Where(i => i.RecurringScheduleId == s.Id).Max(i => (DateOnly?)i.IssueDate), s.LastRunDate);
                Assert.True(s.Lines.Count > 0);
            }

            // Expenses: base amounts from their rate; receipts private.
            var expenses = await db.Expenses.IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(expenses, e =>
            {
                Assert.Equal(ExchangeRateService.ToBase(e.AmountMinor, e.ExchangeRate), e.BaseAmountMinor);
                Assert.True(e.TaxMinor <= e.AmountMinor && e.Date <= today);
                if (e.ReceiptKey is not null) Assert.True(e.ReceiptKey.StartsWith("private/demo/invoices/") && e.ReceiptUrl == null);
            });
            var receiptKeys = expenses.Where(e => e.ReceiptKey != null).Select(e => e.ReceiptKey!).ToList();
            Assert.Equal(receiptKeys.Count, receiptKeys.Distinct().Count()); // one file per expense, so deleting one loses no other's receipt
            Assert.All(receiptKeys, k => Assert.Contains(files, f => f.Key == k && f.Purpose == "expense-receipt"));
            return 0;
        });

        // Logins: the admin and accountant plus-addresses, no passwords; anyone else on the undeliverable domain.
        var userIds = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.UserId).ToListAsync(Ct));
        var demoUsers = await api.WithDbAsync(db => db.Users.Where(u => u.IsDemo && userIds.Contains(u.Id)).Select(u => new { u.Id, u.Email, u.PasswordHash, u.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(userIds.Count - 1, demoUsers.Count);
        var roles = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).ToDictionaryAsync(m => m.UserId, m => m.Role, Ct));
        Assert.Equal(MemberRole.Admin, roles[demoUsers.Single(u => u.Email == "guysky19+invoices.admin@gmail.com").Id]);
        Assert.Equal(MemberRole.Accountant, roles[demoUsers.Single(u => u.Email == "guysky19+invoices.accountant@gmail.com").Id]);
        Assert.All(demoUsers, u => Assert.True(u.PasswordHash is null && u.EmailConfirmed));
        Assert.All(demoUsers.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith("@demo.linksuite.invalid", u.Email));
        var clientEmails = await api.WithDbAsync(db => db.Clients.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && c.Email != null).Select(c => c.Email!).ToListAsync(Ct));
        Assert.All(clientEmails, e => Assert.EndsWith("@demo.linksuite.invalid", e));
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+invoices.admin@gmail.com");
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+invoices.accountant@gmail.com");
        Assert.Contains(seeded.Logins, l => l.Email == DemoTestKit.OwnerEmail);
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // Again without --reseed: skipped, nothing doubled. With --reseed: rebuilt with the same counts.
        var again = await DemoTestKit.SeedAsync(api, "invoices");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await Counts(tenantId));
        var reseeded = await DemoTestKit.SeedAsync(api, "invoices", reseed: true);
        Assert.False(reseeded.Skipped);
        var newId = Assert.Single(reseeded.TenantIds);
        Assert.NotEqual(tenantId, newId);
        Assert.Equal(counts, await Counts(newId));
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct)));

        // Removal: the invoices demo data and its accounts go; the owner and the real business stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "invoices");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "invoices", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Invoices.IgnoreQueryFilters().AnyAsync(i => i.TenantId == newId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Clients.IgnoreQueryFilters().AnyAsync(c => c.TenantId == newId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email == "guysky19+invoices.admin@gmail.com", Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == realId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().AnyAsync(b => b.TenantId == realId, Ct)));
    }

    [Fact]
    public async Task A_demo_invoice_cannot_be_paid_online_and_its_jobs_send_no_mail()
    {
        await DemoTestKit.EnsureOwnerAsync(api);
        var seeded = await DemoTestKit.SeedAsync(api, "invoices", reseed: true);
        var tenantId = Assert.Single(seeded.TenantIds);
        try
        {
            // Even with a Paystack key set on the demo business, a client's "Pay now" starts no real payment.
            using (var scope = api.Services.CreateScope())
            {
                var key = scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect("sk_test_0123456789abcdef0123");
                await api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.PaystackSecretKeyProtected, key), Ct));
            }
            var open = await api.WithDbAsync(db => db.Invoices.IgnoreQueryFilters()
                .Where(i => i.TenantId == tenantId && i.Status == InvoiceStatus.Sent && i.BalanceMinor > 0).Select(i => i.PublicToken).FirstAsync(Ct));
            var before = api.Merchant.Initialized.Count;
            var anon = api.CreateClient();
            var pay = await anon.PostAsJsonAsync($"/api/public/invoices/{open}/pay", new { email = "payer@example.com" }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, pay.StatusCode);
            Assert.Contains("demo_business", await pay.Content.ReadAsStringAsync(Ct));
            Assert.Equal(before, api.Merchant.Initialized.Count);

            // The daily jobs run for the demo business as for any other: a due schedule makes and sends its invoice, reminders go
            // out, and the dispatcher suppresses every one of those emails.
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
            var schedule = await api.WithDbAsync(db => db.RecurringSchedules.IgnoreQueryFilters()
                .Where(s => s.TenantId == tenantId && s.IsActive && s.AutoSend && s.Currency == "NGN").OrderBy(s => s.NextRunDate).FirstAsync(Ct));
            await api.WithDbAsync(db => db.RecurringSchedules.IgnoreQueryFilters().Where(s => s.Id == schedule.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunDate, today), Ct));
            var startedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            var (created, reminded) = await api.AsTenantAsync<InvoiceJobs, (int, int)>(tenantId, jobs => jobs.RunAsync(Ct));
            Assert.Equal(1, created);
            output.WriteLine($"jobs: {created} created, {reminded} reminded");
            var ids = await api.WithDbAsync(db => db.Notifications.Where(n => n.TenantId == tenantId && n.CreatedAt >= startedAt).Select(n => n.Id).ToListAsync(Ct));
            Assert.True(ids.Count >= 1 + reminded);
            var dispatcher = ActivatorUtilities.CreateInstance<NotificationDispatcher>(api.Services);
            while (await api.WithDbAsync(db => db.Notifications.AnyAsync(n => ids.Contains(n.Id) && n.Status == NotificationStatus.Pending, Ct)))
                await dispatcher.SendBatchAsync(Ct);
            var statuses = await api.WithDbAsync(db => db.Notifications.Where(n => ids.Contains(n.Id)).Select(n => n.Status).ToListAsync(Ct));
            Assert.All(statuses, s => Assert.Equal(NotificationStatus.Suppressed, s));
            var counter = await api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId).Select(b => b.NextInvoiceNumber).SingleAsync(Ct));
            var count = await api.WithDbAsync(db => db.Invoices.IgnoreQueryFilters().CountAsync(i => i.TenantId == tenantId, Ct));
            Assert.Equal(count + 1, counter); // the job's invoice took the next free number
        }
        finally
        {
            await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "invoices");
        }
    }

    private Task<Dictionary<string, int>> Counts(Guid tenantId) => api.WithDbAsync(async db =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        var invoices = await db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == tenantId).ToListAsync(Ct);
        var quotes = await db.Quotes.IgnoreQueryFilters().Where(q => q.TenantId == tenantId).ToListAsync(Ct);
        var items = db.InvoiceItems.IgnoreQueryFilters().Where(l => l.TenantId == tenantId);
        var c = new Dictionary<string, int>
        {
            ["clients"] = await db.Clients.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, Ct),
            ["foreign clients"] = await db.Clients.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId && x.Address != null && !x.Address.Contains("Nigeria"), Ct),
            ["invoices"] = invoices.Count,
            ["overdue part paid"] = invoices.Count(i => i.Status == InvoiceStatus.PartiallyPaid && i.IsOverdue(today)),
            ["discounted lines"] = await items.CountAsync(l => l.DiscountPercent > 0, Ct),
            ["taxed lines"] = await items.CountAsync(l => l.TaxRatePercent > 0, Ct),
            ["payments"] = await db.InvoicePayments.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, Ct),
            ["quotes"] = quotes.Count,
            ["recurring schedules"] = await db.RecurringSchedules.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, Ct),
            ["paused schedules"] = await db.RecurringSchedules.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId && !x.IsActive, Ct),
            ["recurring invoices"] = invoices.Count(i => i.RecurringScheduleId != null),
            ["reminder events"] = await db.InvoiceEvents.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId && x.Type == InvoiceEventType.Reminded, Ct),
            ["reminded invoices"] = invoices.Count(i => i.LastReminderOn != null),
            ["expenses"] = await db.Expenses.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, Ct),
            ["expense receipts"] = await db.Expenses.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId && x.ReceiptKey != null, Ct),
            ["foreign expenses"] = await db.Expenses.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId && x.Currency != "NGN", Ct),
            ["team"] = await db.Memberships.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId, Ct) - 1,
        };
        foreach (var s in new[] { InvoiceStatus.Draft, InvoiceStatus.Sent, InvoiceStatus.Viewed, InvoiceStatus.PartiallyPaid, InvoiceStatus.Paid, InvoiceStatus.Overdue, InvoiceStatus.Void })
            c[$"shown {s}"] = invoices.Count(i => i.DisplayStatus(today) == s);
        foreach (var cur in new[] { "NGN", "USD", "GBP", "EUR" }) c[$"{cur} invoices"] = invoices.Count(i => i.Currency == cur);
        foreach (var s in Enum.GetValues<QuoteStatus>()) c[$"quote {s}"] = quotes.Count(q => q.DisplayStatus(today) == s);
        return c;
    });
}
