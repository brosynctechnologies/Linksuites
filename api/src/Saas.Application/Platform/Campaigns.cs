using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

// Wave 4, admin console 4e.3: email campaigns (announcements from the platform to the people who run businesses on it).

public static class CampaignRules
{
    public const int MaxSubject = 150;
    public const int MaxBody = 10_000;
    public const int MaxActiveDays = 365;
    /// <summary>The outbox template every campaign email uses.</summary>
    public const string TemplateKey = "campaign";
}

/// <summary>
/// Campaigns:DailyCap is how many campaign emails may be queued per UTC day, across all campaigns (the email provider's daily allowance
/// is shared with sign-in and business email, so keep it well under the plan). Campaigns:HourlyCap spreads them over the day; unset, it
/// is the daily cap over 24, rounded up.
/// </summary>
public sealed class CampaignOptions
{
    public const string Section = "Campaigns";
    public int DailyCap { get; set; } = 200;
    public int? HourlyCap { get; set; }

    public int PerHour => Math.Max(1, HourlyCap ?? (DailyCap + 23) / 24);
}

public sealed record CampaignAudienceRequest(List<string>? Products, List<string>? PlanCodes, int? ActiveWithinDays, bool AllMembers);
public sealed record SaveCampaignRequest(string? Subject, string? Body, List<string>? Products, List<string>? PlanCodes, int? ActiveWithinDays,
    bool AllMembers);
/// <summary>Null or a past time sends now; a future time schedules it.</summary>
public sealed record SendCampaignRequest(DateTimeOffset? ScheduledFor);

public sealed record AudienceCountDto(int Count);
public sealed record CampaignStatsDto(int Recipients, int Waiting, int Queued, int Sent, int Failed, int Skipped, int Cancelled, int Unsubscribed);
public sealed record CampaignDto(Guid Id, string Subject, string Body, IReadOnlyList<string> Products, IReadOnlyList<string> PlanCodes,
    int? ActiveWithinDays, bool AllMembers, CampaignStatus Status, DateTimeOffset? ScheduledFor, DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt, DateTimeOffset CreatedAt, string? CreatedByName, CampaignStatsDto Stats);

/// <summary>Who a campaign goes to: one row per (person, business) that matches; callers dedupe by person.</summary>
internal sealed class AudienceRow
{
    public Guid UserId { get; init; }
    public Guid TenantId { get; init; }
    public string Email { get; init; } = "";
}

internal static partial class CampaignAudience
{
    [GeneratedRegex("^[a-z0-9-]{2,30}$")]
    private static partial Regex PlanCode();

    public const string Free = "free";

    /// <summary>
    /// Active members (owners, or everyone with <see cref="EmailCampaign.AllMembers"/>) of active businesses (suspended and closed ones are
    /// left out) of the chosen products and current plans, who have an email and haven't opted out of announcements.
    /// </summary>
    public static IQueryable<AudienceRow> Query(IAppDbContext db, EmailCampaign a, DateTimeOffset now)
    {
        var current = db.Subscriptions.IgnoreQueryFilters().Current(now);
        var q = from m in db.Memberships.IgnoreQueryFilters()
                join t in db.Tenants.IgnoreQueryFilters() on m.TenantId equals t.Id
                join u in db.Users on m.UserId equals u.Id
                // Demo businesses (Tenant.IsDemo) never get announcements.
                where m.Status == MembershipStatus.Active && t.Status == TenantStatus.Active && !t.IsDemo && u.Email != null && u.MarketingOptOutAt == null
                select new { M = m, T = t, U = u };
        if (!a.AllMembers) q = q.Where(x => x.M.Role == MemberRole.Owner);
        if (a.Products.Count > 0)
        {
            var products = a.Products;
            q = q.Where(x => products.Contains(x.T.Product));
        }
        if (a.PlanCodes.Count > 0)
        {
            // The same current-plan rule as billing and the businesses list; no running subscription is the free plan.
            var plans = a.PlanCodes;
            q = q.Where(x => plans.Contains(current.Where(s => s.TenantId == x.T.Id && s.Plan!.Product == x.T.Product)
                .Select(s => s.Plan!.Code).FirstOrDefault() ?? Free));
        }
        if (a.ActiveWithinDays is { } days)
        {
            var since = now.AddDays(-days);
            q = q.Where(x => x.U.LastLoginAt >= since);
        }
        return q.Select(x => new AudienceRow { UserId = x.U.Id, TenantId = x.T.Id, Email = x.U.Email! });
    }

