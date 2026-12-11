using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

public static class FeatureRuleLimits
{
    public const int MaxKey = 60;
    public const int MaxNote = 300;
    /// <summary>Per override list (businesses on, businesses off, users on, users off).</summary>
    public const int MaxIds = 500;
}

/// <summary>403 <c>feature_off</c>: an admin turned the feature off for this business or user (or for everyone).</summary>
public sealed class FeatureOffException : AppException
{
    public FeatureOffException(FeatureDef feature)
        : base($"{feature.Name} is turned off for your account. Contact support if you need it.", 403, "feature_off") =>
        Extensions = new Dictionary<string, object?> { ["feature"] = feature.Key };
}

/// <summary>
/// The user the feature rules see for a business: the signed-in user when their token is for that business, else none (a customer on a
/// public page, a background job). The API replaces the default (no user) with one that reads the token.
/// </summary>
public interface IFeatureActor
{
    Guid? UserIdFor(Guid tenantId);
}

public sealed class NoFeatureActor : IFeatureActor
{
    public Guid? UserIdFor(Guid tenantId) => null;
}

/// <summary>A plan as the rules read it: from the plan row, or a subscription's frozen copy of it.</summary>
public sealed record PlanView(Guid Id, string Product, string Code, string Name, IReadOnlyDictionary<string, long> Limits)
{
    public static PlanView Of(Plan p) => new(p.Id, p.Product, p.Code, p.Name, p.Limits);
}

/// <summary>A rule as the gate evaluates it. Inert: Default with no overrides, the same as no row.</summary>
public sealed record FeatureRuleSnapshot(string Key, FeatureRuleMode Mode, IReadOnlySet<Guid> PlanIds, IReadOnlySet<Guid> BusinessesOn,
    IReadOnlySet<Guid> BusinessesOff, IReadOnlySet<Guid> UsersOn, IReadOnlySet<Guid> UsersOff)
{
    public bool IsInert => Mode == FeatureRuleMode.Default && BusinessesOn.Count == 0 && BusinessesOff.Count == 0 && UsersOn.Count == 0 && UsersOff.Count == 0;

    public static FeatureRuleSnapshot Of(FeatureRule r) => new(r.Key, r.Mode, r.PlanIds.ToHashSet(), r.BusinessesOn.ToHashSet(),
        r.BusinessesOff.ToHashSet(), r.UsersOn.ToHashSet(), r.UsersOff.ToHashSet());
}

/// <summary>
/// Everything the gate needs that changes only when an admin saves: the rules, every plan, and which features some plan leaves out (so
/// the gate looks a business's plan up only when it can matter).
/// </summary>
public sealed record FeatureControlSnapshot(IReadOnlyDictionary<string, FeatureRuleSnapshot> Rules, IReadOnlyDictionary<Guid, PlanView> Plans,
    IReadOnlySet<string> LeftOutBySomePlan);

/// <summary>
/// Keeps the <see cref="FeatureControlSnapshot"/> for <see cref="Ttl"/> per API process. A rule or plan save calls <see cref="Invalidate"/>,
/// which takes effect on this server at once and on any other within the TTL; a read that started before an invalidation never stores
/// its (possibly old) answer.
/// </summary>
public sealed class FeatureControlCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly Lock gate = new();
    private FeatureControlSnapshot? value;
    private long expiresAt;
    private long version;

    public (FeatureControlSnapshot? Value, long Version) Get()
    {
        lock (gate)
            return (value is not null && Environment.TickCount64 < expiresAt ? value : null, version);
    }

    public void Set(FeatureControlSnapshot snapshot, long readVersion)
    {
        lock (gate)
        {
            if (readVersion != version) return;
            value = snapshot;
            expiresAt = Environment.TickCount64 + (long)Ttl.TotalMilliseconds;
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            version++;
            value = null;
        }
    }
}

public enum FeatureState { On, Off, Upgrade }

