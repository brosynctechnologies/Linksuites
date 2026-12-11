using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Auth;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Infrastructure.Auth;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// One product's demo data (SchoolLink, CareLink, ...). Registered in DI as <c>IDemoSeeder</c>; <see cref="DemoDataService"/> runs it from
/// <c>dotnet Saas.Api.dll demo seed</c>. A seeder makes its demo businesses through <see cref="DemoKit.CreateBusinessAsync"/> (so they are
/// flagged as demo from their first row), keys them <c>{product}:{name}</c>, and returns what it made. It never sets a password.
/// </summary>
public interface IDemoSeeder
{
    /// <summary>The product key (<see cref="Products"/>), also the prefix of every demo key this seeder makes.</summary>
    string Product { get; }

    Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct);
}

/// <summary>A sign-in a seeder made: who it is and the address it signs in with (an emailed code; there is never a password).</summary>
public sealed record DemoLogin(string Business, string Role, string Email);

public sealed class DemoSeedReport
{
    public List<Guid> TenantIds { get; } = [];
    public List<DemoLogin> Logins { get; } = [];
    /// <summary>What was made, for the run's summary (for example students, attendance marks, bills).</summary>
    public SortedDictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

    public void Count(string what, int n) => Counts[what] = Counts.GetValueOrDefault(what) + n;
}

/// <summary>
/// What a seeder works with: the owner, today's date in Lagos, a fixed-seed random source (the same data every run), plus-address and
/// undeliverable emails, accounts, demo businesses, and running the application's own services as a business's member.
/// </summary>
public sealed class DemoKit(IServiceProvider services, AppUser owner, string product, DateTimeOffset now, TextWriter log)
{
    /// <summary>Demo dates are Lagos dates (UTC+1, no daylight saving).</summary>
    public static readonly TimeSpan Lagos = TimeSpan.FromHours(1);

    public IServiceProvider Services { get; } = services;
    public AppUser Owner { get; } = owner;
    public DateTimeOffset Now { get; } = now;
    public DateOnly Today { get; } = DateOnly.FromDateTime(now.ToOffset(Lagos).DateTime);
    public TextWriter Log { get; } = log;

    /// <summary>Seeded from the product name only, so every run of a product makes the same people, names and numbers.</summary>
    public Random Rng { get; } = new(StableSeed(product));

    private static int StableSeed(string text)
    {
        unchecked
        {
            var h = 17;
            foreach (var c in text) h = h * 31 + c;
            return h & 0x7fffffff;
        }
    }