    /// <summary>Checks and normalises the audience fields onto the campaign.</summary>
    public static void Apply(EmailCampaign c, List<string>? products, List<string>? planCodes, int? activeDays, bool allMembers)
    {
        var p = (products ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList();
        if (p.Any(x => !Products.All.Contains(x))) throw BadRequestException.Field("products", "Choose products from the list.");
        var plans = (planCodes ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList();
        if (plans.Count > 20 || plans.Any(x => !PlanCode().IsMatch(x))) throw BadRequestException.Field("planCodes", "Choose plans from the list.");
        if (activeDays is { } d && (d < 1 || d > CampaignRules.MaxActiveDays))
            throw BadRequestException.Field("activeWithinDays", $"Enter 1 to {CampaignRules.MaxActiveDays} days, or leave it empty for anyone.");
        if (allMembers && p.Count == 0) throw BadRequestException.Field("allMembers", "Choose the product whose users should all get it.");
        c.Products = p;
        c.PlanCodes = plans;
        c.ActiveWithinDays = activeDays;
        c.AllMembers = allMembers;
    }
}

/// <summary>
/// Signed one-click unsubscribe links: <c>{userId}.{campaignId}.{mac}</c>, the mac a keyed HMAC of both ids with the server secret. No
/// sign-in; a link only ever opts out the person it was sent to.
/// </summary>
public sealed class UnsubscribeTokens(IKeyedHash hash)
{
    private const string Purpose = "campaign-unsubscribe";

    public string Create(Guid userId, Guid campaignId) => $"{userId:N}.{campaignId:N}.{Mac(userId, campaignId)}";

    public bool TryRead(string? token, out Guid userId, out Guid campaignId)
    {
        userId = campaignId = Guid.Empty;
        var parts = (token ?? "").Trim().Split('.');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var u) || !Guid.TryParseExact(parts[1], "N", out var c)) return false;
        var expected = Encoding.ASCII.GetBytes(Mac(u, c));
        var given = Encoding.ASCII.GetBytes(parts[2].ToUpperInvariant());
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return false;
        (userId, campaignId) = (u, c);
        return true;
    }

    private string Mac(Guid userId, Guid campaignId) => hash.Hash(Purpose, $"{userId:N}.{campaignId:N}");
}