/// <summary>
/// The answer for one feature, one business and maybe one user. <see cref="Reason"/> is a code (user_on, user_off, business_on,
/// business_off, rule_on, rule_off, plan_listed, plan_not_listed, plan_includes, plan_excludes); <see cref="Explanation"/> says it in words.
/// </summary>
public sealed record FeatureDecision(string Key, FeatureState State, string Reason, string Explanation)
{
    /// <summary>The plans decide (the Default rule): the services' own plan checks apply as before.</summary>
    public bool FollowsPlan => Reason is "plan_includes" or "plan_excludes";
}

/// <summary>The precedence rule: a user override, then a business override, then the rule's mode (Default follows the plan).</summary>
public static class FeatureRulesEngine
{
    /// <summary>Whether deciding needs the business's current plan.</summary>
    public static bool NeedsPlan(FeatureDef f, FeatureRuleSnapshot? rule, FeatureControlSnapshot snapshot, Guid tenantId, Guid? userId)
    {
        if (rule is not null && Override(f, rule, tenantId, userId) is not null) return false;
        return rule?.Mode switch
        {
            FeatureRuleMode.Plans => true,
            FeatureRuleMode.On or FeatureRuleMode.Off => false,
            _ => f.GateKey is not null || snapshot.LeftOutBySomePlan.Contains(f.Key),
        };
    }

    private static FeatureDecision? Override(FeatureDef f, FeatureRuleSnapshot rule, Guid tenantId, Guid? userId)
    {
        if (userId is { } u)
        {
            if (rule.UsersOff.Contains(u)) return new(f.Key, FeatureState.Off, "user_off", "Off for this user (user override).");
            if (rule.UsersOn.Contains(u)) return new(f.Key, FeatureState.On, "user_on", "On for this user (user override).");
        }
        if (rule.BusinessesOff.Contains(tenantId)) return new(f.Key, FeatureState.Off, "business_off", "Off for this business (business override).");
        if (rule.BusinessesOn.Contains(tenantId)) return new(f.Key, FeatureState.On, "business_on", "On for this business (business override).");
        return null;
    }

    /// <summary>Decides; <paramref name="plan"/> may be null only when <see cref="NeedsPlan"/> said it isn't needed.</summary>
    public static FeatureDecision Decide(FeatureDef f, FeatureRuleSnapshot? rule, FeatureControlSnapshot snapshot, Guid tenantId, Guid? userId, PlanView? plan)
    {
        if (rule is not null && Override(f, rule, tenantId, userId) is { } over) return over;
        switch (rule?.Mode ?? FeatureRuleMode.Default)
        {
            case FeatureRuleMode.Off:
                return new(f.Key, FeatureState.Off, "rule_off", "Off for everyone.");
            case FeatureRuleMode.On:
                return new(f.Key, FeatureState.On, "rule_on", "On for everyone.");
            case FeatureRuleMode.Plans:
                if (plan is not null && rule!.PlanIds.Contains(plan.Id))
                    return new(f.Key, FeatureState.On, "plan_listed", $"On for the {plan.Name} plan (on only for selected plans).");
                var names = rule!.PlanIds.Select(id => snapshot.Plans.GetValueOrDefault(id)).Where(p => p is not null && (f.Product == FeatureCatalogue.Platform || p.Product == f.Product))
                    .Select(p => p!.Name).Distinct().ToList();
                return new(f.Key, FeatureState.Upgrade, "plan_not_listed",
                    $"Only on the {Join(names)} plan{(names.Count == 1 ? "" : "s")}; this business is on {plan?.Name ?? "another plan"}.");
            default:
                if (plan is null) return new(f.Key, FeatureState.On, "plan_includes", "Follows the plan; every plan includes it.");
                var gateOff = f.GateKey is { } gate && plan.Limits.GetValueOrDefault(gate) == 0;
                var leftOut = plan.Limits.TryGetValue(FeatureCatalogue.MembershipKey(f.Key), out var member) && member == 0;
                var count = f.CountKey is { } c && plan.Limits.TryGetValue(c, out var n) ? $" Its {c} limit is {(n < 0 ? "unlimited" : n.ToString())}." : "";
                if (gateOff || leftOut)
                    return new(f.Key, FeatureState.Upgrade, "plan_excludes",
                        $"Follows the plan: {plan.Name} doesn't include it ({(gateOff ? $"{f.GateKey} is 0" : "left out of the plan")}).{count}");
                return new(f.Key, FeatureState.On, "plan_includes", $"Follows the plan: {plan.Name} includes it.{count}");
        }
    }

