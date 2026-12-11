using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Courses;

namespace Saas.IntegrationTests;

/// <summary>Security review (money): course coupons are claimed atomically, and wrong-amount payments are reported.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecCourseMoneyTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_single_use_free_coupon_enrols_exactly_one_of_ten_parallel_checkouts()
    {
        var (tutor, tenantId) = await TutorAsync("OneUse");
        var course = await PublishedCourseAsync(tutor, "One use course", 1_000_000);
        await CouponAsync(tutor, "ONCE100", 100, maxUses: 1);
        var learners = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => LearnerAsync($"Racer{i}")));

        var responses = await Task.WhenAll(learners.Select(l => l.PostAsJsonAsync("/api/learn/checkout", new { courseId = course, couponCode = "ONCE100" }, Ct)));

        Assert.All(responses, r => Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode));
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Equal(1, await api.WithDbAsync(db => db.Enrollments.IgnoreQueryFilters().CountAsync(e => e.CourseId == course, Ct)));
        Assert.Equal(1, (await CouponRowAsync(tenantId, "ONCE100")).Uses);
    }

    [Fact]
    public async Task A_paid_checkout_holds_the_last_use_until_it_fails_and_a_late_payment_counts_it_again()
    {
        var (tutor, tenantId) = await TutorAsync("HeldUse");
        var course = await PublishedCourseAsync(tutor, "Held use course", 1_000_000);
        await CouponAsync(tutor, "HALF1", 50, maxUses: 1);

        // The first learner's checkout takes the only use while they pay.
        var first = await LearnerAsync("HeldFirst");
        var checkout = await Json(await first.PostAsJsonAsync("/api/learn/checkout", new { courseId = course, couponCode = "HALF1" }, Ct));
        Assert.Equal(1, (await CouponRowAsync(tenantId, "HALF1")).Uses);
        var second = await LearnerAsync("HeldSecond");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await second.PostAsJsonAsync("/api/learn/checkout", new { courseId = course, couponCode = "HALF1" }, Ct)).StatusCode);

        // Their payment comes back for the wrong amount: the order fails and the use is given back.
        var orderId = checkout.GetProperty("orderId").GetGuid();
        var init = api.Gateway.Initialized.Single(i => checkout.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference));
        api.Gateway.Charges[init.Reference] = new VerifiedCharge(init.Reference, 100, "NGN", DateTimeOffset.UtcNow);
        (await first.PostAsJsonAsync($"/api/learn/orders/{orderId}/verify", new { reference = init.Reference }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(OrderState.Failed, (await OrderAsync(orderId)).Status);
        Assert.Equal(0, (await CouponRowAsync(tenantId, "HALF1")).Uses);

        // The second learner can now use it, and confirming their payment doesn't count it twice.
        var again = await Json(await second.PostAsJsonAsync("/api/learn/checkout", new { courseId = course, couponCode = "HALF1" }, Ct));
        var secondInit = api.Gateway.Initialized.Single(i => again.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference));
        api.Gateway.Charges[secondInit.Reference] = new VerifiedCharge(secondInit.Reference, 500_000, "NGN", DateTimeOffset.UtcNow);
        var verified = await Json(await second.PostAsJsonAsync($"/api/learn/orders/{again.GetProperty("orderId").GetGuid()}/verify",
            new { reference = secondInit.Reference }, Ct));
        Assert.True(verified.GetProperty("enrolled").GetBoolean());
        Assert.Equal(1, (await CouponRowAsync(tenantId, "HALF1")).Uses);
    }

    [Fact]
    public async Task An_abandoned_checkout_gives_its_coupon_use_back_after_a_day()
    {
        var (tutor, tenantId) = await TutorAsync("Abandoned");
        var course = await PublishedCourseAsync(tutor, "Abandoned course", 1_000_000);
        await CouponAsync(tutor, "LEFT1", 50, maxUses: 1);
        var learner = await LearnerAsync("Abandoner");
        var checkout = await Json(await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = course, couponCode = "LEFT1" }, Ct));
        var orderId = checkout.GetProperty("orderId").GetGuid();
        Assert.Equal(1, (await CouponRowAsync(tenantId, "LEFT1")).Uses);

        await api.WithDbAsync(db => db.CourseOrders.IgnoreQueryFilters().Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25)), Ct));
        using (var scope = api.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SalesPaymentJobs>().RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        Assert.Equal(0, (await CouponRowAsync(tenantId, "LEFT1")).Uses);
        Assert.Equal(OrderState.Pending, (await OrderAsync(orderId)).Status); // a late payment can still land

        // It does land: the use is counted again.
        var init = api.Gateway.Initialized.Single(i => checkout.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference));
        api.Gateway.Charges[init.Reference] = new VerifiedCharge(init.Reference, 500_000, "NGN", DateTimeOffset.UtcNow);
        (await learner.PostAsJsonAsync($"/api/learn/orders/{orderId}/verify", new { reference = init.Reference }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(OrderState.Paid, (await OrderAsync(orderId)).Status);
        Assert.Equal(1, (await CouponRowAsync(tenantId, "LEFT1")).Uses);
    }

    [Fact]
    public async Task A_wrong_amount_course_payment_alerts_the_payer_and_Finance_once()
    {
        var (tutor, _) = await TutorAsync("Mismatch");
        var course = await PublishedCourseAsync(tutor, "Mismatch course", 1_000_000);
        var email = $"sec-payer-{Guid.NewGuid():N}@example.com";
        var learner = api.CreateClient();
        var signup = await api.SignUpAsync(learner, "/api/auth/learner/signup", new { fullName = "Payer Learner", email, password = "orchid-lantern-73" }, Ct);
        learner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Json(signup)).GetProperty("accessToken").GetString());
        var checkout = await Json(await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = course }, Ct));
        var orderId = checkout.GetProperty("orderId").GetGuid();
        var init = api.Gateway.Initialized.Single(i => checkout.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference));
        api.Gateway.Charges[init.Reference] = new VerifiedCharge(init.Reference, 100, "NGN", DateTimeOffset.UtcNow);

        (await learner.PostAsJsonAsync($"/api/learn/orders/{orderId}/verify", new { reference = init.Reference }, Ct)).EnsureSuccessStatusCode();
        (await learner.PostAsJsonAsync($"/api/learn/orders/{orderId}/verify", new { reference = init.Reference }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(OrderState.Failed, (await OrderAsync(orderId)).Status);
        var sent = await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.TemplateKey == "course.payment_mismatch" || n.TemplateKey == "payments.mismatch").ToListAsync(Ct));
        Assert.Single(sent, n => n.TemplateKey == "course.payment_mismatch" && n.Recipient == email);
        Assert.Contains(sent, n => n.TemplateKey == "payments.mismatch" && n.Payload["reference"] == init.Reference);
    }

    // Helpers

    private Task<CourseCoupon> CouponRowAsync(Guid tenantId, string code) =>
        api.WithDbAsync(db => db.CourseCoupons.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.TenantId == tenantId && c.Code == code, Ct));

    private Task<CourseOrder> OrderAsync(Guid id) => api.WithDbAsync(db => db.CourseOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == id, Ct));

    private async Task CouponAsync(HttpClient tutor, string code, int percent, int? maxUses) =>
        (await tutor.PostAsJsonAsync("/api/studio/coupons", new
        {
            code, courseId = (Guid?)null, discountType = "Percent", value = percent, maxUses, expiresAt = (string?)null, isActive = true,
        }, Ct)).EnsureSuccessStatusCode();

    private async Task<(HttpClient Client, Guid TenantId)> TutorAsync(string name)
    {
        var client = api.CreateClient();
        var response = await api.SignUpAsync(client, "/api/auth/signup", new
        {
            fullName = $"{name} Tutor", email = $"sec-{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
            country = "NG", product = "courses", businessName = $"{name} Academy",
        }, Ct);
        response.EnsureSuccessStatusCode();
        var auth = await Json(response);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        await api.MakeProAsync(tenantId, Products.Courses, "pro"); // coupons are a paid-plan feature
        return (client, tenantId);
    }

    private async Task<HttpClient> LearnerAsync(string name)
    {
        var client = api.CreateClient();
        var response = await api.SignUpAsync(client, "/api/auth/learner/signup", new
        {
            fullName = $"{name} Learner", email = $"sec-{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
        }, Ct);
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Json(response)).GetProperty("accessToken").GetString());
        return client;
    }

    private async Task<Guid> PublishedCourseAsync(HttpClient tutor, string title, long price)
    {
        var created = await Json(await tutor.PostAsJsonAsync("/api/studio/courses", new { title, priceMinor = price, isFree = false, level = "AllLevels", listOnMarketplace = false }, Ct));
        var id = created.GetProperty("id").GetGuid();
        var section = created.GetProperty("sections")[0].GetProperty("id").GetGuid();
        var built = await Json(await tutor.PostAsJsonAsync($"/api/studio/sections/{section}/lessons", new { title = "Reading", type = "Text" }, Ct));
        var lesson = built.GetProperty("sections")[0].GetProperty("lessons")[0].GetProperty("id").GetGuid();
        (await tutor.PutAsJsonAsync($"/api/studio/lessons/{lesson}", new { title = "Reading", type = "Text", isPreview = false, content = "# Hello" }, Ct)).EnsureSuccessStatusCode();
        (await tutor.PostAsync($"/api/studio/courses/{id}/publish", null, Ct)).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) Assert.Fail($"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }
}