/// <summary>
/// Simple markdown for campaign bodies: <c># </c> and <c>## </c> headings, <c>**bold**</c>, <c>_italics_</c>, <c>[text](https://…)</c>
/// links and <c>- </c> bullet lists; blank lines separate paragraphs. Everything is HTML-encoded first, so the body can't add markup.
/// </summary>
public static partial class CampaignMarkdown
{
    [GeneratedRegex(@"\[([^\]\r\n]+)\]\(((?:https?://|mailto:)[^\s)]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex(@"(?<![\w])_(.+?)_(?![\w])")]
    private static partial Regex Italic();

    private const string H1 = "margin:0 0 12px;font-size:20px;line-height:1.3";
    private const string H2 = "margin:16px 0 8px;font-size:17px;line-height:1.3";
    private const string P = "margin:0 0 12px";

    public static string ToHtml(string? markdown)
    {
        var html = new StringBuilder();
        var paragraph = new List<string>();
        var list = new List<string>();
        void Flush()
        {
            if (paragraph.Count > 0) html.Append($"<p style=\"{P}\">").Append(string.Join("<br>", paragraph)).Append("</p>");
            if (list.Count > 0) html.Append("<ul style=\"margin:0 0 12px;padding-left:20px\">").Append(string.Concat(list.Select(i => $"<li>{i}</li>"))).Append("</ul>");
            paragraph.Clear();
            list.Clear();
        }
        foreach (var raw in (markdown ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("## ")) { Flush(); html.Append($"<h3 style=\"{H2}\">{Inline(line[3..])}</h3>"); continue; }
            if (line.StartsWith("# ")) { Flush(); html.Append($"<h2 style=\"{H1}\">{Inline(line[2..])}</h2>"); continue; }
            if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                if (paragraph.Count > 0) Flush();
                list.Add(Inline(line[2..]));
                continue;
            }
            if (list.Count > 0) Flush();
            paragraph.Add(Inline(line));
        }
        Flush();
        return html.ToString();
    }

    private static string Inline(string text)
    {
        var encoded = WebUtility.HtmlEncode(text.Trim());
        // Links first, set aside so bold and italics never reach inside an address.
        var links = new List<string>();
        encoded = Link().Replace(encoded, m =>
        {
            links.Add($"<a href=\"{m.Groups[2].Value}\" style=\"color:#2563eb\">{m.Groups[1].Value}</a>");
            return $"\u0001{links.Count - 1}\u0001";
        });
        encoded = Bold().Replace(encoded, "<strong>$1</strong>");
        encoded = Italic().Replace(encoded, "<em>$1</em>");
        for (var i = 0; i < links.Count; i++) encoded = encoded.Replace($"\u0001{i}\u0001", links[i]);
        return encoded;
    }
}

/// <summary>Campaigns in the admin console (super admin only): compose, choose who, preview, test, schedule or send, cancel, stats.</summary>
public sealed class PlatformCampaignService(IAppDbContext db, PlatformAudit audit, NotificationQueue notifications, UnsubscribeTokens tokens,
    AppUrls urls, TimeProvider clock)
{
    public async Task<IReadOnlyList<CampaignDto>> ListAsync(CancellationToken ct)
    {
        var rows = await db.EmailCampaigns.AsNoTracking().OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync(ct);
        return await ToDtosAsync(rows, ct);
    }

    public async Task<CampaignDto> GetAsync(Guid id, CancellationToken ct) =>
        (await ToDtosAsync([await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Campaign")], ct))[0];

    /// <summary>How many people the audience reaches right now (each person once, however many of their businesses match).</summary>
    public async Task<AudienceCountDto> CountAsync(CampaignAudienceRequest r, CancellationToken ct)
    {
        var probe = new EmailCampaign { Subject = "", Body = "" };
        CampaignAudience.Apply(probe, r.Products, r.PlanCodes, r.ActiveWithinDays, r.AllMembers);
        return new AudienceCountDto(await CampaignAudience.Query(db, probe, clock.GetUtcNow()).AsNoTracking().Select(x => x.UserId).Distinct().CountAsync(ct));
    }

    public async Task<CampaignDto> CreateAsync(SaveCampaignRequest r, CancellationToken ct)
    {
        var c = new EmailCampaign { Subject = "", Body = "", CreatedBy = audit.ActorId };
        Apply(c, r);
        db.EmailCampaigns.Add(c);
        audit.Log("campaign.create", nameof(EmailCampaign), c.Id.ToString(), after: Snapshot(c));
        await db.SaveChangesAsync(ct);
        return await GetAsync(c.Id, ct);
    }

    /// <summary>
    /// Edits a Draft or Scheduled campaign. The write is conditional (still Draft or Scheduled), so an edit that races the start of sending
    /// is refused (409) rather than changing what is going out.
    /// </summary>
    public async Task<CampaignDto> UpdateAsync(Guid id, SaveCampaignRequest r, CancellationToken ct)
    {
        const string AlreadySent = "This campaign has already been sent, so it can't be changed.";
        var c = await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Campaign");
        if (c.Status is not (CampaignStatus.Draft or CampaignStatus.Scheduled)) throw new ConflictException(AlreadySent);
        var before = Snapshot(c);
        Apply(c, r);
        var changed = await db.EmailCampaigns
            .Where(x => x.Id == id && (x.Status == CampaignStatus.Draft || x.Status == CampaignStatus.Scheduled))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Subject, c.Subject).SetProperty(x => x.Body, c.Body)
                .SetProperty(x => x.Products, c.Products).SetProperty(x => x.PlanCodes, c.PlanCodes)
                .SetProperty(x => x.ActiveWithinDays, c.ActiveWithinDays).SetProperty(x => x.AllMembers, c.AllMembers)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        if (changed == 0) throw new ConflictException(AlreadySent);
        audit.Log("campaign.update", nameof(EmailCampaign), c.Id.ToString(), before: before, after: Snapshot(c));
        await db.SaveChangesAsync(ct);
        return await GetAsync(c.Id, ct);
    }

    /// <summary>Sends the campaign as it stands to the signed-in admin only, marked as a test. Not counted against the daily cap.</summary>
    public async Task TestAsync(Guid id, CancellationToken ct)
    {
        var c = await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Campaign");
        var me = await db.Users.AsNoTracking().Where(u => u.Id == audit.ActorId).Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct);
        if (me?.Email is not { Length: > 0 } email) throw new ConflictException("Your account has no email address to send the test to.");
        notifications.Email(email, CampaignRules.TemplateKey, Payload(c, me.Id, test: true), userId: me.Id);
        audit.Log("campaign.test", nameof(EmailCampaign), c.Id.ToString(), after: new { to = email });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Schedules the campaign, or (no time, or a time already past) starts sending it now: the recipients are fixed at that moment.</summary>
    public async Task<CampaignDto> SendAsync(Guid id, SendCampaignRequest? r, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var c = await db.EmailCampaigns.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Campaign");
        if (c.Status is not (CampaignStatus.Draft or CampaignStatus.Scheduled)) throw new ConflictException("This campaign has already been sent or cancelled.");
        if (r?.ScheduledFor is { } at && at > now)
        {
            if (at > now.AddDays(90)) throw BadRequestException.Field("scheduledFor", "Schedule it within the next 90 days.");
            c.Status = CampaignStatus.Scheduled;
            c.ScheduledFor = at.ToUniversalTime();
            audit.Log("campaign.schedule", nameof(EmailCampaign), c.Id.ToString(), after: new { scheduledFor = c.ScheduledFor });
            await db.SaveChangesAsync(ct);
            return await GetAsync(id, ct);
        }
        if (!await CampaignAudience.Query(db, c, now).AnyAsync(ct)) throw BadRequestException.Field("audience", "No one matches this audience.");
        var started = await CampaignStarter.StartAsync(db, c.Id, now, ct);
        if (started < 0) throw new ConflictException("This campaign has already been sent or cancelled.");
        audit.Log("campaign.send", nameof(EmailCampaign), c.Id.ToString(), after: new { recipients = started });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Stops a scheduled or sending campaign. Emails already queued still go; everyone still waiting is dropped.</summary>
    public async Task<CampaignDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var c = await db.EmailCampaigns.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Campaign");
        if (c.Status is CampaignStatus.Sent or CampaignStatus.Cancelled) throw new ConflictException("This campaign has already finished.");
        var before = c.Status;
        c.Status = CampaignStatus.Cancelled;
        c.CompletedAt = clock.GetUtcNow();
        audit.Log("campaign.cancel", nameof(EmailCampaign), c.Id.ToString(), before: new { status = before.ToString() });
        await db.SaveChangesAsync(ct);
        await db.EmailCampaignRecipients.Where(x => x.CampaignId == id && x.Status == CampaignRecipientStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CampaignRecipientStatus.Cancelled), ct);
        return await GetAsync(id, ct);
    }

    internal Dictionary<string, string> Payload(EmailCampaign c, Guid userId, bool test = false, string? product = null)
    {
        var payload = CampaignStarter.Payload(c, tokens.Create(userId, c.Id), urls, product);
        if (test) payload["subject"] = "[Test] " + payload["subject"];
        return payload;
    }

    private static void Apply(EmailCampaign c, SaveCampaignRequest r)
    {
        var subject = string.Join(' ', (r.Subject ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (subject.Length is 0 or > CampaignRules.MaxSubject) throw BadRequestException.Field("subject", $"Enter a subject of up to {CampaignRules.MaxSubject} characters.");
        var body = (r.Body ?? "").Replace("\r\n", "\n").Trim();
        if (body.Length is 0 or > CampaignRules.MaxBody) throw BadRequestException.Field("body", $"Write the message, up to {CampaignRules.MaxBody:N0} characters.");
        c.Subject = subject;
        c.Body = body;
        CampaignAudience.Apply(c, r.Products, r.PlanCodes, r.ActiveWithinDays, r.AllMembers);
    }

    private static object Snapshot(EmailCampaign c) => new
    {
        c.Subject, bodyLength = c.Body.Length, c.Products, c.PlanCodes, c.ActiveWithinDays, c.AllMembers,
    };

    private async Task<IReadOnlyList<CampaignDto>> ToDtosAsync(IReadOnlyList<EmailCampaign> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var counts = await (from r in db.EmailCampaignRecipients.AsNoTracking()
                            where ids.Contains(r.CampaignId)
                            join n in db.Notifications.AsNoTracking() on r.NotificationId equals n.Id into sent
                            from n in sent.DefaultIfEmpty()
                            group new { r, n } by new { r.CampaignId, r.Status, Mail = (NotificationStatus?)n.Status, Unsubscribed = r.UnsubscribedAt != null } into g
                            select new { g.Key.CampaignId, g.Key.Status, g.Key.Mail, g.Key.Unsubscribed, Count = g.Count() }).ToListAsync(ct);
        var creators = rows.Select(r => r.CreatedBy).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => creators.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(c =>
        {
            var mine = counts.Where(x => x.CampaignId == c.Id).ToList();
            var stats = new CampaignStatsDto(
                mine.Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Pending).Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Queued && x.Mail == NotificationStatus.Pending).Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Queued && x.Mail == NotificationStatus.Sent).Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Queued && x.Mail == NotificationStatus.Failed).Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Skipped).Sum(x => x.Count),
                mine.Where(x => x.Status == CampaignRecipientStatus.Cancelled).Sum(x => x.Count),
                mine.Where(x => x.Unsubscribed).Sum(x => x.Count));
            return new CampaignDto(c.Id, c.Subject, c.Body, c.Products, c.PlanCodes, c.ActiveWithinDays, c.AllMembers, c.Status, c.ScheduledFor,
                c.StartedAt, c.CompletedAt, c.CreatedAt, names.GetValueOrDefault(c.CreatedBy), stats);
        }).ToList();
    }
}