    private static string Join(List<string> names) => names.Count switch
    {
        0 => "chosen",
        1 => names[0],
        _ => string.Join(", ", names[..^1]) + " or " + names[^1],
    };
}

/// <summary>The plan a business is on now: its current subscription's frozen copy of the plan, or the product's free plan.</summary>
public static class PlanLookup
{
    public static async Task<Plan> CurrentAsync(IAppDbContext db, Guid tenantId, string product, DateTimeOffset now, CancellationToken ct)
    {
        var sub = await db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Include(s => s.Plan)
            .Where(s => s.TenantId == tenantId && s.Plan!.Product == product).Current(now).FirstOrDefaultAsync(ct);
        if (sub?.Plan is { } plan)
            // The business gets what it paid for this period; later plan edits apply when it next pays (there is no automatic renewal).
            return new Plan
            {
                Id = plan.Id, Product = plan.Product, Code = plan.Code, Name = plan.Name, Interval = plan.Interval, IsDefault = plan.IsDefault,
                IsHidden = plan.IsHidden, SortOrder = plan.SortOrder, CreatedAt = plan.CreatedAt, Pricing = plan.Pricing, MinimumMinor = plan.MinimumMinor,
                UnitPrices = new Dictionary<string, long>(sub.UnitPrices ?? plan.UnitPrices),
                PriceMinor = sub.PriceMinor ?? plan.PriceMinor, Currency = sub.Currency ?? plan.Currency,
                Limits = new Dictionary<string, long>(sub.Limits ?? plan.Limits), Features = [.. sub.Features ?? plan.Features],
            };
        var free = await db.Plans.AsNoTracking().FirstAsync(p => p.Product == product && p.IsDefault, ct);
        free.Limits = new Dictionary<string, long>(free.Limits);
        return free;
    }
}

/// <summary>
/// The one feature check of the API (scoped). Endpoints are gated by <c>FeatureGateMiddleware</c> through
/// <see cref="EnsureRouteAsync"/>; the plan service applies <see cref="EffectiveLimitsAsync"/> so the on/off plan limits the services
/// already check follow the admin console; the apps read <see cref="DecideAllAsync"/> through <c>GET /api/me/features</c>.
/// </summary>
public sealed class FeatureGate(IAppDbContext db, FeatureControlCache cache, TimeProvider clock)
{
    /// <summary>A business's product never changes, so it is kept for the life of the process.</summary>
    private static readonly ConcurrentDictionary<Guid, string> ProductOf = new();
    private readonly Dictionary<Guid, PlanView> plans = [];

    public async Task<FeatureControlSnapshot> SnapshotAsync(CancellationToken ct)
    {
        var (cached, version) = cache.Get();
        if (cached is not null) return cached;
        var rules = await db.FeatureRules.AsNoTracking().ToListAsync(ct);
        var planRows = await db.Plans.AsNoTracking().ToListAsync(ct);
        var leftOut = planRows.SelectMany(p => p.Limits.Where(l => l.Key.StartsWith(FeatureCatalogue.MembershipPrefix) && l.Value == 0)
            .Select(l => l.Key[FeatureCatalogue.MembershipPrefix.Length..])).ToHashSet();
        var snapshot = new FeatureControlSnapshot(rules.ToDictionary(r => r.Key, FeatureRuleSnapshot.Of),
            planRows.ToDictionary(p => p.Id, PlanView.Of), leftOut);
        cache.Set(snapshot, version);
        return snapshot;
    }

