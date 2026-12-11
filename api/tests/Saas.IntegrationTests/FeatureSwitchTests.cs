using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Api.Infrastructure;
using Saas.Application.Billing;
using Saas.Application.Platform;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// The admin console's feature switches: every feature of every app is in <see cref="FeatureCatalogue"/>; a super admin sets each one to
/// Default (the plans decide), Off or On for everyone, or on only for chosen plans, and forces it on or off for named businesses and
/// users. A user override beats a business override, which beats the rule. Routes of a feature that is off answer 403 feature_off; a
/// feature the plan leaves out answers 402 plan_limit; numeric plan limits still apply. The apps read <c>GET /api/me/features</c>.
/// Tests that set a rule for everyone put it back to Default before they finish (the suite shares one database).
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class FeatureSwitchTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode} {text}");
        var body = JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
        return body.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    private async Task<HttpClient> SuperAsync() => (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin)).Client;

    private static Task<HttpResponseMessage> SetRuleAsync(HttpClient super, string key, string mode = "Default", Guid[]? planIds = null,
        Guid[]? businessesOn = null, Guid[]? businessesOff = null, Guid[]? usersOn = null, Guid[]? usersOff = null, string? note = null) =>
        super.PutAsJsonAsync($"/api/platform/features/{key}", new { mode, planIds, businessesOn, businessesOff, usersOn, usersOff, note }, Ct);

    private async Task<(HttpClient Owner, Guid TenantId, Guid OwnerId)> BusinessAsync(string product, string name)
    {
        HttpClient client;
        JsonElement auth;
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray());
        if (product == Products.WhatsAppOrders) (client, auth) = await api.SignupAsync(name.Replace(" ", ""));
        else
        {
            client = api.CreateClient();
            var email = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}@example.com";
            var response = await api.SignUpAsync(client, "/api/auth/signup",
                new { fullName = $"{name} Owner", email, password = "orchid-lantern-73", country = "NG", product, businessName = $"{name} {Guid.NewGuid().ToString("N")[..4]}" }, Ct);
            auth = await Json(response);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        }
        return (client, auth.GetProperty("tenant").GetProperty("id").GetGuid(), auth.GetProperty("user").GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> FeaturesAsync(HttpClient client) => await Json(await client.GetAsync("/api/me/features", Ct));

    private static List<string> List(JsonElement features, string state) =>
        features.GetProperty(state).EnumerateArray().Select(x => x.GetString()!).ToList();

    // The catalogue

    [Fact]
    public void The_catalogue_covers_every_app_with_unique_keys_and_known_plan_limits()
    {
        Assert.Equal(FeatureCatalogue.All.Count, FeatureCatalogue.All.Select(f => f.Key).Distinct().Count());
        foreach (var product in Products.All.Append(FeatureCatalogue.Platform))
            Assert.True(FeatureCatalogue.All.Count(f => f.Product == product) >= 2, $"{product} has too few features");
        foreach (var f in FeatureCatalogue.All)
        {
            Assert.Matches("^[a-z]+\\.[a-z_]+$", f.Key);
            Assert.StartsWith(f.Product == Products.WhatsAppOrders ? "orders." : f.Product == Products.Invoices ? "invoices." : f.Product == Products.Bookings ? "bookings."
                : f.Product == Products.Courses ? "courses." : f.Product + ".", f.Key);
            if (f.GateKey is { } gate) Assert.Contains(FeatureCatalogue.LimitsFor(f.Product), l => l.Key == gate && l.Kind == LimitKind.Switch);
            if (f.CountKey is { } count) Assert.Contains(FeatureCatalogue.LimitsFor(f.Product), l => l.Key == count);
        }
        // The spec's named features are all there.
        foreach (var key in new[] { "orders.inventory", "orders.online_payments", "orders.staff_seats", "orders.custom_domain", "invoices.recurring",
                     "invoices.reminders", "invoices.payment_links", "invoices.expenses", "bookings.deposits", "courses.marketplace", "property.boosts",
                     "property.banners", "property.projects", "property.short_lets", "school.cbt", "school.theory_cbt", "school.library", "school.transport",
                     "school.hostel", "school.payroll", "school.branches", "school.subject_attendance", "school.homework_submissions", "school.play",
                     "school.class_devices", "care.lab", "care.pharmacy", "care.hmo", "care.maternity", "care.theatre", "care.telemedicine", "care.branches",
                     "care.portal", "platform.sms", "platform.push" })
            Assert.NotNull(FeatureCatalogue.Find(key));
    }

    [Fact]
    public async Task Every_seeded_plan_limit_is_in_the_registry_and_every_feature_route_is_a_real_route()
    {
        var plans = await api.WithDbAsync(db => db.Plans.AsNoTracking().ToListAsync(Ct));
        foreach (var p in plans.Where(p => Products.All.Contains(p.Product)))
            foreach (var key in p.Limits.Keys.Where(k => !k.StartsWith(FeatureCatalogue.MembershipPrefix)))
                Assert.True(FeatureCatalogue.LimitsFor(p.Product).Any(l => l.Key == key), $"{p.Product} limit {key} is missing from FeatureCatalogue.Limits");

        _ = api.CreateClient();
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var templates = endpoints.Select(e => e.RoutePattern.RawText!).Where(t => t is not null).ToList();
        foreach (var f in FeatureCatalogue.All)
            foreach (var route in f.Routes)
                Assert.True(templates.Any(t => FeatureCatalogue.Matches(route, t)), $"{f.Key}: no API route matches {route}");
        // Every explicit RequireFeature names a catalogue feature, and gates its endpoints.
        foreach (var e in endpoints.Where(e => e.Metadata.GetMetadata<RequiresFeatureMetadata>() is not null))
            Assert.NotEmpty(FeatureGateMiddleware.KeysFor(e));
        var library = endpoints.First(e => e.RoutePattern.RawText == "/api/school/library/books");
        Assert.Contains("school.library", FeatureGateMiddleware.KeysFor(library));
        var transport = endpoints.First(e => e.RoutePattern.RawText!.StartsWith("/api/school/transport/buses"));
        Assert.Contains("school.transport", FeatureGateMiddleware.KeysFor(transport));
    }

    // Precedence

    [Fact]
    public void User_overrides_beat_business_overrides_which_beat_the_rule()
    {
        var f = FeatureCatalogue.Find("school.library")!;
        Guid t1 = Guid.NewGuid(), t2 = Guid.NewGuid(), u1 = Guid.NewGuid(), u2 = Guid.NewGuid();
        var empty = new FeatureControlSnapshot(new Dictionary<string, FeatureRuleSnapshot>(), new Dictionary<Guid, PlanView>(), new HashSet<string>());
        FeatureRuleSnapshot Rule(FeatureRuleMode mode, Guid[]? bOn = null, Guid[]? bOff = null, Guid[]? uOn = null, Guid[]? uOff = null, Guid[]? plans = null) =>
            new(f.Key, mode, (plans ?? []).ToHashSet(), (bOn ?? []).ToHashSet(), (bOff ?? []).ToHashSet(), (uOn ?? []).ToHashSet(), (uOff ?? []).ToHashSet());
        FeatureDecision D(FeatureRuleSnapshot? r, Guid t, Guid? u, PlanView? p = null) => FeatureRulesEngine.Decide(f, r, empty, t, u, p);

        var off = Rule(FeatureRuleMode.Off, bOn: [t1], uOn: [u2], uOff: [u1]);
        Assert.Equal(("user_off", FeatureState.Off), (D(off, t1, u1).Reason, D(off, t1, u1).State)); // user off beats business on
        Assert.Equal(("business_on", FeatureState.On), (D(off, t1, Guid.NewGuid()).Reason, D(off, t1, null).State));
        Assert.Equal(("user_on", FeatureState.On), (D(off, t2, u2).Reason, D(off, t2, u2).State)); // user on beats the rule
        Assert.Equal(("rule_off", FeatureState.Off), (D(off, t2, null).Reason, D(off, t2, null).State));

        var on = Rule(FeatureRuleMode.On, bOff: [t1]);
        Assert.Equal(FeatureState.Off, D(on, t1, u1).State);
        Assert.Equal("rule_on", D(on, t2, u1).Reason);

        var free = new PlanView(Guid.NewGuid(), "school", "free", "Free", new Dictionary<string, long>());
        var premium = new PlanView(Guid.NewGuid(), "school", "premium", "Premium", new Dictionary<string, long> { [FeatureCatalogue.MembershipKey(f.Key)] = 0 });
        var plans = Rule(FeatureRuleMode.Plans, plans: [premium.Id]);
        Assert.Equal(("plan_listed", FeatureState.On), (D(plans, t2, null, premium).Reason, D(plans, t2, null, premium).State));
        Assert.Equal(("plan_not_listed", FeatureState.Upgrade), (D(plans, t2, null, free).Reason, D(plans, t2, null, free).State));
        // Default: the plan's membership (missing = included; 0 = left out) and, for a gated feature, its on/off limit.
        Assert.Equal(FeatureState.On, D(null, t2, null, free).State);
        Assert.Equal(("plan_excludes", FeatureState.Upgrade), (D(null, t2, null, premium).Reason, D(null, t2, null, premium).State));
        var coupons = FeatureCatalogue.Find("courses.coupons")!;
        Assert.Equal(FeatureState.Upgrade, FeatureRulesEngine.Decide(coupons, null, empty, t2, null,
            new PlanView(Guid.NewGuid(), "courses", "free", "Free", new Dictionary<string, long> { [LimitKeys.Coupons] = 0 })).State);
    }

    [Fact]
    public async Task A_user_override_beats_the_business_override_which_beats_the_rule_through_the_api()
    {
        var super = await SuperAsync();
        var kit = new SchoolKit(api);
        var a = await kit.SchoolAsync("Switch School A");
        var b = await kit.SchoolAsync("Switch School B");
        var (teacher, teacherId) = await kit.StaffAsync(a, MemberRole.Staff, "Teacher");
        var bOwner = await kit.OwnerIdAsync(b);
        try
        {
            await Json(await SetRuleAsync(super, "school.library", "Off", businessesOn: [a.TenantId], usersOff: [teacherId], usersOn: [bOwner]));

            Assert.Equal(HttpStatusCode.OK, (await a.Owner.GetAsync("/api/school/library/books", Ct)).StatusCode); // business on beats Off
            Assert.Contains("school.library", List(await FeaturesAsync(a.Owner), "on"));
            Assert.Contains("school.library", List(await FeaturesAsync(teacher), "off")); // user off beats business on
            Assert.Contains("school.library", List(await FeaturesAsync(b.Owner), "on")); // user on beats the rule
            Assert.Equal(HttpStatusCode.OK, (await b.Owner.GetAsync("/api/school/library/books", Ct)).StatusCode);

            var c = await kit.SchoolAsync("Switch School C"); // nobody named: the rule
            Assert.Equal("feature_off", await CodeOf(await c.Owner.GetAsync("/api/school/library/books", Ct), HttpStatusCode.Forbidden));
            var problem = await (await c.Owner.GetAsync("/api/school/library/loans", Ct)).Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
            Assert.Equal("school.library", problem.GetProperty("feature").GetString());
            Assert.Contains("Library is turned off", problem.GetProperty("detail").GetString());
            Assert.Contains("school.library", List(await FeaturesAsync(c.Owner), "off"));

            // Why: the console explains each decision.
            var why = await Json(await super.GetAsync($"/api/platform/features/effective?businessId={a.TenantId}&userId={teacherId}", Ct));
            var library = why.GetProperty("features").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "school.library");
            Assert.Equal(("Off", "user_off"), (library.GetProperty("state").GetString(), library.GetProperty("reason").GetString()));
            Assert.Contains(why.GetProperty("members").EnumerateArray(), m => m.GetProperty("userId").GetGuid() == teacherId);
            var forOwner = await Json(await super.GetAsync($"/api/platform/features/effective?businessId={a.TenantId}", Ct));
            Assert.Equal("business_on", forOwner.GetProperty("features").EnumerateArray().Single(x => x.GetProperty("key").GetString() == "school.library")
                .GetProperty("reason").GetString());
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.library"));
        }
        Assert.Equal(HttpStatusCode.OK, (await b.Owner.GetAsync("/api/school/library/books", Ct)).StatusCode);
        Assert.False(await api.WithDbAsync(db => db.FeatureRules.AnyAsync(r => r.Key == "school.library", Ct))); // Default again: no row
    }

    // Enforcement in every product

    [Fact]
    public async Task A_feature_turned_off_for_a_business_is_refused_on_its_routes_in_every_product()
    {
        var super = await SuperAsync();
        var care = new CareKit(api);
        var cases = new (string Product, string Feature, string Route)[]
        {
            (Products.WhatsAppOrders, "orders.delivery_zones", "/api/delivery-zones"),
            (Products.Invoices, "invoices.quotes", "/api/quotes"),
            (Products.Bookings, "bookings.customers", "/api/booking-customers"),
            (Products.Courses, "courses.qa", "/api/studio/questions"),
            (Products.Property, "property.short_lets", "/api/property/stays"),
            (Products.School, "school.transport", "/api/school/transport/buses"),
            (Products.Care, "care.lab", "/api/care/lab/tests"),
            (Products.Invoices, "platform.sms", "/api/sms"),
        };
        foreach (var (product, feature, route) in cases)
        {
            HttpClient owner;
            Guid tenantId;
            if (product == Products.Care)
            {
                var clinic = await care.ClinicAsync($"Switch Clinic {Guid.NewGuid():N}"[..20]);
                (owner, tenantId) = (clinic.Owner, clinic.TenantId);
            }
            else (owner, tenantId, _) = await BusinessAsync(product, $"Switch {feature.Split('.')[1]}");

            Assert.True((await owner.GetAsync(route, Ct)).IsSuccessStatusCode, $"{feature}: {route} should work before the switch");
            await Json(await SetRuleAsync(super, feature, businessesOff: [tenantId]));
            Assert.Equal("feature_off", await CodeOf(await owner.GetAsync(route, Ct), HttpStatusCode.Forbidden));
            Assert.Contains(feature, List(await FeaturesAsync(owner), "off"));
            await Json(await SetRuleAsync(super, feature));
            Assert.True((await owner.GetAsync(route, Ct)).IsSuccessStatusCode, $"{feature}: {route} should work again");
        }
    }

    [Fact]
    public async Task A_feature_on_for_a_business_lifts_its_on_off_plan_limit_but_numeric_limits_still_apply()
    {
        var super = await SuperAsync();
        var (owner, tenantId, _) = await BusinessAsync(Products.WhatsAppOrders, "SwitchStock");
        // Free OrderLink has no stock tracking: the services' own plan check, unchanged under Default.
        Assert.False((await Json(await owner.GetAsync("/api/inventory", Ct))).GetProperty("enabled").GetBoolean());
        Assert.Equal("plan_limit", await CodeOf(await owner.PutAsJsonAsync("/api/inventory/settings", new { lowStockThreshold = 4 }, Ct), HttpStatusCode.PaymentRequired));
        Assert.Contains("orders.inventory", List(await FeaturesAsync(owner), "upgrade"));

        await Json(await SetRuleAsync(super, "orders.inventory", businessesOn: [tenantId]));
        Assert.True((await Json(await owner.GetAsync("/api/inventory", Ct))).GetProperty("enabled").GetBoolean());
        await Json(await owner.PutAsJsonAsync("/api/inventory/settings", new { lowStockThreshold = 4 }, Ct));
        Assert.Contains("orders.inventory", List(await FeaturesAsync(owner), "on"));
        var billing = await Json(await owner.GetAsync("/api/billing", Ct));
        Assert.Equal(1, billing.GetProperty("currentPlan").GetProperty("limits").GetProperty("inventory").GetInt64()); // the plan the app reads includes stock
        await Json(await SetRuleAsync(super, "orders.inventory"));

        // Projects on for a free agency: still no project pages, because the plan's projects limit is 0.
        var kit = new PropertyKit(api);
        var agency = await kit.AgencyAsync("Switch Developer", verified: true);
        await Json(await SetRuleAsync(super, "property.projects", businessesOn: [agency.TenantId]));
        try
        {
            var body = new Dictionary<string, object?>
            {
                ["name"] = "Switch Estate", ["description"] = "A gated estate of terraces, ten minutes from the toll gate, with good roads.",
                ["locationId"] = await kit.LocationAsync("lekki-lagos"), ["address"] = "Off Orchid Road", ["lat"] = 6.43, ["lng"] = 3.52, ["stage"] = "UnderConstruction",
                ["phases"] = Array.Empty<object>(), ["houseTypes"] = new object[] { new { name = "4-bed terrace", bedrooms = 4, sizeSqm = 220, priceMinor = 85_000_000_00L } },
                ["paymentPlans"] = Array.Empty<object>(),
            };
            Assert.Equal("plan_limit", await CodeOf(await agency.Client.PostAsJsonAsync("/api/property/projects", body, Ct), HttpStatusCode.PaymentRequired));
            Assert.Equal(HttpStatusCode.OK, (await agency.Client.GetAsync("/api/property/projects", Ct)).StatusCode);
        }
        finally
        {
            await Json(await SetRuleAsync(super, "property.projects"));
        }
    }

    [Fact]
    public async Task On_only_for_selected_plans_follows_the_business_plan_and_off_for_everyone_reaches_everyone()
    {
        var super = await SuperAsync();
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Switch Plans School");
        var premium = await api.WithDbAsync(db => db.Plans.FirstAsync(p => p.Product == Products.School && p.Code == "premium", Ct));
        var care = await api.WithDbAsync(db => db.Plans.FirstAsync(p => p.Product == Products.Care && p.Code == "clinic", Ct));
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.payroll", "Plans", planIds: [care.Id])).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.payroll", "Plans")).StatusCode);
            await Json(await SetRuleAsync(super, "school.payroll", "Plans", planIds: [premium.Id]));

            var refused = await school.Owner.GetAsync("/api/school/payroll/runs", Ct);
            Assert.Equal("plan_limit", await CodeOf(refused, HttpStatusCode.PaymentRequired));
            Assert.Contains("school.payroll", List(await FeaturesAsync(school.Owner), "upgrade"));

            await api.MakeProAsync(school.TenantId, Products.School, "premium");
            Assert.Equal(HttpStatusCode.OK, (await school.Owner.GetAsync("/api/school/payroll/runs", Ct)).StatusCode);
            Assert.Contains("school.payroll", List(await FeaturesAsync(school.Owner), "on"));

            await Json(await SetRuleAsync(super, "school.payroll", "Off"));
            Assert.Equal("feature_off", await CodeOf(await school.Owner.GetAsync("/api/school/payroll/runs", Ct), HttpStatusCode.Forbidden));
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.payroll"));
        }
        Assert.Equal(HttpStatusCode.OK, (await school.Owner.GetAsync("/api/school/payroll/runs", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_student_token_is_gated_by_its_school()
    {
        var super = await SuperAsync();
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Switch Student School");
        var student = await kit.StudentLoginAsync(school, await kit.StudentAsync(school, await kit.ClassAsync(school), "Ada"));
        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync("/api/student/timetable", Ct)).StatusCode);
        await Json(await SetRuleAsync(super, "school.timetable", businessesOff: [school.TenantId]));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await student.GetAsync("/api/student/timetable", Ct), HttpStatusCode.Forbidden));
            Assert.Contains("school.timetable", List(await FeaturesAsync(student), "off")); // the student app hides it too
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.timetable"));
        }
    }

    // Plans

    [Fact]
    public async Task Plan_feature_membership_applies_to_new_subscriptions_and_to_current_ones_when_finance_applies_it()
    {
        var super = await SuperAsync();
        var finance = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance)).Client;
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Switch Membership School");
        var code = $"fs-{Guid.NewGuid():N}"[..12];
        var plan = await Json(await finance.PostAsJsonAsync("/api/platform/plans", new
        {
            product = "school", code, name = "Switch Test", priceMinor = 0, isHidden = true, sortOrder = 90,
            limits = new Dictionary<string, long> { ["students"] = 50, ["team_seats"] = 3, [FeatureCatalogue.MembershipKey("school.hostel")] = 1 },
            features = new[] { "Everything" },
        }, Ct));
        var planId = plan.GetProperty("id").GetGuid();
        // Membership keys are checked.
        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PutAsJsonAsync($"/api/platform/plans/{planId}", new
        {
            product = "school", code, name = "Switch Test", priceMinor = 0, isHidden = true, sortOrder = 90,
            limits = new Dictionary<string, long> { [FeatureCatalogue.MembershipKey("care.lab")] = 0 },
        }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await finance.PostAsJsonAsync($"/api/platform/businesses/{school.TenantId}/comp",
            new { planCode = code, until = DateTimeOffset.UtcNow.AddDays(30), reason = "Feature switch membership test." }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await school.Owner.GetAsync("/api/school/hostels", Ct)).StatusCode);

        // Leaving it out of the plan reaches new subscriptions only; this one keeps what it was given.
        await Json(await finance.PutAsJsonAsync($"/api/platform/plans/{planId}", new
        {
            product = "school", code, name = "Switch Test", priceMinor = 0, isHidden = true, sortOrder = 90,
            limits = new Dictionary<string, long> { ["students"] = 50, ["team_seats"] = 3, [FeatureCatalogue.MembershipKey("school.hostel")] = 0 },
            features = new[] { "Everything" },
        }, Ct));
        Assert.Equal(HttpStatusCode.OK, (await school.Owner.GetAsync("/api/school/hostels", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PostAsJsonAsync($"/api/platform/plans/{planId}/apply-to-subscribers", new { reason = "x" }, Ct)).StatusCode);
        var applied = await Json(await finance.PostAsJsonAsync($"/api/platform/plans/{planId}/apply-to-subscribers",
            new { reason = "Hostel is leaving this plan for everyone." }, Ct));
        Assert.Equal(1, applied.GetProperty("updated").GetInt32());
        Assert.Equal("plan_limit", await CodeOf(await school.Owner.GetAsync("/api/school/hostels", Ct), HttpStatusCode.PaymentRequired));
        Assert.Contains("school.hostel", List(await FeaturesAsync(school.Owner), "upgrade"));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "plan.apply_to_subscribers" && a.EntityId == planId.ToString(), Ct)));

        // A business override still wins over the plan.
        await Json(await SetRuleAsync(super, "school.hostel", businessesOn: [school.TenantId]));
        Assert.Equal(HttpStatusCode.OK, (await school.Owner.GetAsync("/api/school/hostels", Ct)).StatusCode);
        await Json(await SetRuleAsync(super, "school.hostel"));

        var catalogue = await Json(await finance.GetAsync("/api/platform/features/catalogue", Ct));
        var orders = catalogue.EnumerateArray().Single(p => p.GetProperty("product").GetString() == Products.WhatsAppOrders);
        Assert.Contains(orders.GetProperty("limits").EnumerateArray(), l => l.GetProperty("key").GetString() == LimitKeys.Inventory);
        Assert.Contains(orders.GetProperty("features").EnumerateArray(), f => f.GetProperty("key").GetString() == "orders.inventory");
    }

    [Fact]
    public async Task Features_switched_by_a_plan_limit_take_business_overrides_only_and_their_limits_never_follow_the_caller()
    {
        var super = await SuperAsync();
        var (owner, tenantId, ownerId) = await BusinessAsync(Products.WhatsAppOrders, "SwitchUserGate");

        // A user override on a feature switched by an on/off plan limit would change the limit for the whole business while that user
        // calls: refused, with the way to do it instead.
        var refused = await super.PutAsJsonAsync("/api/platform/features/orders.inventory",
            new { mode = "Default", usersOn = new[] { ownerId } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("per business", await refused.Content.ReadAsStringAsync(Ct));
        // Features without a plan limit still take user overrides.
        await Json(await SetRuleAsync(super, "bookings.reports", usersOn: [ownerId]));
        await Json(await SetRuleAsync(super, "bookings.reports"));

        // A user override saved before this rule existed doesn't reach the plan limits.
        await api.WithDbAsync(async db =>
        {
            db.FeatureRules.Add(new FeatureRule { Key = "orders.inventory", UsersOn = [ownerId] });
            return await db.SaveChangesAsync(Ct);
        });
        api.Services.GetRequiredService<FeatureControlCache>().Invalidate();
        try
        {
            Assert.False((await Json(await owner.GetAsync("/api/inventory", Ct))).GetProperty("enabled").GetBoolean());
            var billing = await Json(await owner.GetAsync("/api/billing", Ct));
            var limits = billing.GetProperty("currentPlan").GetProperty("limits");
            Assert.Equal(0, limits.TryGetProperty("inventory", out var inventory) ? inventory.GetInt64() : 0);
        }
        finally
        {
            await api.WithDbAsync(db => db.FeatureRules.Where(r => r.Key == "orders.inventory").ExecuteDeleteAsync(Ct));
            api.Services.GetRequiredService<FeatureControlCache>().Invalidate();
        }
    }

    [Fact]
    public async Task Apply_to_subscribers_copies_limits_and_features_only_never_the_price_or_currency()
    {
        var finance = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance)).Client;
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Apply Price School");
        var code = $"ap-{Guid.NewGuid():N}"[..12];
        object Body(long price, long students) => new
        {
            product = "school", code, name = "Apply Price", priceMinor = price, isHidden = true, sortOrder = 91,
            limits = new Dictionary<string, long> { ["students"] = students, ["team_seats"] = 3 }, features = new[] { $"{students} students" },
        };
        var planId = (await Json(await finance.PostAsJsonAsync("/api/platform/plans", Body(5_000_00, 50), Ct))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await finance.PostAsJsonAsync($"/api/platform/businesses/{school.TenantId}/comp",
            new { planCode = code, until = DateTimeOffset.UtcNow.AddDays(30), reason = "Apply price test." }, Ct)).StatusCode);
        // A subscription from before prices were frozen on it: no price or currency of its own.
        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == school.TenantId && s.PlanId == planId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PriceMinor, (long?)null).SetProperty(x => x.Currency, (string?)null), Ct));

        await Json(await finance.PutAsJsonAsync($"/api/platform/plans/{planId}", Body(9_999_00, 80), Ct));
        await Json(await finance.PostAsJsonAsync($"/api/platform/plans/{planId}/apply-to-subscribers", new { reason = "More students for everyone." }, Ct));

        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.TenantId == school.TenantId && s.PlanId == planId, Ct));
        Assert.Equal(80, sub.Limits!["students"]);
        Assert.Equal(["80 students"], sub.Features!);
        Assert.Null(sub.PriceMinor);
        Assert.Null(sub.Currency);
    }

    // Cache, audit, roles, validation

    [Fact]
    public async Task A_save_takes_effect_at_once_and_is_audited_with_before_and_after()
    {
        var super = await SuperAsync();
        var (owner, tenantId, ownerId) = await BusinessAsync(Products.Bookings, "SwitchCache");
        Assert.Contains("bookings.reports", List(await FeaturesAsync(owner), "on")); // fills the cache
        await Json(await SetRuleAsync(super, "bookings.reports", businessesOff: [tenantId], note: "Customer asked."));
        Assert.Contains("bookings.reports", List(await FeaturesAsync(owner), "off")); // the save dropped the cache
        await Json(await SetRuleAsync(super, "bookings.reports", usersOn: [ownerId], businessesOff: [tenantId]));
        Assert.Contains("bookings.reports", List(await FeaturesAsync(owner), "on"));
        await Json(await SetRuleAsync(super, "bookings.reports"));

        var rows = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.EntityType == "FeatureRule" && a.EntityId == "bookings.reports")
            .OrderBy(a => a.CreatedAt).ToListAsync(Ct));
        Assert.True(rows.Count >= 3);
        Assert.All(rows, r => Assert.Equal("feature.update", r.Action));
        Assert.Contains(tenantId.ToString(), rows[^3].AfterJson);
        Assert.Contains(tenantId.ToString(), rows[^1].BeforeJson);

        var list = await Json(await super.GetAsync("/api/platform/features", Ct));
        Assert.True(list.GetArrayLength() >= 90);
        var one = await Json(await super.GetAsync("/api/platform/features/bookings.reports", Ct));
        Assert.Equal("Default", one.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Super_admins_edit_support_reads_and_others_are_refused()
    {
        var support = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support)).Client;
        var finance = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance)).Client;
        var moderator = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Moderator)).Client;
        var (_, tenantId, _) = await BusinessAsync(Products.Invoices, "SwitchRoles");

        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/platform/features", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/platform/features/invoices.quotes", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"/api/platform/features/effective?businessId={tenantId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetRuleAsync(support, "invoices.quotes", "Off")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/platform/features", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await finance.GetAsync("/api/platform/features/catalogue", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetRuleAsync(finance, "invoices.quotes", "Off")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.GetAsync("/api/platform/features", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/platform/plans/{Guid.NewGuid()}/apply-to-subscribers",
            new { reason = "Not support's call to make." }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/me/features", Ct)).StatusCode);
    }

    [Fact]
    public async Task Rules_are_checked()
    {
        var super = await SuperAsync();
        var (_, schoolId, schoolOwner) = await BusinessAsync(Products.School, "SwitchChecked");
        Assert.Equal(HttpStatusCode.NotFound, (await SetRuleAsync(super, "school.nope", "Off")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PutAsJsonAsync("/api/platform/features/school.library", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "care.lab", businessesOn: [schoolId])).StatusCode); // another product
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.library", businessesOn: [Guid.NewGuid()])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.library", businessesOn: [schoolId], businessesOff: [schoolId])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.library", usersOn: [schoolOwner], usersOff: [schoolOwner])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRuleAsync(super, "school.library", usersOn: [Guid.NewGuid()])).StatusCode);
        // Platform features take businesses of any product; the key in the path is read trimmed and lowercased.
        await Json(await SetRuleAsync(super, " PLATFORM.SMS ", businessesOn: [schoolId]));
        Assert.Equal(schoolId, (await Json(await super.GetAsync("/api/platform/features/platform.sms", Ct))).GetProperty("businessesOn")[0].GetProperty("id").GetGuid());
        await Json(await SetRuleAsync(super, "platform.sms"));
    }
}