/// <summary>Starts a campaign: fixes its recipients and moves it to Sending, once (the status check and the move are one statement).</summary>
internal static class CampaignStarter
{
    /// <summary>The number of recipients, or -1 when the campaign wasn't Draft or Scheduled any more (someone else started or cancelled it).</summary>
    public static async Task<int> StartAsync(IAppDbContext db, Guid campaignId, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var moved = await db.EmailCampaigns.Where(c => c.Id == campaignId && (c.Status == CampaignStatus.Draft || c.Status == CampaignStatus.Scheduled))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CampaignStatus.Sending).SetProperty(c => c.StartedAt, now), ct);
        if (moved == 0) return -1;
        var campaign = await db.EmailCampaigns.AsNoTracking().FirstAsync(c => c.Id == campaignId, ct);
        var rows = await CampaignAudience.Query(db, campaign, now).AsNoTracking().ToListAsync(ct);
        var people = rows.GroupBy(r => r.UserId).Select(g => g.OrderBy(r => r.TenantId).First()).ToList();
        foreach (var p in people)
            db.EmailCampaignRecipients.Add(new EmailCampaignRecipient { CampaignId = campaignId, UserId = p.UserId, TenantId = p.TenantId, Email = p.Email });
        if (people.Count == 0)
            await db.EmailCampaigns.Where(c => c.Id == campaignId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CampaignStatus.Sent).SetProperty(c => c.CompletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // The tracked copy (if the caller loaded one) is stale now.
        foreach (var entry in db.ChangeTracker.Entries<EmailCampaign>().Where(e => e.Entity.Id == campaignId).ToList()) await entry.ReloadAsync(ct);
        return people.Count;
    }

    public static Dictionary<string, string> Payload(EmailCampaign c, string token, AppUrls urls, string? product)
    {
        var payload = new Dictionary<string, string>
        {
            ["subject"] = c.Subject,
            ["body"] = c.Body,
            ["unsubscribe"] = $"{urls.ApiBaseUrl.TrimEnd('/')}/api/email/unsubscribe?token={token}",
            ["campaignId"] = c.Id.ToString(),
        };
        // The product the person uses names the sender (OrderLink, SchoolLink...); none means LinkSuite.
        if (product is { Length: > 0 }) payload["product"] = product;
        return payload;
    }
}