    public async Task<string?> ProductAsync(Guid tenantId, CancellationToken ct)
    {
        if (ProductOf.TryGetValue(tenantId, out var known)) return known;
        var product = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Product).FirstOrDefaultAsync(ct);
        if (product is not null) ProductOf[tenantId] = product;
        return product;
    }

    public async Task<PlanView> PlanAsync(Guid tenantId, string product, CancellationToken ct)
    {
        if (plans.TryGetValue(tenantId, out var known)) return known;
        var plan = PlanView.Of(await PlanLookup.CurrentAsync(db, tenantId, product, clock.GetUtcNow(), ct));
        plans[tenantId] = plan;
        return plan;
    }

    public async Task<FeatureDecision> DecideAsync(FeatureDef f, Guid tenantId, string product, Guid? userId, CancellationToken ct, PlanView? plan = null)
    {
        var snapshot = await SnapshotAsync(ct);
        var rule = snapshot.Rules.GetValueOrDefault(f.Key);
        if (plan is null && FeatureRulesEngine.NeedsPlan(f, rule, snapshot, tenantId, userId)) plan = await PlanAsync(tenantId, product, ct);
        return FeatureRulesEngine.Decide(f, rule, snapshot, tenantId, userId, plan);
    }

    /// <summary>
    /// Throws when one of <paramref name="keys"/> (the features gating a route) is off for the business or user: 403 feature_off when an
    /// admin turned it off, 402 plan_limit when the business's plan leaves it out. A feature with an on/off plan limit that is left to the
    /// plans (the Default rule) is not refused here: the services check that limit themselves, as they always have.
    /// </summary>
    public async Task EnsureRouteAsync(IEnumerable<string> keys, Guid tenantId, string product, Guid? userId, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            if (FeatureCatalogue.Find(key) is not { } f || (f.Product != product && f.Product != FeatureCatalogue.Platform)) continue;
            // Left to the plans with an on/off plan limit: the services' own plan checks decide, so no plan lookup here.
            if (f.GateKey is not null && (await SnapshotAsync(ct)).Rules.GetValueOrDefault(f.Key) is null or { IsInert: true }) continue;
            var decision = await DecideAsync(f, tenantId, product, userId, ct);
            if (decision.State == FeatureState.On) continue;
            if (decision.State == FeatureState.Off) throw new FeatureOffException(f);
            if (decision.FollowsPlan && f.GateKey is not null) continue;
            var planName = (await PlanAsync(tenantId, product, ct)).Name;
            throw new PlanLimitException(decision.Reason == "plan_not_listed"
                ? $"{f.Name} isn't included in the {planName} plan. {decision.Explanation.Split(';')[0]}. Upgrade to use it."
                : $"{f.Name} isn't included in the {planName} plan. Upgrade to use it.")
            {
                Extensions = new Dictionary<string, object?> { ["feature"] = f.Key },
            };
        }
    }

    /// <summary>Every feature of the business's product and the platform, decided for the business and user.</summary>
    public async Task<IReadOnlyList<FeatureDecision>> DecideAllAsync(Guid tenantId, Guid? userId, CancellationToken ct)
    {
        var product = await ProductAsync(tenantId, ct) ?? throw new NotFoundException("Business");
        var plan = await PlanAsync(tenantId, product, ct);
        var list = new List<FeatureDecision>();
        foreach (var f in FeatureCatalogue.ForProduct(product)) list.Add(await DecideAsync(f, tenantId, product, userId, ct, plan));
        return list;
    }

    /// <summary>
    /// The plan's limits with the on/off limits of features an admin decided explicitly (a rule or an override, not Default) rewritten:
    /// on keeps a non-zero value or sets 1, off sets 0. Numeric limits are never changed.
    /// </summary>
    public async Task<Dictionary<string, long>> EffectiveLimitsAsync(Plan plan, Guid tenantId, string product, Guid? userId, CancellationToken ct)
    {
        var snapshot = await SnapshotAsync(ct);
        var limits = plan.Limits;
        var view = PlanView.Of(plan);
        foreach (var f in FeatureCatalogue.All)
        {
            if (f.Product != product || f.GateKey is not { } gate || snapshot.Rules.GetValueOrDefault(f.Key) is not { IsInert: false } rule) continue;
            var decision = FeatureRulesEngine.Decide(f, rule, snapshot, tenantId, userId, view);
            if (decision.FollowsPlan) continue;
            var current = limits.GetValueOrDefault(gate);
            limits[gate] = decision.State == FeatureState.On ? (current != 0 ? current : 1) : 0;
        }
        return limits;
    }
}

