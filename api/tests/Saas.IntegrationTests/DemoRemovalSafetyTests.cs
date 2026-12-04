using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Domain.Orders;
using Saas.Domain.Payouts;
using Saas.Domain.Property;
using Saas.Infrastructure.Demo;

namespace Saas.IntegrationTests;

/// <summary>
/// Demo data removal touches only demo businesses: the platform audit history stays, stored files go with the business, an owner must be
/// a real account, and removal refuses (409) rather than cascade into a real business's rows (a real branch in a demo group, a real row
/// pointing at a demo row). The overview's money figures leave demo businesses out.
/// </summary>
[Collection(nameof(DemoCollection))]
public sealed class DemoRemovalSafetyTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task SetDemoAsync(Guid tenantId, bool demo) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, demo), Ct));

    private async Task<DemoRemoveOutcome> RemoveAsync(string product)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DemoDataService>().RemoveAsync(product, Ct);
    }

    private Task<bool> ExistsAsync(Guid tenantId) => api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct));

    private static Guid TenantOf(System.Text.Json.JsonElement auth) => auth.GetProperty("tenant").GetProperty("id").GetGuid();

    [Fact]
    public async Task Seeding_refuses_an_owner_email_that_has_no_account()
    {
        var email = $"no-account-{Guid.NewGuid():N}@example.com";
        using (var scope = api.Services.CreateScope())
        {
            var demo = scope.ServiceProvider.GetRequiredService<DemoDataService>();
            var refused = await Assert.ThrowsAsync<BadRequestException>(() => demo.SeedAsync(email, "school", false, TextWriter.Null, Ct));
            Assert.Contains("account", refused.Message);
        }
        var (code, _) = await DemoTestKit.CliAsync(api, "seed", "--owner", email, "--product", "school");
        Assert.NotEqual(0, code);
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), Ct)));
    }

    [Fact]
    public async Task Removal_keeps_the_audit_history_and_deletes_the_demo_business_stored_files()
    {
        var (_, demoAuth) = await api.SignupAsync("DemoFilesStore");
        var (_, realAuth) = await api.SignupAsync("RealFilesStore");
        var demoId = TenantOf(demoAuth);
        var realId = TenantOf(realAuth);
        await SetDemoAsync(demoId, true);

        var storage = api.Services.GetRequiredService<IFileStorage>();
        async Task<string> SaveAsync()
        {
            var key = $"tests/demo-removal/{Guid.NewGuid():N}.txt";
            await storage.SaveAsync(key, new MemoryStream("demo"u8.ToArray()), "text/plain", Ct);
            return key;
        }
        var fileKey = await SaveAsync();
        var imageKey = await SaveAsync();
        var realKey = await SaveAsync();
        var auditId = await api.WithDbAsync(async db =>
        {
            db.Files.Add(new StoredFile { TenantId = demoId, Key = fileKey, Url = "/x", MimeType = "text/plain", Purpose = "test" });
            db.Files.Add(new StoredFile { TenantId = realId, Key = realKey, Url = "/x", MimeType = "text/plain", Purpose = "test" });
            var product = new Product { TenantId = demoId, Name = "Demo item", Slug = $"demo-item-{Guid.NewGuid():N}" };
            db.Products.Add(product);
            db.ProductImages.Add(new ProductImage { TenantId = demoId, ProductId = product.Id, Url = "/x", StorageKey = imageKey });
            // A real admin's action on the demo business: platform evidence, kept.
            var audit = new AuditLog
            {
                TenantId = demoId, Action = "business.suspend", EntityType = nameof(Tenant), EntityId = demoId.ToString(), CreatedAt = DateTimeOffset.UtcNow,
            };
            db.AuditLogs.Add(audit);
            await db.SaveChangesAsync(Ct);
            return audit.Id;
        });

        await RemoveAsync(Saas.Application.Billing.Products.WhatsAppOrders);

        Assert.False(await ExistsAsync(demoId));
        Assert.True(await ExistsAsync(realId));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Id == auditId, Ct)));
        Assert.Null(await storage.OpenReadAsync(fileKey, Ct));
        Assert.Null(await storage.OpenReadAsync(imageKey, Ct));
        await using var kept = await storage.OpenReadAsync(realKey, Ct);
        Assert.NotNull(kept);
        Assert.True(await api.WithDbAsync(db => db.Files.IgnoreQueryFilters().AnyAsync(f => f.Key == realKey, Ct)));
    }

    [Fact]
    public async Task Removal_refuses_while_a_real_business_is_in_a_demo_group_or_a_real_row_points_at_demo_data()
    {
        var kit = new SchoolKit(api);
        var demo = await kit.SchoolAsync("Group Demo School");
        var real = await kit.SchoolAsync("Group Real School");
        await SetDemoAsync(demo.TenantId, true);
        var ownerId = await kit.OwnerIdAsync(demo);
        var realMember = await api.WithDbAsync(async db =>
        {
            var group = new BranchGroup { Name = "Demo group", Product = "school", OwnerUserId = ownerId, HeadTenantId = demo.TenantId };
            db.BranchGroups.Add(group);
            db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = demo.TenantId, AddedByUserId = ownerId });
            var member = new BranchGroupMember { GroupId = group.Id, TenantId = real.TenantId, AddedByUserId = ownerId };
            db.BranchGroupMembers.Add(member);
            await db.SaveChangesAsync(Ct);
            return member.Id;
        });

        // A real branch in the demo business's group: refused, nothing removed.
        var refused = await Assert.ThrowsAsync<ConflictException>(() => RemoveAsync("school"));
        Assert.Equal(409, refused.StatusCode);
        Assert.Contains("Group Real School", refused.Message);
        Assert.True(await ExistsAsync(demo.TenantId));
        Assert.True(await api.WithDbAsync(db => db.BranchGroupMembers.AnyAsync(m => m.Id == realMember, Ct)));

        // The real branch leaves the group; now a real row points at a demo row through a cascading foreign key: refused too.
        await api.WithDbAsync(db => db.BranchGroupMembers.Where(m => m.Id == realMember).ExecuteDeleteAsync(Ct));
        var realImage = await api.WithDbAsync(async db =>
        {
            var product = new Product { TenantId = demo.TenantId, Name = "Demo item", Slug = $"demo-item-{Guid.NewGuid():N}" };
            db.Products.Add(product);
            var image = new ProductImage { TenantId = real.TenantId, ProductId = product.Id, Url = "/x" };
            db.ProductImages.Add(image);
            await db.SaveChangesAsync(Ct);
            return image.Id;
        });
        refused = await Assert.ThrowsAsync<ConflictException>(() => RemoveAsync("school"));
        Assert.Contains("product_images", refused.Message);
        Assert.True(await ExistsAsync(demo.TenantId));
        Assert.True(await api.WithDbAsync(db => db.ProductImages.IgnoreQueryFilters().AnyAsync(i => i.Id == realImage, Ct)));

        // Once nothing real depends on it, the demo school goes and the real one stays whole.
        await api.WithDbAsync(db => db.ProductImages.IgnoreQueryFilters().Where(i => i.Id == realImage).ExecuteDeleteAsync(Ct));
        await RemoveAsync("school");
        Assert.False(await ExistsAsync(demo.TenantId));
        Assert.True(await ExistsAsync(real.TenantId));
        Assert.True(await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.TenantId == real.TenantId, Ct)));
    }

    [Fact]
    public async Task The_overview_leaves_demo_course_fees_stay_commission_and_boosts_out()
    {
        var (_, auth) = await api.SignupAsync("DemoFeesStore");
        var demoId = TenantOf(auth);
        await SetDemoAsync(demoId, true);
        OverviewDto before;
        using (var scope = api.Services.CreateScope()) before = await scope.ServiceProvider.GetRequiredService<PlatformOverviewService>().GetAsync(Ct);
        await api.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.Earnings.Add(new Earning { TenantId = demoId, Source = EarningSource.CourseOrder, SourceId = Guid.NewGuid(), FeeMinor = 777_00, GrossMinor = 7_770_00, AvailableAt = now });
            db.Earnings.Add(new Earning { TenantId = demoId, Source = EarningSource.Stay, SourceId = Guid.NewGuid(), FeeMinor = 333_00, GrossMinor = 3_330_00, AvailableAt = now });
            db.Boosts.Add(new Boost { TenantId = demoId, ListingId = Guid.NewGuid(), Code = "DEMO", Reference = $"demo-{Guid.NewGuid():N}", AmountMinor = 555_00, PaidAt = now });
            return await db.SaveChangesAsync(Ct);
        });
        using (var scope = api.Services.CreateScope())
        {
            var after = await scope.ServiceProvider.GetRequiredService<PlatformOverviewService>().GetAsync(Ct);
            Assert.Equal(before.Fees, after.Fees);
        }
        await RemoveAsync(Saas.Application.Billing.Products.WhatsAppOrders);
    }
}