/// <summary>
/// The campaign sender, run every minute by a background job: starts scheduled campaigns that are due, then moves waiting recipients into
/// the email outbox within the hourly and daily caps (counted across all campaigns, by the time each was queued). Anyone who opted out,
/// or who no longer has any active business matching the campaign, since the recipients were fixed is skipped and doesn't use up the cap.
/// </summary>
public sealed class CampaignJobs(IAppDbContext db, CampaignOptions options, UnsubscribeTokens tokens, AppUrls urls)
{
    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.EmailCampaigns.Where(c => c.Status == CampaignStatus.Scheduled && c.ScheduledFor <= now).Select(c => c.Id).ToListAsync(ct);
        foreach (var id in due) await CampaignStarter.StartAsync(db, id, now, ct);

        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var hourStart = dayStart.AddHours(now.UtcDateTime.Hour);
        var today = await db.EmailCampaignRecipients.CountAsync(r => r.QueuedAt >= dayStart && r.QueuedAt < dayStart.AddDays(1), ct);
        var thisHour = await db.EmailCampaignRecipients.CountAsync(r => r.QueuedAt >= hourStart && r.QueuedAt < hourStart.AddHours(1), ct);
        var allowance = Math.Min(options.DailyCap - today, options.PerHour - thisHour);
        var queued = 0;
        while (allowance > 0)
        {
            var batch = await (from r in db.EmailCampaignRecipients
                               join c in db.EmailCampaigns on r.CampaignId equals c.Id
                               where r.Status == CampaignRecipientStatus.Pending && c.Status == CampaignStatus.Sending
                               orderby c.StartedAt, r.Id
                               select r).Take(Math.Min(allowance, 200)).ToListAsync(ct);
            if (batch.Count == 0) break;
            var userIds = batch.Select(r => r.UserId).Distinct().ToList();
            var tenantIds = batch.Select(r => r.TenantId).Distinct().ToList();
            var campaignIds = batch.Select(r => r.CampaignId).Distinct().ToList();
            var optedOut = (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.MarketingOptOutAt != null).Select(u => u.Id).ToListAsync(ct)).ToHashSet();
            var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => tenantIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => new { t.Status, t.Product }, ct);
            var campaigns = await db.EmailCampaigns.AsNoTracking().Where(c => campaignIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
            // When the business a recipient was fixed with is no longer active, they may still match through another of their businesses:
            // the campaign's audience rules (product, plan, role, an active business and membership; not the sign-in window, which was
            // checked when the recipients were fixed), now.
            var fallback = new Dictionary<(Guid Campaign, Guid User), (Guid TenantId, string Product)>();
            var lost = batch.Where(r => tenants.GetValueOrDefault(r.TenantId)?.Status != TenantStatus.Active && !optedOut.Contains(r.UserId)).ToList();
            foreach (var group in lost.GroupBy(r => r.CampaignId))
            {
                var rules = campaigns[group.Key];
                var audience = new EmailCampaign
                {
                    Subject = rules.Subject, Body = rules.Body, Products = rules.Products, PlanCodes = rules.PlanCodes, AllMembers = rules.AllMembers,
                };
                var users = group.Select(r => r.UserId).Distinct().ToList();
                var matches = await CampaignAudience.Query(db, audience, now).AsNoTracking().Where(x => users.Contains(x.UserId))
                    .Join(db.Tenants.IgnoreQueryFilters(), x => x.TenantId, t => t.Id, (x, t) => new { x.UserId, x.TenantId, t.Product })
                    .ToListAsync(ct);
                foreach (var m in matches.GroupBy(m => m.UserId).Select(g => g.OrderBy(m => m.TenantId).First()))
                    fallback[(group.Key, m.UserId)] = (m.TenantId, m.Product);
            }
            foreach (var r in batch)
            {
                var tenant = tenants.GetValueOrDefault(r.TenantId);
                if (!optedOut.Contains(r.UserId) && tenant?.Status != TenantStatus.Active && fallback.TryGetValue((r.CampaignId, r.UserId), out var instead))
                {
                    r.TenantId = instead.TenantId;
                    tenant = new { Status = TenantStatus.Active, instead.Product };
                }
                if (optedOut.Contains(r.UserId) || tenant is null || tenant.Status != TenantStatus.Active)
                {
                    r.Status = CampaignRecipientStatus.Skipped;
                    continue;
                }
                var notification = new Notification
                {
                    UserId = r.UserId, Channel = NotificationChannel.Email, Recipient = r.Email, TemplateKey = CampaignRules.TemplateKey,
                    Payload = CampaignStarter.Payload(campaigns[r.CampaignId], tokens.Create(r.UserId, r.CampaignId), urls, tenant.Product),
                };
                db.Notifications.Add(notification);
                r.Status = CampaignRecipientStatus.Queued;
                r.NotificationId = notification.Id;
                r.QueuedAt = now;
                allowance--;
                queued++;
            }
            await db.SaveChangesAsync(ct);
        }

        // Campaigns with no one left waiting are done.
        await db.EmailCampaigns
            .Where(c => c.Status == CampaignStatus.Sending && !db.EmailCampaignRecipients.Any(r => r.CampaignId == c.Id && r.Status == CampaignRecipientStatus.Pending))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CampaignStatus.Sent).SetProperty(c => c.CompletedAt, now), ct);
        return queued;
    }
}