/// <summary>What <c>GET /api/me/features</c> answers: the business's features by state. The apps hide <see cref="Off"/> features and show
/// <see cref="Upgrade"/> ones with their upgrade prompt.</summary>
public sealed record MyFeaturesDto(string? Product, IReadOnlyList<string> On, IReadOnlyList<string> Off, IReadOnlyList<string> Upgrade);

/// <summary>
/// The signed-in business's features; for a student account (no business in its token), its school's. A customer account (parent,
/// portal patient) passes <c>business</c>: the school or clinic of the child or patient it is looking at, answered only when the account
/// is linked to that business (else nothing), with the account's own user overrides applied.
/// </summary>
public sealed class MyFeaturesService(FeatureGate gate, ITenantContext tenant, IFeatureActor actor, IAppDbContext db, ICurrentUser user)
{
    public async Task<MyFeaturesDto> GetAsync(CancellationToken ct, Guid? business = null)
    {
        var id = tenant.TenantId;
        var userId = id is { } t ? actor.UserIdFor(t) : null;
        if (id is null && user.UserId is { } customer && user.Role is null && !user.IsSupportView)
        {
            if (business is { } asked)
                id = await PortalLinks.IsLinkedAsync(db, customer, asked, ct) ? asked : null;
            else
                id = await db.Students.IgnoreQueryFilters().Where(s => s.UserId == customer).Select(s => (Guid?)s.TenantId).FirstOrDefaultAsync(ct);
            userId = customer;
        }
        if (id is not { } tenantId) return new(null, [], [], []);
        var product = await gate.ProductAsync(tenantId, ct);
        var all = await gate.DecideAllAsync(tenantId, userId, ct);
        List<string> Of(FeatureState s) => all.Where(d => d.State == s).Select(d => d.Key).Order(StringComparer.Ordinal).ToList();
        return new(product, Of(FeatureState.On), Of(FeatureState.Off), Of(FeatureState.Upgrade));
    }
}

// The admin console

public sealed record FeaturePlanRefDto(Guid Id, string Product, string Code, string Name);
public sealed record FeatureUserRefDto(Guid Id, string Name, string Email);

public sealed record FeatureAdminDto(string Key, string Product, string Name, string Description, IReadOnlyList<string> Routes, IReadOnlyList<string> Pages,
    string? GateKey, string? CountKey, bool Core, FeatureRuleMode Mode, IReadOnlyList<FeaturePlanRefDto> Plans,
    IReadOnlyList<FlagBusinessDto> BusinessesOn, IReadOnlyList<FlagBusinessDto> BusinessesOff, IReadOnlyList<FeatureUserRefDto> UsersOn,
    IReadOnlyList<FeatureUserRefDto> UsersOff, string? Note, DateTimeOffset? UpdatedAt, string? UpdatedByName);

/// <summary>A rule as the console saves it; the lists replace the current ones (null = empty).</summary>
public sealed record SaveFeatureRuleRequest(FeatureRuleMode? Mode, List<Guid>? PlanIds, List<Guid>? BusinessesOn, List<Guid>? BusinessesOff,
    List<Guid>? UsersOn, List<Guid>? UsersOff, string? Note);

public sealed record EffectiveFeatureDto(string Key, string Product, string Name, FeatureState State, string Reason, string Explanation);
public sealed record EffectiveMemberDto(Guid UserId, string Name, string Email, MemberRole Role);
public sealed record EffectiveFeaturesDto(FlagBusinessDto Business, FeatureUserRefDto? User, FeaturePlanRefDto Plan, IReadOnlyList<EffectiveMemberDto> Members,
    IReadOnlyList<EffectiveFeatureDto> Features);

public sealed record CatalogueFeatureDto(string Key, string Name, string Description, string? GateKey, string? CountKey, bool Core, FeatureRuleMode Mode);
public sealed record CatalogueProductDto(string Product, IReadOnlyList<LimitDef> Limits, IReadOnlyList<CatalogueFeatureDto> Features);

