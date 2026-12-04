using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Application.Courses;
using Saas.Application.Payouts;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Domain.Courses;
using Saas.Domain.Payouts;

namespace Saas.IntegrationTests;

/// <summary>
/// The LearnLink demo seeder: a Lagos skills academy with courses, learners, sales, earnings and payouts; its logins, running it again and
/// removing it. A demo academy takes no real money: paid checkouts, refunds and payouts are refused, and its sales stay out of the admin views.
/// </summary>
[Collection(nameof(DemoCollection))]
public sealed class CourseDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Courses_seed_makes_an_academy_with_learners_and_two_months_of_sales_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        // A real academy of the same product, which removal must leave alone.
        var (_, realTenant) = await new CourseFlowTests(api).TutorAsync("RealDemoCheck");

        // The other test of this class may have seeded already: start from nothing.
        Assert.Equal(0, (await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "courses")).Code);

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "courses");
        output.WriteLine($"courses seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        var tenantId = Assert.Single(seeded.TenantIds);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(90)); // generous: a busy machine seeds slower

        var tenant = await api.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Id == tenantId, Ct));
        Assert.True(tenant.IsDemo && tenant.DemoSeededAt != null && tenant.Product == "courses" && tenant.DemoKey == "courses:main");
        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).SingleAsync(s => s.TenantId == tenantId, Ct));
        Assert.True(sub.Plan!.Code == "business" && sub.CurrentPeriodEnd == null && sub.Provider == "comp" && sub.Status == SubscriptionStatus.Active);

        var counts = await Counts(tenantId);
        Assert.InRange(counts["courses"], 7, 10);
        Assert.True(counts["published"] >= 5 && counts["drafts"] >= 1);
        Assert.True(counts["approved"] >= 3 && counts["in review"] >= 1);
        Assert.True(counts["free courses"] >= 1 && counts["paid courses"] >= 4);
        Assert.True(counts["thumbnails"] == counts["courses"]);
        Assert.True(counts["lessons"] >= 60 && counts["quiz lessons"] >= 10 && counts["previews"] >= 5);
        Assert.True(counts["resources"] >= 3);
        Assert.InRange(counts["learners"], 115, 125);
        Assert.True(counts["enrolments"] >= 200);
        Assert.True(counts["completed"] >= 20 && counts["in progress"] >= 50 && counts["not started"] >= 10);
        Assert.Equal(counts["completed"], counts["certificates"]);
        Assert.True(counts["passed attempts"] >= 50 && counts["failed attempts"] >= 10);
        Assert.True(counts["paid orders"] >= 120 && counts["refunded orders"] >= 2 && counts["failed orders"] >= 3);
        Assert.Equal(0, counts["pending orders"]); // nothing for the sales re-check to ask a provider about
        Assert.True(counts["marketplace sales"] > 0 && counts["academy sales"] > 0);
        Assert.True(counts["coupon statuses"] >= 3);
        Assert.True(counts["reviews"] >= 40 && counts["questions"] >= 15 && counts["notes"] >= 20);
        Assert.True(counts["paid payouts"] >= 2 && counts["requested payouts"] == 1 && counts["rejected payouts"] >= 1);
        Assert.Equal(0, counts["processing payouts"]);

        await api.WithDbAsync(async db =>
        {
            var courses = await db.Courses.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).ToListAsync(Ct);
            var enrollments = await db.Enrollments.IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ToListAsync(Ct);
            var lessons = await db.Lessons.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).ToListAsync(Ct);
            var progress = await db.LessonProgress.IgnoreQueryFilters().Where(p => p.TenantId == tenantId && p.CompletedAt != null).ToListAsync(Ct);
            var reviews = await db.CourseReviews.IgnoreQueryFilters().Where(r => r.TenantId == tenantId).ToListAsync(Ct);
            var orders = await db.CourseOrders.IgnoreQueryFilters().Where(o => o.TenantId == tenantId).ToListAsync(Ct);
            var earnings = await db.Earnings.IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ToListAsync(Ct);
            var coupons = await db.CourseCoupons.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).ToListAsync(Ct);
            var attempts = await db.QuizAttempts.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).ToListAsync(Ct);
            foreach (var c in courses)
            {
                // Counters agree with the rows: learners (refunds revoke), ratings.
                Assert.Equal(enrollments.Count(e => e.CourseId == c.Id && !e.Revoked), c.StudentsCount);
                var rs = reviews.Where(r => r.CourseId == c.Id).ToList();
                Assert.Equal(rs.Count, c.RatingCount);
                Assert.Equal(rs.Count == 0 ? 0 : rs.Average(r => r.Rating), c.RatingAverage, 3);
                if (c.Status == CourseStatus.Draft) Assert.DoesNotContain(enrollments, e => e.CourseId == c.Id);
            }
            // Progress agrees with completed lessons; a quiz lesson is done only after a passed attempt.
            foreach (var e in enrollments)
            {
                var total = lessons.Count(l => l.CourseId == e.CourseId);
                var done = progress.Where(p => p.EnrollmentId == e.Id).ToList();
                Assert.Equal(CourseRules.ProgressPercent(done.Count, total), e.ProgressPercent);
                Assert.Equal(done.Count == total, e.CompletedAt != null);
                foreach (var p in done.Where(p => lessons.Single(l => l.Id == p.LessonId).Type == LessonType.Quiz))
                    Assert.Contains(attempts, a => a.LessonId == p.LessonId && a.UserId == e.UserId && a.Passed);
            }
            // Attempt scores are what the grading rules give for the stored answers.
            foreach (var a in attempts)
            {
                var quiz = lessons.Single(l => l.Id == a.LessonId).Quiz!;
                var grade = CourseRules.Grade(quiz, a.Answers.ToDictionary(x => x.QuestionId));
                Assert.Equal((grade.ScorePercent, grade.Passed), (a.ScorePercent, a.Passed));
            }
            // Orders: totals, an earning per paid or refunded order (reversed when refunded), enrolments; coupons counted.
            foreach (var o in orders)
            {
                Assert.Equal(o.PriceMinor - o.DiscountMinor, o.TotalMinor);
                Assert.Equal($"crs_{o.Id:N}", o.Reference);
                var earning = earnings.SingleOrDefault(e => e.SourceId == o.Id);
                if (o.Status == OrderState.Failed) { Assert.Null(earning); continue; }
                Assert.NotNull(earning);
                var (_, fee, net) = CourseRules.Split(o.TotalMinor, o.Channel, 0);
                Assert.Equal((o.TotalMinor, fee, net, o.Status == OrderState.Refunded), (earning.GrossMinor, earning.FeeMinor, earning.NetMinor, earning.Reversed));
                var enrollment = enrollments.Single(e => e.CourseId == o.CourseId && e.UserId == o.UserId);
                Assert.Equal(o.Status == OrderState.Refunded, enrollment.Revoked);
            }
            foreach (var c in coupons)
                Assert.Equal(orders.Count(o => o.CouponCode == c.Code && o.Status != OrderState.Failed)
                    + enrollments.Count(e => e.Source == EnrollmentSource.Coupon && e.OrderId == null && c.Value == 100 && c.DiscountType == CouponDiscountType.Percent && c.CourseId == e.CourseId), c.Uses);
            Assert.All(coupons, c => Assert.True(c.MaxUses is null || c.Uses <= c.MaxUses));
            return 0;
        });

        // The ledger balances: available money covers the waiting payout, and the paid ones were covered when made.
        var ledger = await api.AsTenantAsync<PayoutService, LedgerRules.Ledger>(tenantId, s => s.LedgerAsync(Ct));
        Assert.True(ledger.AvailableMinor >= 0 && ledger.PaidOutMinor > 0 && ledger.PendingMinor > 0);

        // Logins: the tutor and three learners on plus-addresses, no passwords; every other learner on the undeliverable domain.
        var learnerIds = await api.WithDbAsync(db => db.Enrollments.IgnoreQueryFilters().Where(e => e.TenantId == tenantId).Select(e => e.UserId).Distinct().ToListAsync(Ct));
        var memberIds = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.UserId).ToListAsync(Ct));
        var people = learnerIds.Concat(memberIds).Distinct().ToList();
        var demoUsers = await api.WithDbAsync(db => db.Users.Where(u => u.IsDemo && people.Contains(u.Id)).Select(u => new { u.Email, u.PasswordHash, u.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(people.Count - 1, demoUsers.Count); // everyone but the owner was made by the seeder
        var plus = demoUsers.Where(u => u.Email!.StartsWith("guysky19+")).Select(u => u.Email!).Order().ToList();
        Assert.Equal(["guysky19+learn.tutor@gmail.com", "guysky19+learner01@gmail.com", "guysky19+learner02@gmail.com", "guysky19+learner03@gmail.com"], plus);
        Assert.All(demoUsers, u => Assert.True(u.PasswordHash is null && u.EmailConfirmed));
        Assert.All(demoUsers.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith("@demo.linksuite.invalid", u.Email));
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+learn.tutor@gmail.com");
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+learner01@gmail.com");
        Assert.Equal(seeded.Logins.Count, seeded.Logins.Select(l => (l.Business, l.Email)).Distinct().Count());
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(MemberRole.Staff, await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.User!.Email == "guysky19+learn.tutor@gmail.com").Select(m => m.Role).SingleAsync(Ct)));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // A plus-address learner signs in with an emailed code and finds their courses.
        var learner = await CodeSignInAsync("guysky19+learner01@gmail.com");
        var mine = await Json(await learner.GetAsync("/api/learn/enrollments", Ct));
        Assert.True(mine.GetArrayLength() >= 2);

        // Again without --reseed: skipped, nothing doubled. With --reseed: rebuilt with the same counts and the same accounts.
        var again = await DemoTestKit.SeedAsync(api, "courses");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await Counts(tenantId));
        var reseeded = await DemoTestKit.SeedAsync(api, "courses", reseed: true);
        Assert.False(reseeded.Skipped);
        var newTenant = Assert.Single(reseeded.TenantIds);
        var recount = await Counts(newTenant);
        Assert.Equal(counts, recount);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct)));
        Assert.Equal(demoUsers.Count, await api.WithDbAsync(db => db.Users.CountAsync(u => u.IsDemo && (u.Email!.StartsWith("guysky19+learn") || u.Email.StartsWith("learn.")), Ct)));

        // Removal: the academy, its rows and its demo accounts go; the owner and the real academy stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "courses");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "courses", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Enrollments.IgnoreQueryFilters().AnyAsync(e => e.TenantId == newTenant, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Earnings.IgnoreQueryFilters().AnyAsync(e => e.TenantId == newTenant, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email!.StartsWith("guysky19+learn"), Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email!.StartsWith("learn.") && u.Email.EndsWith("@demo.linksuite.invalid"), Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.Academies.IgnoreQueryFilters().AnyAsync(a => a.TenantId == realTenant, Ct)));
    }

    [Fact]
    public async Task A_demo_academy_takes_no_real_money_but_free_enrolment_works()
    {
        await DemoTestKit.EnsureOwnerAsync(api);
        await DemoTestKit.SeedAsync(api, "courses");
        var tenantId = await api.WithDbAsync(db => db.Tenants.Where(t => t.DemoKey == "courses:main").Select(t => t.Id).SingleAsync(Ct));
        var courses = await api.WithDbAsync(db => db.Courses.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && c.Status == CourseStatus.Published).ToListAsync(Ct));
        var paid = courses.First(c => !c.IsFree);
        var free = courses.First(c => c.IsFree);

        // Checkout: a paid course is refused before any order or payment starts; a free one enrols.
        var learner = await new CourseFlowTests(api).LearnerAsync("DemoBuyer");
        var initialised = api.Gateway.Initialized.Count;
        var refused = await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = paid.Id }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("demo_business", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(initialised, api.Gateway.Initialized.Count);
        var learnerId = await api.WithDbAsync(db => db.Users.Where(u => u.FullName == "DemoBuyer Learner").OrderByDescending(u => u.CreatedAt).Select(u => u.Id).FirstAsync(Ct));
        Assert.False(await api.WithDbAsync(db => db.CourseOrders.IgnoreQueryFilters().AnyAsync(o => o.UserId == learnerId, Ct)));
        var enrolled = await Json(await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = free.Id }, Ct));
        Assert.True(enrolled.GetProperty("enrolled").GetBoolean());

        // Refunds: a seeded "paid" order is a record only; neither Finance nor the tutor can send a refund for it.
        var order = await api.WithDbAsync(db => db.CourseOrders.IgnoreQueryFilters().FirstAsync(o => o.TenantId == tenantId && o.Status == OrderState.Paid, Ct));
        using (var scope = api.Services.CreateScope())
        {
            var ex = await Assert.ThrowsAsync<ConflictException>(() => scope.ServiceProvider.GetRequiredService<CourseRefunds>().AdminRefundAsync(order.Id, Ct));
            Assert.Equal(DemoRules.PaymentRefused, ex.Message);
        }
        Assert.Equal(OrderState.Paid, await api.WithDbAsync(db => db.CourseOrders.IgnoreQueryFilters().Where(o => o.Id == order.Id).Select(o => o.Status).SingleAsync(Ct)));

        // Payouts: the academy can't request one, Finance can't send one, and the transfer re-check never touches one.
        var account = new PayoutAccount { BankName = "Guaranty Trust Bank", AccountNumber = "0123456789", AccountName = "ADA LOVELACE", BankCode = "058", RecipientCode = "RCP_demo" };
        var request = await Assert.ThrowsAsync<ConflictException>(() =>
            api.AsTenantAsync<PayoutService, PayoutDto>(tenantId, s => s.RequestAsync(500_000, account, "NGN", Ct)));
        Assert.Equal(DemoRules.PaymentRefused, request.Message);

        var waiting = await api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().SingleAsync(p => p.TenantId == tenantId && p.Status == PayoutStatus.Requested, Ct));
        var transfers = api.PaystackTransfers.TransferCalls.Count;
        using (var scope = api.PayoutsHost.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<PayoutAdminService>();
            var send = await Assert.ThrowsAsync<ConflictException>(() => admin.SendAsync(waiting.Id, Ct));
            Assert.Equal(DemoRules.PaymentRefused, send.Message);
            // Not in Finance's payout queue.
            Assert.DoesNotContain(await admin.ListAsync(null, Ct), p => p.Id == waiting.Id);
        }
        // Even a demo payout somehow in flight is never verified or sent again by the re-check.
        await api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().Where(p => p.Id == waiting.Id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Status, PayoutStatus.Processing).SetProperty(p => p.TransferReference, $"po_{waiting.Id:N}")
            .SetProperty(p => p.TransferSentAt, DateTimeOffset.UtcNow.AddDays(-1)), Ct));
        try
        {
            using var scope = api.PayoutsHost.Services.CreateScope();
            var admin = scope.ServiceProvider.GetRequiredService<PayoutAdminService>();
            api.PaystackTransfers.AnswerNextVerify($"po_{waiting.Id:N}", HttpStatusCode.NotFound, "Transfer not found");
            await admin.RecheckTransfersAsync(DateTimeOffset.UtcNow, Ct);
            Assert.False(await admin.RecheckTransferAsync(waiting.Id, Ct));
            Assert.Equal(transfers, api.PaystackTransfers.TransferCalls.Count);
            Assert.Equal(PayoutStatus.Processing, await api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().Where(p => p.Id == waiting.Id).Select(p => p.Status).SingleAsync(Ct)));
        }
        finally
        {
            api.PaystackTransfers.VerifyAnswers.TryRemove($"po_{waiting.Id:N}", out _);
            await api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().Where(p => p.Id == waiting.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, PayoutStatus.Requested).SetProperty(p => p.TransferReference, (string?)null).SetProperty(p => p.TransferSentAt, (DateTimeOffset?)null), Ct));
        }

        // The courses admin overview leaves the demo academy's sales, fees, academies, courses, learners and payouts out.
        var withoutDemo = await OverviewAsync();
        await SetDemoAsync(tenantId, false);
        AdminOverviewDto withDemo;
        try
        {
            withDemo = await OverviewAsync();
        }
        finally
        {
            await SetDemoAsync(tenantId, true);
        }
        var monthStart = new DateTimeOffset(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var demoMonth = await api.WithDbAsync(db => db.Earnings.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && e.Source == EarningSource.CourseOrder && !e.Reversed && e.CreatedAt >= monthStart)
            .GroupBy(e => 1).Select(g => new { Gross = g.Sum(e => e.GrossMinor), Fee = g.Sum(e => e.FeeMinor) }).FirstOrDefaultAsync(Ct));
        Assert.Equal(withDemo.SalesThisMonthMinor - (demoMonth?.Gross ?? 0), withoutDemo.SalesThisMonthMinor);
        Assert.Equal(withDemo.PlatformFeesThisMonthMinor - (demoMonth?.Fee ?? 0), withoutDemo.PlatformFeesThisMonthMinor);
        Assert.Equal(withDemo.Academies - 1, withoutDemo.Academies);
        Assert.Equal(withDemo.PendingPayouts - 1, withoutDemo.PendingPayouts);
        Assert.True(withDemo.Courses > withoutDemo.Courses && withDemo.Learners > withoutDemo.Learners);

        // Platform money: none of the demo academy's course orders are listed.
        using (var scope = api.Services.CreateScope())
        {
            var money = await scope.ServiceProvider.GetRequiredService<PlatformMoneyService>().PaymentsAsync("courses", null, null, null, 1, 100, Ct);
            Assert.DoesNotContain(money.Items, p => p.BusinessId == tenantId);
        }
    }

    private async Task<AdminOverviewDto> OverviewAsync()
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CourseAdminService>().OverviewAsync(Ct);
    }

    private Task SetDemoAsync(Guid tenantId, bool demo) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, demo), Ct));

    private async Task<HttpClient> CodeSignInAsync(string email)
    {
        var client = api.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/otp/request", new { email }, Ct)).EnsureSuccessStatusCode();
        var response = await client.PostAsJsonAsync("/api/auth/learner/otp/verify", new { email, code = await api.LatestCodeAsync(email) }, Ct);
        response.EnsureSuccessStatusCode();
        var auth = await Json(response);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);

    private Task<Dictionary<string, int>> Counts(Guid t) => api.WithDbAsync(async db =>
    {
        var courses = db.Courses.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var orders = db.CourseOrders.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var enrollments = db.Enrollments.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var payouts = db.Payouts.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var attempts = db.QuizAttempts.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var now = DateTimeOffset.UtcNow;
        var coupons = await db.CourseCoupons.IgnoreQueryFilters().Where(x => x.TenantId == t).ToListAsync(Ct);
        return new Dictionary<string, int>
        {
            ["courses"] = await courses.CountAsync(Ct),
            ["published"] = await courses.CountAsync(c => c.Status == CourseStatus.Published, Ct),
            ["drafts"] = await courses.CountAsync(c => c.Status == CourseStatus.Draft, Ct),
            ["approved"] = await courses.CountAsync(c => c.MarketplaceStatus == MarketplaceStatus.Approved, Ct),
            ["in review"] = await courses.CountAsync(c => c.MarketplaceStatus == MarketplaceStatus.InReview, Ct),
            ["free courses"] = await courses.CountAsync(c => c.IsFree, Ct),
            ["paid courses"] = await courses.CountAsync(c => !c.IsFree && c.PriceMinor > 0, Ct),
            ["thumbnails"] = await courses.CountAsync(c => c.ThumbnailUrl != null, Ct),
            ["lessons"] = await db.Lessons.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["quiz lessons"] = await db.Lessons.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Type == LessonType.Quiz, Ct),
            ["previews"] = await db.Lessons.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.IsPreview, Ct),
            ["resources"] = await db.LessonResources.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["learners"] = await enrollments.Select(e => e.UserId).Distinct().CountAsync(Ct),
            ["enrolments"] = await enrollments.CountAsync(Ct),
            ["completed"] = await enrollments.CountAsync(e => e.CompletedAt != null, Ct),
            ["in progress"] = await enrollments.CountAsync(e => e.CompletedAt == null && e.ProgressPercent > 0, Ct),
            ["not started"] = await enrollments.CountAsync(e => e.ProgressPercent == 0, Ct),
            ["certificates"] = await db.Certificates.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["passed attempts"] = await attempts.CountAsync(a => a.Passed, Ct),
            ["failed attempts"] = await attempts.CountAsync(a => !a.Passed, Ct),
            ["paid orders"] = await orders.CountAsync(o => o.Status == OrderState.Paid, Ct),
            ["refunded orders"] = await orders.CountAsync(o => o.Status == OrderState.Refunded, Ct),
            ["failed orders"] = await orders.CountAsync(o => o.Status == OrderState.Failed, Ct),
            ["pending orders"] = await orders.CountAsync(o => o.Status == OrderState.Pending, Ct),
            ["marketplace sales"] = await orders.CountAsync(o => o.Status == OrderState.Paid && o.Channel == SaleChannel.Marketplace, Ct),
            ["academy sales"] = await orders.CountAsync(o => o.Status == OrderState.Paid && o.Channel == SaleChannel.Academy, Ct),
            ["coupon statuses"] = coupons.Select(c => !c.IsActive ? "off" : c.ExpiresAt <= now ? "expired" : c.MaxUses <= c.Uses ? "used up" : "active").Distinct().Count(),
            ["reviews"] = await db.CourseReviews.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["questions"] = await db.LessonQuestions.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["notes"] = await db.LessonNotes.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["paid payouts"] = await payouts.CountAsync(p => p.Status == PayoutStatus.Paid, Ct),
            ["requested payouts"] = await payouts.CountAsync(p => p.Status == PayoutStatus.Requested, Ct),
            ["rejected payouts"] = await payouts.CountAsync(p => p.Status == PayoutStatus.Rejected, Ct),
            ["processing payouts"] = await payouts.CountAsync(p => p.Status == PayoutStatus.Processing, Ct),
        };
    });
}