/// <summary>The one-click unsubscribe link in every campaign email. No sign-in: the signed token names the person.</summary>
public sealed class UnsubscribeService(IAppDbContext db, UnsubscribeTokens tokens, TimeProvider clock)
{
    /// <summary>Whether the token is one we made for an account that still exists. Reads only: opening the link changes nothing.</summary>
    public async Task<bool> IsValidAsync(string? token, CancellationToken ct) =>
        tokens.TryRead(token, out var userId, out _) && await db.Users.AnyAsync(u => u.Id == userId, ct);

    /// <summary>False when the token isn't one we made (or the account is gone); nothing changes then.</summary>
    public async Task<bool> UnsubscribeAsync(string? token, CancellationToken ct)
    {
        if (!tokens.TryRead(token, out var userId, out var campaignId)) return false;
        var now = clock.GetUtcNow();
        var found = await db.Users.Where(u => u.Id == userId && u.MarketingOptOutAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.MarketingOptOutAt, now), ct);
        if (found == 0 && !await db.Users.AnyAsync(u => u.Id == userId, ct)) return false;
        await db.EmailCampaignRecipients.Where(r => r.CampaignId == campaignId && r.UserId == userId && r.UnsubscribedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.UnsubscribedAt, now), ct);
        return true;
    }
}