/// <summary>
/// The feature switches in the admin console: super admins set a feature's rule and overrides, Support reads them and asks why a
/// feature is on or off for a business or user. Every change is audited with before and after and drops the gate's cache.
/// </summary>
public sealed class PlatformFeaturesService(IAppDbContext db, FeatureControlCache cache, FeatureGate gate, PlatformAudit audit, TimeProvider clock)
{
    public async Task<IReadOnlyList<FeatureAdminDto>> ListAsync(CancellationToken ct)
    {
        var rules = await db.FeatureRules.AsNoTracking().ToDictionaryAsync(r => r.Key, ct);
        return await ToDtosAsync(FeatureCatalogue.All, rules, ct);
    }

    public async Task<FeatureAdminDto> GetAsync(string key, CancellationToken ct)
    {
        var f = FeatureCatalogue.Find(key) ?? throw new NotFoundException("Feature");
        var rule = await db.FeatureRules.AsNoTracking().FirstOrDefaultAsync(r => r.Key == f.Key, ct);
        return (await ToDtosAsync([f], rule is null ? [] : new() { [f.Key] = rule }, ct))[0];
    }

    /// <summary>The products, their plan limit keys and their features with the current mode, for the plan editor and the Features page.</summary>
    public async Task<IReadOnlyList<CatalogueProductDto>> CatalogueAsync(CancellationToken ct)
    {
        var modes = await db.FeatureRules.AsNoTracking().ToDictionaryAsync(r => r.Key, r => r.Mode, ct);
        return Products.All.Order().Append(FeatureCatalogue.Platform).Select(p => new CatalogueProductDto(p, FeatureCatalogue.LimitsFor(p),
            FeatureCatalogue.All.Where(f => f.Product == p).Select(f => new CatalogueFeatureDto(f.Key, f.Name, f.Description, f.GateKey, f.CountKey, f.Core,
                modes.GetValueOrDefault(f.Key))).ToList())).ToList();
    }

    public async Task<FeatureAdminDto> UpdateAsync(string key, SaveFeatureRuleRequest r, CancellationToken ct)
    {
        var f = FeatureCatalogue.Find(key) ?? throw new NotFoundException("Feature");
        var mode = r.Mode ?? throw BadRequestException.Field("mode", "Choose Default, Off, On or selected plans.");
        var note = r.Note?.Trim();
        if (note?.Length > FeatureRuleLimits.MaxNote) throw BadRequestException.Field("note", $"Keep the note to {FeatureRuleLimits.MaxNote} characters.");

        List<Guid> planIds = [];
        if (mode == FeatureRuleMode.Plans)
        {
            planIds = (r.PlanIds ?? []).Distinct().ToList();
            if (planIds.Count == 0) throw BadRequestException.Field("planIds", "Choose at least one plan.");
            var found = await db.Plans.AsNoTracking().Where(p => planIds.Contains(p.Id)).Select(p => p.Product).ToListAsync(ct);
            if (found.Count != planIds.Count) throw BadRequestException.Field("planIds", "One of the plans doesn't exist.");
            if (f.Product != FeatureCatalogue.Platform && found.Any(p => p != f.Product))
                throw BadRequestException.Field("planIds", "Choose plans of the feature's own product.");
        }

        var businessesOn = await BusinessesAsync(f, r.BusinessesOn, "businessesOn", ct);
        var businessesOff = await BusinessesAsync(f, r.BusinessesOff, "businessesOff", ct);
        if (businessesOn.Intersect(businessesOff).Any()) throw BadRequestException.Field("businessesOff", "A business can't be both forced on and forced off.");
        // A plan-switch feature rewrites a limit of the whole business, so a user override would change it for everyone in the business
        // while that user calls: only business overrides for these.
        if (f.GateKey is not null)
            foreach (var (list, field) in new[] { (r.UsersOn, "usersOn"), (r.UsersOff, "usersOff") })
                if (list is { Count: > 0 })
                    throw BadRequestException.Field(field, $"{f.Name} is switched by the plan limit {f.GateKey}, which belongs to the whole business: " +
                        "force it on or off per business instead. User overrides are for features without a plan switch.");
        var usersOn = await UsersAsync(r.UsersOn, "usersOn", ct);
        var usersOff = await UsersAsync(r.UsersOff, "usersOff", ct);
        if (usersOn.Intersect(usersOff).Any()) throw BadRequestException.Field("usersOff", "A user can't be both forced on and forced off.");

        var rule = await db.FeatureRules.FirstOrDefaultAsync(x => x.Key == f.Key, ct);
        var before = rule is null ? Snapshot(new FeatureRule { Key = f.Key }) : Snapshot(rule);
        var inert = mode == FeatureRuleMode.Default && businessesOn.Count == 0 && businessesOff.Count == 0 && usersOn.Count == 0 && usersOff.Count == 0
            && string.IsNullOrEmpty(note);
        if (inert)
        {
            // Back to Default with no overrides: the same as no rule, so the row goes.
            if (rule is not null) db.FeatureRules.Remove(rule);
            rule = new FeatureRule { Key = f.Key };
        }
        else
        {
            if (rule is null) db.FeatureRules.Add(rule = new FeatureRule { Key = f.Key });
            rule.Mode = mode;
            rule.PlanIds = planIds;
            rule.BusinessesOn = businessesOn;
            rule.BusinessesOff = businessesOff;
            rule.UsersOn = usersOn;
            rule.UsersOff = usersOff;
            rule.Note = string.IsNullOrEmpty(note) ? null : note;
        }
        rule.UpdatedAt = clock.GetUtcNow();
        rule.UpdatedByUserId = audit.ActorId;
        audit.Log("feature.update", nameof(FeatureRule), f.Key, before: before, after: Snapshot(rule));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
        return await GetAsync(f.Key, ct);
    }