    /// <summary>A Lagos wall-clock time on <paramref name="day"/> as a UTC-comparable instant.</summary>
    public static DateTimeOffset At(DateOnly day, int hour, int minute = 0) => new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, Lagos).ToUniversalTime();

    /// <summary>The owner's Gmail plus-address for a role, e.g. <c>guysky19+principal@gmail.com</c>. Mail to it reaches the owner.</summary>
    public string PlusEmail(string tag)
    {
        var email = Owner.Email!;
        var at = email.IndexOf('@');
        var local = email[..at];
        var plus = local.IndexOf('+');
        if (plus >= 0) local = local[..plus];
        return $"{local}+{tag.ToLowerInvariant()}{email[at..]}".ToLowerInvariant();
    }

    /// <summary>An address that can never receive mail, for bulk demo people (most parents, students and patients).</summary>
    public static string BulkEmail(string tag) => $"{tag.ToLowerInvariant()}@{DemoRules.UndeliverableDomain}";

    public T Pick<T>(IReadOnlyList<T> items) => items[Rng.Next(items.Count)];
    public bool Chance(double p) => Rng.NextDouble() < p;
    public int Between(int min, int maxInclusive) => Rng.Next(min, maxInclusive + 1);

    /// <summary>
    /// The account with <paramref name="email"/>, made if missing: a confirmed email (sign in with an emailed code), no password, flagged
    /// as a demo account so removal can delete it. An existing account is used as it is and never changed.
    /// </summary>
    public async Task<AppUser> EnsureUserAsync(string email, string fullName, CancellationToken ct)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var normalized = email.Trim().ToLowerInvariant();
        if (await users.FindByEmailAsync(normalized) is { } existing) return existing;
        var user = new AppUser
        {
            FullName = fullName, Email = normalized, UserName = normalized, EmailConfirmed = true, EmailConfirmedAt = Now, IsDemo = true,
        };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded) throw new InvalidOperationException($"Could not create the demo account {normalized}: {created.Errors.First().Description}");
        return user;
    }

    /// <summary>
    /// A demo business of this kit's product, made as sign-up makes one (the product's provisioner, the owner's membership) and flagged
    /// <see cref="Tenant.IsDemo"/> with <paramref name="key"/>, on the product's top plan as a demo comp that never ends (never charged).
    /// </summary>
    public async Task<Tenant> CreateBusinessAsync(string key, string name, string slugBase, CancellationToken ct)
    {
        using var scope = Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var slug = await FreeSlugAsync(db, slugBase, ct);
        var tenant = new Tenant { Name = name, Slug = slug, Product = product, IsDemo = true, DemoKey = key };
        db.Tenants.Add(tenant);
        sp.GetRequiredService<ITenantContext>().SetTenant(tenant.Id);
        db.Memberships.Add(new Membership { UserId = Owner.Id, Role = MemberRole.Owner });
        var provisioner = sp.GetServices<IProductProvisioner>().First(p => p.Product == product);
        await provisioner.ProvisionAsync(tenant, new SignupRequest(Owner.FullName, Owner.Email!, "", "NG", product, BusinessName: name), Owner.Id, ct);
        var top = await db.Plans.Where(p => p.Product == product && p.Pricing == PlanPricing.Fixed).OrderByDescending(p => p.SortOrder).ThenByDescending(p => p.PriceMinor).FirstAsync(ct);
        var comp = new Subscription
        {
            PlanId = top.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = Now, CurrentPeriodEnd = null,
            Provider = CurrentSubscription.CompProvider, ProviderRef = "demo",
        };
        comp.Snapshot(top, 0, top.Currency);
        db.Subscriptions.Add(comp);
        db.SkipRowAudit = true;
        await db.SaveChangesAsync(ct);
        return tenant;
    }

    private static async Task<string> FreeSlugAsync(AppDbContext db, string slugBase, CancellationToken ct)
    {
        for (var n = 1; ; n++)
        {
            var slug = n == 1 ? slugBase : $"{slugBase}-{n}";
            var taken = await db.Tenants.AnyAsync(t => t.Slug == slug, ct)
                || await db.SchoolProfiles.IgnoreQueryFilters().AnyAsync(p => p.Slug == slug, ct)
                || await db.ClinicProfiles.IgnoreQueryFilters().AnyAsync(p => p.Slug == slug, ct);
            if (!taken) return slug;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a fresh scope acting as <paramref name="tenantId"/> and signed in as <paramref name="actor"/> with
    /// <paramref name="role"/>, so the application's own services (enrolment, results, bills, payments) apply their rules as for a request.
    /// Row-by-row audit copies are skipped (the run is audited once).
    /// </summary>
    public async Task<T> InBusinessAsync<T>(Guid tenantId, Guid actor, MemberRole role, Func<IServiceProvider, AppDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ITenantContext>().SetTenant(tenantId);
        var db = sp.GetRequiredService<AppDbContext>();
        db.SkipRowAudit = true;
        db.ChangeTracker.AutoDetectChangesEnabled = true;
        var accessor = sp.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        if (accessor is not null)
        {
            var identity = new ClaimsIdentity(
            [
                new Claim("sub", actor.ToString()), new Claim(AppClaims.Role, role.ToString()), new Claim(AppClaims.Tenant, tenantId.ToString()),
                new Claim(AppClaims.Product, product),
            ], "demo-seed", "name", AppClaims.Role);
            accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity), RequestServices = sp };
        }
        try
        {
            return await work(sp, db);
        }
        finally
        {
            if (accessor is not null) accessor.HttpContext = previous;
        }
    }

    public Task InBusinessAsync(Guid tenantId, Guid actor, MemberRole role, Func<IServiceProvider, AppDbContext, Task> work) =>
        InBusinessAsync<bool>(tenantId, actor, role, async (sp, db) => { await work(sp, db); return true; });

    /// <summary>Adds a large set of rows in chunks with change detection off, saving each chunk (fast bulk inserts).</summary>
    public static async Task BulkInsertAsync<T>(AppDbContext db, IEnumerable<T> rows, CancellationToken ct, int chunk = 2000) where T : class
    {
        var auto = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var batch = new List<T>(chunk);
            foreach (var row in rows)
            {
                batch.Add(row);
                if (batch.Count < chunk) continue;
                db.Set<T>().AddRange(batch);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                batch.Clear();
            }
            if (batch.Count > 0)
            {
                db.Set<T>().AddRange(batch);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = auto;
        }
    }
}
