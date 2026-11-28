using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Infrastructure.Notifications;

namespace Saas.IntegrationTests;

/// <summary>Wave 4, admin console 4e.3: email campaigns (audience, opt-out, unsubscribe links, the daily cap, test sends, scheduling).</summary>
[Collection(nameof(ApiCollection))]
public sealed class CampaignTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Orders = "whatsapp-orders";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    private sealed record Owner(Guid TenantId, Guid UserId, string Email);

    private async Task<Owner> OwnerAsync(string name)
    {
        var (_, auth) = await api.SignupAsync(name);
        return new Owner(auth.GetProperty("tenant").GetProperty("id").GetGuid(), auth.GetProperty("user").GetProperty("id").GetGuid(),
            auth.GetProperty("user").GetProperty("email").GetString()!);
    }

    /// <summary>A plan only this test's businesses are on, so the audience is exactly them.</summary>
    private Task<string> PlanAsync() => api.WithDbAsync(async db =>
    {
        var code = "c" + Guid.NewGuid().ToString("N")[..11];
        db.Plans.Add(new Plan { Product = Orders, Code = code, Name = "Campaign test", PriceMinor = 100, IsHidden = true });
        await db.SaveChangesAsync(Ct);
        return code;
    });

    private async Task<Owner> OwnerOnPlanAsync(string name, string plan, int signedInDaysAgo = 1)
    {
        var owner = await OwnerAsync(name);
        await api.MakeProAsync(owner.TenantId, Orders, plan);
        await SignedInAsync(owner.UserId, signedInDaysAgo);
        return owner;
    }

    private Task SignedInAsync(Guid userId, int daysAgo) => api.WithDbAsync(db => db.Users.Where(u => u.Id == userId)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastLoginAt, DateTimeOffset.UtcNow.AddDays(-daysAgo)), Ct));

    private Task OptOutAsync(Guid userId) => api.WithDbAsync(db => db.Users.Where(u => u.Id == userId)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.MarketingOptOutAt, DateTimeOffset.UtcNow), Ct));

    private static object Audience(string plan, int? days = 30, bool allMembers = false) =>
        new { products = new[] { Orders }, planCodes = new[] { plan }, activeWithinDays = days, allMembers };

    private static object Campaign(string plan, string subject = "Big news", string body = "Hello there.", int? days = 30) =>
        new { subject, body, products = new[] { Orders }, planCodes = new[] { plan }, activeWithinDays = days, allMembers = false };

    private static async Task<int> CountAsync(HttpClient super, object audience) =>
        (await Json(await super.PostAsJsonAsync("/api/platform/campaigns/audience", audience, Ct))).GetProperty("count").GetInt32();

    private static async Task<Guid> CreateAsync(HttpClient super, object body) =>
        (await Json(await super.PostAsJsonAsync("/api/platform/campaigns", body, Ct))).GetProperty("id").GetGuid();

    private Task<List<EmailCampaignRecipient>> RecipientsAsync(Guid campaignId) =>
        api.WithDbAsync(db => db.EmailCampaignRecipients.AsNoTracking().Where(r => r.CampaignId == campaignId).ToListAsync(Ct));

    private static async Task<int> RunJobsAsync(WebApplicationFactory<Program> host, DateTimeOffset now)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CampaignJobs>().RunOnceAsync(now, Ct);
    }

    [Fact]
    public async Task Audience_is_owners_by_product_plan_and_activity_without_suspended_or_opted_out()
    {
        var plan = await PlanAsync();
        var a = await OwnerOnPlanAsync("CampA", plan);
        var b = await OwnerOnPlanAsync("CampB", plan);
        var suspended = await OwnerOnPlanAsync("CampC", plan);
        var optedOut = await OwnerOnPlanAsync("CampD", plan);
        var idle = await OwnerOnPlanAsync("CampE", plan, signedInDaysAgo: 100);
        var otherPlan = await OwnerAsync("CampF");
        await SignedInAsync(otherPlan.UserId, 1);
        await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == suspended.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TenantStatus.Suspended), Ct));
        await OptOutAsync(optedOut.UserId);
        // A staff member of A's business (and owner of a business on another plan).
        var staff = await OwnerAsync("CampG");
        await SignedInAsync(staff.UserId, 2);
        await api.WithDbAsync(async db =>
        {
            db.Memberships.Add(new Membership { TenantId = a.TenantId, UserId = staff.UserId, Role = MemberRole.Staff, Status = MembershipStatus.Active });
            return await db.SaveChangesAsync(Ct);
        });
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);

        Assert.Equal(2, await CountAsync(super, Audience(plan)));
        Assert.Equal(3, await CountAsync(super, Audience(plan, days: null))); // the idle owner too
        Assert.Equal(3, await CountAsync(super, Audience(plan, allMembers: true))); // and A's staff member
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/campaigns/audience",
            new { products = new[] { "nope" } }, Ct)).StatusCode);

        var id = await CreateAsync(super, Campaign(plan));
        var sent = await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { }, Ct));
        Assert.Equal("Sending", sent.GetProperty("status").GetString());
        var recipients = await RecipientsAsync(id);
        Assert.Equal(new[] { a.Email, b.Email }.Order(), recipients.Select(r => r.Email).Order());
        Assert.DoesNotContain(recipients, r => r.UserId == otherPlan.UserId || r.UserId == idle.UserId || r.UserId == suspended.UserId);
        Assert.Equal(HttpStatusCode.Conflict, (await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { }, Ct)).StatusCode);

        var cancelled = await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/cancel", new { }, Ct));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.All(await RecipientsAsync(id), r => Assert.Equal(CampaignRecipientStatus.Cancelled, r.Status));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(l => l.Action == "campaign.send" && l.EntityId == id.ToString(), Ct)));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(l => l.Action == "campaign.cancel" && l.EntityId == id.ToString(), Ct)));
    }

    [Fact]
    public async Task Campaign_email_is_branded_with_an_unsubscribe_link_that_is_honoured_while_transactional_mail_still_goes()
    {
        var plan = await PlanAsync();
        var a = await OwnerOnPlanAsync("CampOa", plan);
        var b = await OwnerOnPlanAsync("CampOb", plan);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var body = "# Hello\n\n**Big** news, see [the guide](https://example.com/guide?a=1&b=2).\n<script>alert(1)</script>\n\n- one\n- two";
        var id = await CreateAsync(super, Campaign(plan, "New features", body));
        await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { }, Ct));
        Assert.True(await RunJobsAsync(api, DateTimeOffset.UtcNow) >= 2);

        var mails = await api.WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == "campaign" && (n.Recipient == a.Email || n.Recipient == b.Email)).ToListAsync(Ct));
        Assert.Equal(2, mails.Count);
        var mail = mails.Single(n => n.Recipient == a.Email);
        var message = EmailTemplates.Render(mail, "OrderLink");
        Assert.Equal("New features", message.Subject);
        Assert.Contains("<strong>Big</strong>", message.Html);
        Assert.Contains("<a href=\"https://example.com/guide?a=1&amp;b=2\"", message.Html);
        Assert.Contains("<li>one</li><li>two</li>", message.Html);
        Assert.Contains("&lt;script&gt;", message.Html);
        Assert.DoesNotContain("<script>", message.Html);
        var link = mail.Payload["unsubscribe"];
        Assert.Contains(link, message.Text);
        Assert.Equal(link, message.ListUnsubscribe);
        Assert.Contains("Unsubscribe from announcements", message.Html);

        // Opening the link (or a mail scanner fetching it) only shows a confirmation page; nothing changes yet.
        var anonymous = api.CreateClient();
        var page = await anonymous.GetAsync(new Uri(link).PathAndQuery, Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<form method=\"post\"", html);
        Assert.Contains(">Unsubscribe</button>", html);
        Assert.Null(await api.WithDbAsync(db => db.Users.Where(u => u.Id == a.UserId).Select(u => u.MarketingOptOutAt).SingleAsync(Ct)));
        // The button posts the token, no sign-in.
        var confirmed = await anonymous.PostAsync(new Uri(link).PathAndQuery, new FormUrlEncodedContent([new("confirm", "page")]), Ct);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Contains("unsubscribed", await confirmed.Content.ReadAsStringAsync(Ct));
        Assert.NotNull(await api.WithDbAsync(db => db.Users.Where(u => u.Id == a.UserId).Select(u => u.MarketingOptOutAt).SingleAsync(Ct)));

        await api.WithDbAsync(db => db.Notifications.Where(n => n.Id == mail.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, NotificationStatus.Sent), Ct));
        await api.WithDbAsync(db => db.Notifications.Where(n => n.Recipient == b.Email && n.TemplateKey == "campaign")
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, NotificationStatus.Failed), Ct));
        var stats = (await Json(await super.GetAsync($"/api/platform/campaigns/{id}", Ct))).GetProperty("stats");
        Assert.Equal((2, 1, 1, 1), (stats.GetProperty("recipients").GetInt32(), stats.GetProperty("sent").GetInt32(),
            stats.GetProperty("failed").GetInt32(), stats.GetProperty("unsubscribed").GetInt32()));
        Assert.Equal("Sent", (await Json(await super.GetAsync($"/api/platform/campaigns/{id}", Ct))).GetProperty("status").GetString());

        // The next campaign leaves A out...
        Assert.Equal(1, await CountAsync(super, Audience(plan)));
        var next = await CreateAsync(super, Campaign(plan, "Second"));
        await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{next}/send", new { }, Ct));
        Assert.Equal([b.UserId], (await RecipientsAsync(next)).Select(r => r.UserId));
        // ...and someone who opts out after the recipients were fixed is skipped when their turn comes.
        await OptOutAsync(b.UserId);
        await RunJobsAsync(api, DateTimeOffset.UtcNow);
        Assert.Equal(CampaignRecipientStatus.Skipped, (await RecipientsAsync(next)).Single().Status);
        var toB = await api.WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.Recipient == b.Email && n.TemplateKey == "campaign").ToListAsync(Ct));
        Assert.DoesNotContain(toB, n => n.Payload["subject"] == "Second");

        // Transactional email is never affected by the opt-out.
        var forgot = await api.CreateClient().PostAsJsonAsync("/api/auth/password/forgot", new { email = a.Email, product = Orders }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, forgot.StatusCode);
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.Recipient == a.Email && n.TemplateKey == "password.reset", Ct)));
    }

    [Fact]
    public async Task Unsubscribe_token_cannot_be_forged_or_moved_to_someone_else()
    {
        var a = await OwnerAsync("CampTa");
        var b = await OwnerAsync("CampTb");
        var c = await OwnerAsync("CampTc");
        var tokens = api.Services.GetRequiredService<UnsubscribeTokens>();
        var campaign = Guid.NewGuid();
        var good = tokens.Create(a.UserId, campaign);
        var parts = good.Split('.');
        var client = api.CreateClient();
        async Task<HttpStatusCode> Get(string token) =>
            (await client.GetAsync($"/api/email/unsubscribe?token={Uri.EscapeDataString(token)}", Ct)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Get($"{b.UserId:N}.{parts[1]}.{parts[2]}")); // A's signature on B's id
        Assert.Equal(HttpStatusCode.BadRequest, await Get($"{parts[0]}.{Guid.NewGuid():N}.{parts[2]}")); // another campaign
        Assert.Equal(HttpStatusCode.BadRequest, await Get($"{parts[0]}.{parts[1]}.{(parts[2][0] == 'A' ? 'B' : 'A')}{parts[2][1..]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Get($"{parts[0]}.{parts[1]}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Get("garbage"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/email/unsubscribe", Ct)).StatusCode);
        var otherKey = new Saas.Infrastructure.Auth.HmacKeyedHash("some-other-secret-0123456789abcdef0123");
        Assert.Equal(HttpStatusCode.BadRequest, await Get(new UnsubscribeTokens(otherKey).Create(b.UserId, campaign)));
        var optOuts = await api.WithDbAsync(db => db.Users.Where(u => u.Id == a.UserId || u.Id == b.UserId)
            .Select(u => u.MarketingOptOutAt).ToListAsync(Ct));
        Assert.All(optOuts, Assert.Null);

        async Task<HttpStatusCode> Post(string token) =>
            (await client.PostAsync($"/api/email/unsubscribe?token={Uri.EscapeDataString(token)}", null, Ct)).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Post($"{b.UserId:N}.{parts[1]}.{parts[2]}")); // forged one-click POST
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new UnsubscribeTokens(otherKey).Create(b.UserId, campaign)));

        // GET (a mail scanner prefetching the link) changes nothing, however often.
        Assert.Equal(HttpStatusCode.OK, await Get(good));
        Assert.Equal(HttpStatusCode.OK, await Get(good));
        Assert.Null(await api.WithDbAsync(db => db.Users.Where(u => u.Id == a.UserId).Select(u => u.MarketingOptOutAt).SingleAsync(Ct)));
        Assert.Equal(HttpStatusCode.NoContent, await Post(good));
        Assert.Equal(HttpStatusCode.NoContent, await Post(good)); // a second click is fine
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsync($"/api/email/unsubscribe?token={tokens.Create(c.UserId, campaign)}",
                new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]), Ct)).StatusCode); // RFC 8058 one-click POST
        var after = await api.WithDbAsync(db => db.Users.Where(u => u.Id == a.UserId || u.Id == b.UserId || u.Id == c.UserId)
            .ToDictionaryAsync(u => u.Id, u => u.MarketingOptOutAt, Ct));
        Assert.NotNull(after[a.UserId]);
        Assert.Null(after[b.UserId]);
        Assert.NotNull(after[c.UserId]);
    }

    [Fact]
    public async Task An_edit_that_races_the_start_of_sending_is_refused()
    {
        var plan = await PlanAsync();
        await OwnerOnPlanAsync("CampRace", plan);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var id = await CreateAsync(super, Campaign(plan, "Before the race"));

        // Sending starts in another transaction while the edit is in flight: the edit read Draft, but must not overwrite a Sending campaign.
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Saas.Infrastructure.Persistence.AppDbContext>();
        await using (var tx = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.EmailCampaigns.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CampaignStatus.Sending), Ct);
            var edit = super.PutAsJsonAsync($"/api/platform/campaigns/{id}", Campaign(plan, "Changed mid-send"), Ct);
            await Task.Delay(1500, Ct); // the edit has read the campaign and is waiting on the row
            await tx.CommitAsync(Ct);
            Assert.Equal(HttpStatusCode.Conflict, (await edit).StatusCode);
        }
        var stored = await api.WithDbAsync(db2 => db2.EmailCampaigns.AsNoTracking().SingleAsync(c => c.Id == id, Ct));
        Assert.Equal(("Before the race", CampaignStatus.Sending), (stored.Subject, stored.Status));
        await api.WithDbAsync(db2 => db2.EmailCampaigns.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CampaignStatus.Cancelled), Ct));
    }

    [Fact]
    public async Task A_recipient_whose_first_business_was_suspended_still_gets_it_through_another_matching_business()
    {
        await using var host = api.WithWebHostBuilder(b => b.UseSetting("Campaigns:DailyCap", "100000").UseSetting("Campaigns:HourlyCap", "100000"));
        _ = host.Server;
        var plan = await PlanAsync();
        var owner = await OwnerOnPlanAsync("CampTwo", plan);
        var single = await OwnerOnPlanAsync("CampOne", plan);
        // The owner's second business, also on the plan.
        var second = await api.WithDbAsync(async db =>
        {
            var slug = "camp2-" + Guid.NewGuid().ToString("N")[..10];
            var t = new Tenant { Name = slug, Slug = slug, Product = Orders, Status = TenantStatus.Active };
            db.Tenants.Add(t);
            db.Memberships.Add(new Membership { TenantId = t.Id, UserId = owner.UserId, Role = MemberRole.Owner, Status = MembershipStatus.Active });
            await db.SaveChangesAsync(Ct);
            return t.Id;
        });
        await api.MakeProAsync(second, Orders, plan);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var id = await CreateAsync(super, Campaign(plan, "Two businesses"));
        await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { }, Ct));
        var pinned = (await RecipientsAsync(id)).Single(r => r.UserId == owner.UserId).TenantId;
        var other = pinned == owner.TenantId ? second : owner.TenantId;

        // The business the recipient was fixed with is suspended, and so is the only business of the other owner.
        await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == pinned || t.Id == single.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TenantStatus.Suspended), Ct));
        await RunJobsAsync(host, DateTimeOffset.UtcNow);

        var recipients = await RecipientsAsync(id);
        var two = recipients.Single(r => r.UserId == owner.UserId);
        Assert.Equal((CampaignRecipientStatus.Queued, other), (two.Status, two.TenantId));
        Assert.Equal(CampaignRecipientStatus.Skipped, recipients.Single(r => r.UserId == single.UserId).Status);
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.Recipient == owner.Email && n.TemplateKey == "campaign", Ct)));
    }

    [Fact]
    public async Task Daily_cap_spreads_sending_over_the_day()
    {
        // A cap of 4 a day is 1 an hour.
        await using var host = api.WithWebHostBuilder(b => b.UseSetting("Campaigns:DailyCap", "4"));
        _ = host.Server;
        var plan = await PlanAsync();
        for (var i = 0; i < 6; i++) await OwnerOnPlanAsync($"CampCap{i}", plan);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var id = await CreateAsync(super, Campaign(plan, "Capped"));
        await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { }, Ct));
        Assert.Equal(6, (await RecipientsAsync(id)).Count);

        // A day no other test queues on, so the counts are this test's alone.
        var day = new DateTimeOffset(2031, 5, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, await RunJobsAsync(host, day.AddMinutes(5)));
        Assert.Equal(0, await RunJobsAsync(host, day.AddMinutes(40))); // this hour's share is used
        Assert.Equal(1, await RunJobsAsync(host, day.AddHours(1).AddMinutes(5)));
        Assert.Equal(1, await RunJobsAsync(host, day.AddHours(2).AddMinutes(5)));
        Assert.Equal(1, await RunJobsAsync(host, day.AddHours(3).AddMinutes(5)));
        Assert.Equal(0, await RunJobsAsync(host, day.AddHours(4).AddMinutes(5))); // the day's cap is used
        Assert.Equal(0, await RunJobsAsync(host, day.AddHours(23).AddMinutes(5)));
        Assert.Equal(1, await RunJobsAsync(host, day.AddDays(1).AddMinutes(5))); // a new day
        Assert.Equal(4, await api.WithDbAsync(db => db.EmailCampaignRecipients.CountAsync(r => r.QueuedAt >= day && r.QueuedAt < day.AddDays(1), Ct)));

        await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/cancel", new { }, Ct));
    }

    [Fact]
    public async Task Test_send_goes_to_the_admin_only_and_a_scheduled_campaign_waits_for_its_time()
    {
        var plan = await PlanAsync();
        var owner = await OwnerOnPlanAsync("CampS", plan);
        var (super, superId, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/platform/campaigns", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/campaigns", new { subject = "", body = "x" }, Ct)).StatusCode);
        var id = await CreateAsync(super, Campaign(plan, "Scheduled news"));
        var updated = await Json(await super.PutAsJsonAsync($"/api/platform/campaigns/{id}", Campaign(plan, "Scheduled news!"), Ct));
        Assert.Equal("Scheduled news!", updated.GetProperty("subject").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/test", new { }, Ct)).StatusCode);
        var superEmail = await api.WithDbAsync(db => db.Users.Where(u => u.Id == superId).Select(u => u.Email!).SingleAsync(Ct));
        var test = await api.WithDbAsync(db => db.Notifications.AsNoTracking().SingleAsync(n => n.TemplateKey == "campaign" && n.Recipient == superEmail, Ct));
        Assert.Equal("[Test] Scheduled news!", test.Payload["subject"]);
        Assert.Empty(await RecipientsAsync(id));
        Assert.False(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "campaign" && n.Recipient == owner.Email, Ct)));

        var at = DateTimeOffset.UtcNow.AddDays(1);
        var scheduled = await Json(await super.PostAsJsonAsync($"/api/platform/campaigns/{id}/send", new { scheduledFor = at }, Ct));
        Assert.Equal("Scheduled", scheduled.GetProperty("status").GetString());
        await RunJobsAsync(api, DateTimeOffset.UtcNow);
        Assert.Empty(await RecipientsAsync(id));

        await RunJobsAsync(api, at.AddMinutes(1));
        var recipient = Assert.Single(await RecipientsAsync(id));
        Assert.Equal((owner.UserId, CampaignRecipientStatus.Queued), (recipient.UserId, recipient.Status));
        Assert.Equal("Sent", (await Json(await super.GetAsync($"/api/platform/campaigns/{id}", Ct))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await super.PutAsJsonAsync($"/api/platform/campaigns/{id}", Campaign(plan), Ct)).StatusCode);
        foreach (var action in new[] { "campaign.create", "campaign.update", "campaign.test", "campaign.schedule" })
            Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(l => l.Action == action && l.EntityId == id.ToString(), Ct)), action);
    }
}