    private async Task<List<Guid>> BusinessesAsync(FeatureDef f, List<Guid>? ids, string field, CancellationToken ct)
    {
        var list = (ids ?? []).Distinct().ToList();
        if (list.Count == 0) return list;
        if (list.Count > FeatureRuleLimits.MaxIds) throw BadRequestException.Field(field, $"Name up to {FeatureRuleLimits.MaxIds} businesses; use a rule for more.");
        var products = await db.Tenants.IgnoreQueryFilters().Where(t => list.Contains(t.Id)).Select(t => t.Product).ToListAsync(ct);
        if (products.Count != list.Count) throw BadRequestException.Field(field, "One of the businesses doesn't exist.");
        if (f.Product != FeatureCatalogue.Platform && products.Any(p => p != f.Product))
            throw BadRequestException.Field(field, $"Only {Products.Brand(f.Product)} businesses have this feature.");
        return list;
    }

    private async Task<List<Guid>> UsersAsync(List<Guid>? ids, string field, CancellationToken ct)
    {
        var list = (ids ?? []).Distinct().ToList();
        if (list.Count == 0) return list;
        if (list.Count > FeatureRuleLimits.MaxIds) throw BadRequestException.Field(field, $"Name up to {FeatureRuleLimits.MaxIds} users.");
        if (await db.Users.CountAsync(u => list.Contains(u.Id), ct) != list.Count) throw BadRequestException.Field(field, "One of the users doesn't exist.");
        return list;
    }

