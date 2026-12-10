using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Application.Orders;
using Saas.Domain.Core;
using Saas.Domain.Orders;
using Saas.Infrastructure.Demo;

namespace Saas.IntegrationTests;

/// <summary>The OrderLink demo seeder: what it makes, stock and order consistency, its logins, no real payments, rerunning and removal.</summary>
[Collection(nameof(DemoCollection))]
public sealed class OrderDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Orders_seed_makes_a_stocked_store_with_six_weeks_of_orders_takes_no_real_payments_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        // A real store of the same product, which removal must leave alone.
        var (_, realAuth) = await api.SignupAsync("RealShop");
        var realTenant = realAuth.GetProperty("tenant").GetProperty("id").GetGuid();

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "whatsapp-orders");
        output.WriteLine($"orders seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        var tenantId = Assert.Single(seeded.TenantIds);

        var tenant = await api.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Id == tenantId, Ct));
        Assert.True(tenant.IsDemo && tenant.DemoSeededAt != null && tenant.Product == "whatsapp-orders" && tenant.DemoKey == "whatsapp-orders:main");
        Assert.Null(tenant.CustomDomain);
        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).SingleAsync(s => s.TenantId == tenantId, Ct));
        Assert.True(sub.Plan!.Code == "pro" && sub.CurrentPeriodEnd == null && sub.Provider == "comp" && sub.Status == SubscriptionStatus.Active);

        var counts = await CountsAsync(tenantId);
        output.WriteLine(string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.InRange(counts["products"], 36, 48);
        Assert.True(counts["categories"] >= 5);
        Assert.True(counts["products with variants"] >= 8 && counts["variants"] >= 30);
        Assert.True(counts["compare-at prices"] >= 6);
        Assert.True(counts["untracked products"] >= 3);
        Assert.True(counts["low stock items"] >= 3);
        Assert.True(counts["sold out items"] >= 2);
        Assert.Equal(counts["products"], counts["products with images"]);
        Assert.InRange(counts["image files"], 6, 15);
        Assert.True(counts["active zones"] >= 5);
        Assert.InRange(counts["orders"], 110, 130);
        foreach (var status in Enum.GetNames<OrderStatus>()) Assert.True(counts[$"orders {status}"] >= 5, status);
        Assert.True(counts["pickup orders"] >= 10 && counts["discounted orders"] >= 10);
        Assert.True(counts["online payments"] >= 5);
        Assert.True(counts["cancelled with stock returned"] >= 3);
        Assert.InRange(counts["customers"], 40, 100);

        await api.WithDbAsync(async db =>
        {
            var store = await db.Stores.IgnoreQueryFilters().SingleAsync(s => s.TenantId == tenantId, Ct);
            var orders = await db.Orders.IgnoreQueryFilters().Include(o => o.Items).Include(o => o.History).Where(o => o.TenantId == tenantId).ToListAsync(Ct);
            var zones = await db.DeliveryZones.IgnoreQueryFilters().Where(z => z.TenantId == tenantId).ToDictionaryAsync(z => z.Id, Ct);
            var now = DateTimeOffset.UtcNow;

            // Numbers run from 1001 with no gaps and the store's counter is past them; codes are unique and look like the app's.
            Assert.Equal(Enumerable.Range(1001, orders.Count).Select(n => (long)n), orders.Select(o => o.Number).Order());
            Assert.Equal(orders.Max(o => o.Number) + 1, store.NextOrderNumber);
            Assert.Equal(orders.Count, orders.Select(o => o.Code).Distinct().Count());
            Assert.All(orders, o => Assert.Matches("^[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{6}$", o.Code));
            Assert.All(orders, o => Assert.InRange(o.CreatedAt, now.AddDays(-43), now));
            Assert.True(orders.OrderBy(o => o.Number).Select(o => o.CreatedAt).SequenceEqual(orders.OrderBy(o => o.CreatedAt).Select(o => o.CreatedAt)));

            foreach (var o in orders)
            {
                Assert.NotEmpty(o.Items);
                Assert.All(o.Items, i => Assert.Equal(i.UnitPriceMinor * i.Quantity, i.LineTotalMinor));
                Assert.Equal(o.Items.Sum(i => i.LineTotalMinor), o.SubtotalMinor);
                Assert.Equal(OrderPricing.Total(o.SubtotalMinor, o.DeliveryFeeMinor, o.DiscountMinor), o.TotalMinor);
                Assert.Equal(o.DiscountMinor > 0, o.DiscountCode is not null);
                if (o.Fulfilment == Fulfilment.Pickup) Assert.True(o.DeliveryZoneId is null && o.DeliveryFeeMinor == 0 && o.Address is null);
                else Assert.True(o.DeliveryZoneId is { } z && zones[z].FeeMinor == o.DeliveryFeeMinor && zones[z].Name == o.DeliveryZoneName && o.Address is not null);
                var history = o.History.OrderBy(h => h.CreatedAt).ToList();
                Assert.Equal(OrderStatus.New, history[0].Status);
                Assert.Equal(o.CreatedAt, history[0].CreatedAt);
                Assert.Equal(o.Status, history[^1].Status);
                if (o.Status == OrderStatus.Paid) Assert.Equal(OrderPaymentStatus.Paid, o.PaymentStatus);
                if (o.Status == OrderStatus.New) Assert.Equal(OrderPaymentStatus.Unpaid, o.PaymentStatus);
                Assert.Contains($"New order #{o.Number}", o.WhatsappMessage);
            }

            // Online payments are records only: succeeded, with a demo reference, for the order's total, on paid orders.
            var payments = await db.OrderPayments.IgnoreQueryFilters().Where(p => p.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(payments, p =>
            {
                var o = orders.Single(x => x.Id == p.OrderId);
                Assert.True(p.Status == OrderPaymentState.Succeeded && p.PaidAt != null && p.AmountMinor == o.TotalMinor && o.PaymentStatus == OrderPaymentStatus.Paid);
                Assert.StartsWith($"ol_{o.Id:N}_demo", p.Reference);
            });

            // Customers' order counts match their orders.
            var customers = await db.Customers.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(customers, c => Assert.Equal(orders.Count(o => o.CustomerId == c.Id), c.OrdersCount));
            Assert.Equal(orders.Count, customers.Sum(c => c.OrdersCount));

            // Discount code uses match the orders that used them; one has expired and one is used up.
            var codes = await db.DiscountCodes.IgnoreQueryFilters().Where(d => d.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(codes, d => Assert.Equal(orders.Count(o => o.DiscountCode == d.Code), d.Uses));
            Assert.Contains(codes, d => d.ExpiresAt < now && d.Uses > 0);
            Assert.Contains(codes, d => d.MaxUses is { } max && d.Uses == max);

            // Stock: every tracked count is its log's sum and last balance; each sale and return is in the log once.
            var products = await db.Products.IgnoreQueryFilters().Include(p => p.Variants).Where(p => p.TenantId == tenantId).ToListAsync(Ct);
            var log = await db.StockAdjustments.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).ToListAsync(Ct);
            void Check(Guid productId, Guid? variantId, int? count)
            {
                var rows = log.Where(a => a.ProductId == productId && a.VariantId == variantId).OrderBy(a => a.CreatedAt).ToList();
                if (count is null) { Assert.Empty(rows); return; }
                Assert.Equal(count, rows.Sum(a => a.Delta));
                Assert.Equal(count, rows[^1].QuantityAfter);
                var running = 0;
                foreach (var a in rows) { running += a.Delta; Assert.Equal(running, a.QuantityAfter); Assert.True(running >= 0); }
            }
            foreach (var p in products)
            {
                Check(p.Id, null, p.StockQty);
                foreach (var v in p.Variants) Check(p.Id, v.Id, v.StockQty);
                Assert.Equal(p.StockQty is { } q && q <= store.LowStockThreshold, p.LowStockAlerted);
            }
            var items = orders.SelectMany(o => o.Items.Select(i => (Order: o, Item: i))).ToList();
            Assert.Equal(items.Count(x => x.Item.ProductStockTaken) + items.Count(x => x.Item.VariantStockTaken), log.Count(a => a.Kind == StockChangeKind.Sale));
            Assert.Equal(items.Count(x => x.Order.Status == OrderStatus.Cancelled && x.Item.ProductStockTaken)
                + items.Count(x => x.Order.Status == OrderStatus.Cancelled && x.Item.VariantStockTaken), log.Count(a => a.Kind == StockChangeKind.Cancellation));
            Assert.All(items, x =>
            {
                var p = products.Single(p => p.Id == x.Item.ProductId);
                Assert.Equal(p.StockQty is not null, x.Item.ProductStockTaken);
                Assert.Equal(x.Item.VariantId is { } vid && p.Variants.Single(v => v.Id == vid).StockQty is not null, x.Item.VariantStockTaken);
            });
            Assert.All(log.Where(a => a.Kind is StockChangeKind.Sale or StockChangeKind.Cancellation), a => Assert.True(a.OrderId != null && a.ChangedBy == null));
            return 0;
        });

        // Payments show as connected, with an obviously fake placeholder key, and nothing ever reaches Paystack.
        using (var scope = api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContext>().SetTenant(tenantId);
            Assert.True((await scope.ServiceProvider.GetRequiredService<OrderPaymentService>().GetSettingsAsync(Ct)).Connected);
            var key = await api.WithDbAsync(db => db.Stores.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).Select(s => s.PaystackSecretKeyProtected).SingleAsync(Ct));
            Assert.Equal(OrderDemoSeeder.PlaceholderKey, scope.ServiceProvider.GetRequiredService<ISecretProtector>().Unprotect(key!));
        }
        var open = await api.WithDbAsync(db => db.Orders.IgnoreQueryFilters()
            .Where(o => o.TenantId == tenantId && o.Status == OrderStatus.New && o.PaymentStatus == OrderPaymentStatus.Unpaid && o.TotalMinor > 0)
            .Select(o => o.Code).FirstAsync(Ct));
        var initialized = api.Merchant.Initialized.Count;
        var pay = await api.CreateClient().PostAsJsonAsync($"/api/public/orders/{await api.OrderTokenAsync(open)}/pay", new { email = "ada@example.com" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, pay.StatusCode);
        Assert.Equal("demo_business", (await pay.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        Assert.Equal(initialized, api.Merchant.Initialized.Count);
        Assert.Equal(counts["online payments"], await api.WithDbAsync(db => db.OrderPayments.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId, Ct)));
        // A webhook signed with the placeholder (it is in the source code) is refused.
        var body = """{"event":"charge.success","data":{"status":"success","reference":"ol_x","amount":100,"currency":"NGN","paid_at":"2026-11-20T10:00:00Z"}}""";
        var hook = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/paystack/orders/{tenantId}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        hook.Headers.Add("x-paystack-signature", Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(OrderDemoSeeder.PlaceholderKey), Encoding.UTF8.GetBytes(body))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().SendAsync(hook, Ct)).StatusCode);
        // The customer-facing return check on a seeded paid order asks Paystack nothing.
        var paidRef = await api.WithDbAsync(db => db.OrderPayments.IgnoreQueryFilters().Where(p => p.TenantId == tenantId)
            .Select(p => new { p.Reference, Code = db.Orders.IgnoreQueryFilters().Where(o => o.Id == p.OrderId).Select(o => o.Code).First() }).FirstAsync(Ct));
        (await api.CreateClient().PostAsJsonAsync($"/api/public/orders/{await api.OrderTokenAsync(paidRef.Code)}/verify", new { reference = paidRef.Reference }, Ct)).EnsureSuccessStatusCode();
        Assert.False(api.Merchant.LookupsFor.ContainsKey(paidRef.Reference));

        // Logins: the owner, an admin and a staff member, all without passwords.
        var members = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId)
            .Select(m => new { m.Role, m.Status, m.User!.Email, m.User.PasswordHash, m.User.IsDemo, m.User.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(3, members.Count);
        Assert.Contains(members, m => m.Role == MemberRole.Owner && m.Email == DemoTestKit.OwnerEmail);
        Assert.Contains(members, m => m.Role == MemberRole.Admin && m.Email == "guysky19+orders.admin@gmail.com" && m.IsDemo);
        Assert.Contains(members, m => m.Role == MemberRole.Staff && m.Email == "guysky19+orders.staff@gmail.com" && m.IsDemo);
        Assert.All(members.Where(m => m.IsDemo), m => Assert.True(m.PasswordHash is null && m.EmailConfirmed && m.Status == MembershipStatus.Active));
        Assert.Equal(3, seeded.Logins.Count);
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // Again without --reseed: skipped, nothing doubled. With --reseed: rebuilt with the same counts.
        var again = await DemoTestKit.SeedAsync(api, "whatsapp-orders");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await CountsAsync(tenantId));
        var reseeded = await DemoTestKit.SeedAsync(api, "whatsapp-orders", reseed: true);
        Assert.False(reseeded.Skipped);
        var newTenant = Assert.Single(reseeded.TenantIds);
        Assert.Equal(counts, await CountsAsync(newTenant));
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct)));

        // Removal: the store's demo data and its accounts go; the owner and the real store stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "whatsapp-orders");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "whatsapp-orders", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Orders.IgnoreQueryFilters().AnyAsync(o => o.TenantId == newTenant, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email!.StartsWith("guysky19+orders."), Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.Stores.IgnoreQueryFilters().AnyAsync(s => s.TenantId == realTenant, Ct)));
    }

    private Task<Dictionary<string, int>> CountsAsync(Guid tenantId) => api.WithDbAsync(async db =>
    {
        var threshold = await db.Stores.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).Select(s => s.LowStockThreshold).SingleAsync(Ct);
        var products = db.Products.IgnoreQueryFilters().Where(p => p.TenantId == tenantId);
        var variants = db.ProductVariants.IgnoreQueryFilters().Where(v => v.TenantId == tenantId);
        var orders = db.Orders.IgnoreQueryFilters().Where(o => o.TenantId == tenantId);
        var counts = new Dictionary<string, int>
        {
            ["products"] = await products.CountAsync(Ct),
            ["categories"] = await db.Categories.IgnoreQueryFilters().CountAsync(c => c.TenantId == tenantId, Ct),
            ["products with variants"] = await products.CountAsync(p => p.Variants.Any(), Ct),
            ["variants"] = await variants.CountAsync(Ct),
            ["compare-at prices"] = await products.CountAsync(p => p.CompareAtPriceMinor > p.PriceMinor, Ct),
            ["untracked products"] = await products.CountAsync(p => p.StockQty == null && !p.Variants.Any(v => v.StockQty != null), Ct),
            ["low stock items"] = await products.CountAsync(p => p.StockQty > 0 && p.StockQty <= threshold, Ct)
                + await variants.CountAsync(v => v.StockQty > 0 && v.StockQty <= threshold, Ct),
            ["sold out items"] = await products.CountAsync(p => p.StockQty == 0, Ct) + await variants.CountAsync(v => v.StockQty == 0, Ct),
            ["products with images"] = await products.CountAsync(p => p.Images.Any(), Ct),
            ["image files"] = await db.ProductImages.IgnoreQueryFilters().Where(i => i.TenantId == tenantId).Select(i => i.Url).Distinct().CountAsync(Ct),
            ["active zones"] = await db.DeliveryZones.IgnoreQueryFilters().CountAsync(z => z.TenantId == tenantId && z.IsActive, Ct),
            ["orders"] = await orders.CountAsync(Ct),
            ["pickup orders"] = await orders.CountAsync(o => o.Fulfilment == Fulfilment.Pickup, Ct),
            ["discounted orders"] = await orders.CountAsync(o => o.DiscountMinor > 0, Ct),
            ["online payments"] = await db.OrderPayments.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId && p.Status == OrderPaymentState.Succeeded, Ct),
            ["cancelled with stock returned"] = await orders.CountAsync(o => o.Status == OrderStatus.Cancelled
                && db.StockAdjustments.IgnoreQueryFilters().Any(a => a.OrderId == o.Id && a.Kind == StockChangeKind.Cancellation), Ct),
            ["customers"] = await db.Customers.IgnoreQueryFilters().CountAsync(c => c.TenantId == tenantId, Ct),
            ["stock log"] = await db.StockAdjustments.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenantId, Ct),
        };
        foreach (var status in Enum.GetValues<OrderStatus>()) counts[$"orders {status}"] = await orders.CountAsync(o => o.Status == status, Ct);
        return counts;
    });
}