    /// <summary>Why each feature is on or off for a business (and one of its users, when given).</summary>
    public async Task<EffectiveFeaturesDto> EffectiveAsync(Guid? businessId, Guid? userId, CancellationToken ct)
    {
        if (businessId is null && userId is { } only)
        {
            var theirs = await db.Memberships.IgnoreQueryFilters().Where(m => m.UserId == only).Select(m => m.TenantId).Distinct().Take(2).ToListAsync(ct);
            if (theirs.Count != 1) throw BadRequestException.Field("businessId", theirs.Count == 0 ? "This user isn't in any business." : "Choose which of the user's businesses.");
            businessId = theirs[0];
        }
        var tenantId = businessId ?? throw BadRequestException.Field("businessId", "Choose a business.");
        var t = await db.Tenants.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == tenantId, ct) ?? throw new NotFoundException("Business");
        FeatureUserRefDto? user = null;
        if (userId is { } uid)
            user = await db.Users.Where(u => u.Id == uid).Select(u => new FeatureUserRefDto(u.Id, u.FullName, u.Email ?? "")).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("User");
        var plan = await gate.PlanAsync(t.Id, t.Product, ct);
        var members = await (from m in db.Memberships.IgnoreQueryFilters()
                             where m.TenantId == t.Id && m.Status != MembershipStatus.Disabled
                             join u in db.Users on m.UserId equals u.Id
                             orderby u.FullName
                             select new EffectiveMemberDto(u.Id, u.FullName, u.Email ?? "", m.Role)).Take(200).ToListAsync(ct);
        var decisions = await gate.DecideAllAsync(t.Id, userId, ct);
        return new(new FlagBusinessDto(t.Id, t.Name, t.Product), user, new FeaturePlanRefDto(plan.Id, plan.Product, plan.Code, plan.Name), members,
            decisions.Select(d => { var f = FeatureCatalogue.ByKey[d.Key]; return new EffectiveFeatureDto(d.Key, f.Product, f.Name, d.State, d.Reason, d.Explanation); }).ToList());
    }

    private static object Snapshot(FeatureRule r) => new
    {
        mode = r.Mode.ToString(), planIds = r.PlanIds.ToList(), businessesOn = r.BusinessesOn.ToList(), businessesOff = r.BusinessesOff.ToList(),
        usersOn = r.UsersOn.ToList(), usersOff = r.UsersOff.ToList(), r.Note,
    };

    private async Task<List<FeatureAdminDto>> ToDtosAsync(IEnumerable<FeatureDef> features, Dictionary<string, FeatureRule> rules, CancellationToken ct)
    {
        var all = rules.Values.ToList();
        var planIds = all.SelectMany(r => r.PlanIds).Distinct().ToList();
        var tenantIds = all.SelectMany(r => r.BusinessesOn.Concat(r.BusinessesOff)).Distinct().ToList();
        var userIds = all.SelectMany(r => r.UsersOn.Concat(r.UsersOff)).Concat(all.Where(r => r.UpdatedByUserId is not null).Select(r => r.UpdatedByUserId!.Value))
            .Distinct().ToList();
        var plans = await db.Plans.AsNoTracking().Where(p => planIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new FeaturePlanRefDto(p.Id, p.Product, p.Code, p.Name), ct);
        var tenants = await db.Tenants.IgnoreQueryFilters().Where(t => tenantIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => new FlagBusinessDto(t.Id, t.Name, t.Product), ct);
        var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new FeatureUserRefDto(u.Id, u.FullName, u.Email ?? ""), ct);
        List<FlagBusinessDto> B(IEnumerable<Guid> ids) => ids.Select(id => tenants.GetValueOrDefault(id) ?? new FlagBusinessDto(id, "", "")).ToList();
        List<FeatureUserRefDto> U(IEnumerable<Guid> ids) => ids.Select(id => users.GetValueOrDefault(id) ?? new FeatureUserRefDto(id, "", "")).ToList();
        return features.Select(f =>
        {
            var r = rules.GetValueOrDefault(f.Key);
            return new FeatureAdminDto(f.Key, f.Product, f.Name, f.Description, f.Routes, f.Pages, f.GateKey, f.CountKey, f.Core,
                r?.Mode ?? FeatureRuleMode.Default, r is null ? [] : r.PlanIds.Select(id => plans.GetValueOrDefault(id) ?? new FeaturePlanRefDto(id, "", "", "")).ToList(),
                B(r?.BusinessesOn ?? []), B(r?.BusinessesOff ?? []), U(r?.UsersOn ?? []), U(r?.UsersOff ?? []), r?.Note, r?.UpdatedAt,
                r?.UpdatedByUserId is { } by ? users.GetValueOrDefault(by)?.Name : null);
        }).ToList();
    }
}
