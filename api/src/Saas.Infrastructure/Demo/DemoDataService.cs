using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Saas.Application.Common;
using Saas.Domain.Common;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

public sealed record DemoBusinessDto(Guid Id, string Name, string Slug, string Product, string? DemoKey, DateTimeOffset CreatedAt,
    DateTimeOffset? SeededAt, int Members);
public sealed record DemoStatusDto(IReadOnlyList<DemoBusinessDto> Businesses, int DemoAccounts, IReadOnlyList<string> Products,
    DemoRunDto? LastSeed, DemoRunDto? LastRemoval);
public sealed record DemoRunDto(DateTimeOffset At, string? By, string Summary);
public sealed record DemoSeedOutcome(string Product, bool Skipped, IReadOnlyList<Guid> TenantIds, IReadOnlyList<DemoLogin> Logins,
    IReadOnlyDictionary<string, int> Counts, TimeSpan Elapsed);
public sealed record DemoRemoveOutcome(int Businesses, int Rows, int Accounts, int AccountsKept);
public sealed record RemoveDemoRequest(string? Confirm, string? Product);

/// <summary>
/// Demo data in production: seeds each product's demo businesses (through its <see cref="IDemoSeeder"/>), reports what exists, and removes
/// them all with their data and the accounts made only for them. Real businesses and accounts are never touched: removal deletes rows only
/// by the demo businesses' ids, and an account only when the seeder made it and it belongs to no real business.
/// </summary>
public sealed class DemoDataService(IServiceProvider services, AppDbContext db, IEnumerable<IDemoSeeder> seeders, ICurrentUser user, TimeProvider clock)
{
    public const string ConfirmWord = "REMOVE";

    public IReadOnlyList<string> Products => seeders.Select(s => s.Product).Order().ToList();

    public async Task<DemoStatusDto> StatusAsync(CancellationToken ct)
    {
        var rows = await db.Tenants.AsNoTracking().Where(t => t.IsDemo).OrderBy(t => t.Product).ThenBy(t => t.DemoKey)
            .Select(t => new DemoBusinessDto(t.Id, t.Name, t.Slug, t.Product, t.DemoKey, t.CreatedAt, t.DemoSeededAt,
                db.Memberships.IgnoreQueryFilters().Count(m => m.TenantId == t.Id)))
            .ToListAsync(ct);
        var accounts = await db.Users.CountAsync(u => u.IsDemo, ct);
        async Task<DemoRunDto?> Last(string action)
        {
            var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
            if (log is null) return null;
            var by = log.ActorId is { } id ? await db.Users.Where(u => u.Id == id).Select(u => u.Email).FirstOrDefaultAsync(ct) : null;
            var summary = log.AfterJson is null ? "" : JsonDocument.Parse(log.AfterJson).RootElement.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
            return new DemoRunDto(log.CreatedAt, by ?? (log.ActorId is null ? "server command" : null), summary);
        }
        return new DemoStatusDto(rows, accounts, Products, await Last("demo.seed"), await Last("demo.remove"));
    }

    /// <summary>
    /// Seeds <paramref name="product"/> ("all" for every seeder) for <paramref name="ownerEmail"/>. A product whose demo businesses all
    /// finished seeding is skipped unless <paramref name="reseed"/>; one left half-done by an earlier run is removed and seeded again.
    /// The owner's account is used as it is (made, without a password, only when missing).
    /// </summary>
    public async Task<IReadOnlyList<DemoSeedOutcome>> SeedAsync(string ownerEmail, string product, bool reseed, TextWriter log, CancellationToken ct)
    {
        var chosen = product == "all" ? seeders.OrderBy(s => s.Product).ToList() : seeders.Where(s => s.Product == product).ToList();
        if (chosen.Count == 0) throw BadRequestException.Field("product", $"No demo seeder for '{product}'. Choose one of: {string.Join(", ", Products)}, all.");
        var owner = await OwnerAsync(ownerEmail, ct);
        var outcomes = new List<DemoSeedOutcome>();
        foreach (var seeder in chosen)
        {
            var prefix = seeder.Product + ":";
            var existing = await db.Tenants.AsNoTracking().Where(t => t.IsDemo && t.DemoKey != null && t.DemoKey.StartsWith(prefix))
                .Select(t => new { t.Id, t.DemoSeededAt }).ToListAsync(ct);
            if (existing.Count > 0 && !reseed && existing.All(t => t.DemoSeededAt != null))
            {
                await log.WriteLineAsync($"{seeder.Product}: already seeded ({existing.Count} demo businesses). Use --reseed to rebuild.");
                outcomes.Add(new DemoSeedOutcome(seeder.Product, true, existing.Select(t => t.Id).ToList(), [], new Dictionary<string, int>(), TimeSpan.Zero));
                continue;
            }
            if (existing.Count > 0)
            {
                await log.WriteLineAsync($"{seeder.Product}: removing {existing.Count} earlier demo businesses first.");
                await RemoveTenantsAsync(existing.Select(t => t.Id).ToList(), ct);
            }
            var watch = Stopwatch.StartNew();
            var kit = new DemoKit(services, owner, seeder.Product, clock.GetUtcNow(), log);
            var report = await seeder.SeedAsync(kit, ct);
            var now = clock.GetUtcNow();
            await db.Tenants.Where(t => report.TenantIds.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.DemoSeededAt, now), ct);
            watch.Stop();
            var summary = $"{seeder.Product}: {report.TenantIds.Count} businesses, " +
                string.Join(", ", report.Counts.Select(c => $"{c.Value} {c.Key}")) + $", {report.Logins.Count} logins, {watch.Elapsed.TotalSeconds:0.0}s";
            Audit("demo.seed", seeder.Product, new { product = seeder.Product, owner = owner.Email, tenants = report.TenantIds, counts = report.Counts, summary });
            await db.SaveChangesAsync(ct);
            await log.WriteLineAsync(summary);
            outcomes.Add(new DemoSeedOutcome(seeder.Product, false, report.TenantIds, report.Logins, report.Counts, watch.Elapsed));
        }
        return outcomes;
    }

    private async Task<AppUser> OwnerAsync(string ownerEmail, CancellationToken ct)
    {
        var email = (ownerEmail ?? "").Trim().ToLowerInvariant();
        if (!email.Contains('@')) throw BadRequestException.Field("owner", "Give the owner's email address.");
        var existing = await db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), ct);
        if (existing is not null) return existing;
        // Made only when missing: a confirmed address, no password (they sign in with an emailed code), and not a demo account, so
        // removing demo data never deletes the owner.
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
        var owner = new AppUser { FullName = "Demo Owner", Email = email, UserName = email, EmailConfirmed = true, EmailConfirmedAt = clock.GetUtcNow() };
        var created = await users.CreateAsync(owner);
        if (!created.Succeeded) throw new InvalidOperationException($"Could not create the owner account: {created.Errors.First().Description}");
        return owner;
    }

    /// <summary>Removes every demo business (or one product's), with all its data, and the demo-only accounts. Audited.</summary>
    public async Task<DemoRemoveOutcome> RemoveAsync(string? product, CancellationToken ct)
    {
        var ids = await db.Tenants.Where(t => t.IsDemo && (product == null || product == "all" || t.Product == product)).Select(t => t.Id).ToListAsync(ct);
        var (rows, accounts, kept) = await RemoveTenantsAsync(ids, ct);
        var summary = $"Removed {ids.Count} demo businesses ({rows} rows) and {accounts} demo accounts" + (kept > 0 ? $"; kept {kept} accounts that belong to real businesses" : "");
        Audit("demo.remove", product ?? "all", new { product = product ?? "all", tenants = ids, rows, accounts, kept, summary });
        await db.SaveChangesAsync(ct);
        return new DemoRemoveOutcome(ids.Count, rows, accounts, kept);
    }

    private void Audit(string action, string entityId, object after) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = user.UserId, Action = action, EntityType = "DemoData", EntityId = entityId, Ip = user.IpAddress,
            AfterJson = JsonSerializer.Serialize(after), CreatedAt = clock.GetUtcNow(),
        });

    /// <summary>
    /// Deletes, in one transaction, every row whose <c>tenant_id</c> is one of <paramref name="tenantIds"/> (every table with that column,
    /// found from the model, so tables added later are covered), the branch groups they head, then the businesses, then the demo accounts
    /// left belonging to nothing real. Tables are emptied children first; a delete still blocked by a reference is retried after the rest.
    /// </summary>
    private async Task<(int Rows, int Accounts, int Kept)> RemoveTenantsAsync(List<Guid> tenantIds, CancellationToken ct)
    {
        if (tenantIds.Count == 0) return (0, await RemoveDemoAccountsAsync([], ct), 0);
        var ids = tenantIds.ToArray();
        // Accounts that were members of these businesses: candidates for removal once the businesses are gone.
        var touchedUsers = await db.Memberships.IgnoreQueryFilters().Where(m => ids.Contains(m.TenantId)).Select(m => m.UserId).Distinct().ToListAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = 0;
        var tables = Tables(nameof(ITenantEntity.TenantId), exclude: typeof(Tenant));
        rows += await DeleteInOrderAsync(tables, "tenant_id", ids, ct);
        rows += await db.Database.ExecuteSqlRawAsync("DELETE FROM branch_groups WHERE head_tenant_id = ANY(@ids)", [new NpgsqlParameter("ids", ids)], ct);
        rows += await db.Database.ExecuteSqlRawAsync("DELETE FROM tenants WHERE id = ANY(@ids) AND is_demo", [new NpgsqlParameter("ids", ids)], ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var accounts = await RemoveDemoAccountsAsync(touchedUsers, ct);
        var kept = await db.Users.CountAsync(u => u.IsDemo && touchedUsers.Contains(u.Id), ct);
        return (rows, accounts, kept);
    }

    /// <summary>
    /// Deletes demo accounts (<see cref="AppUser.IsDemo"/>) that no longer belong to anything: no row of any business (a membership, a
    /// guardian, a student, a patient link, ...) and no admin role points at them. Their own rows (sessions, notifications, codes) go too.
    /// </summary>
    private async Task<int> RemoveDemoAccountsAsync(List<Guid> touched, CancellationToken ct)
    {
        var candidates = await db.Users.Where(u => u.IsDemo).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        if (candidates.Count == 0) return 0;
        var candidateIds = candidates.Select(c => c.Id).ToArray();
        var referenced = new HashSet<Guid>();
        // Any business row naming the account keeps it (tables with both tenant_id and user_id).
        foreach (var (table, _) in Tables(nameof(ITenantEntity.TenantId), exclude: typeof(Tenant)))
        {
            if (!HasColumn(table, "user_id")) continue;
#pragma warning disable EF1002 // table names come from the model, never from input
            var found = await db.Database.SqlQueryRaw<Guid>($"SELECT DISTINCT user_id AS \"Value\" FROM \"{table}\" WHERE user_id = ANY(@ids) AND tenant_id IS NOT NULL AND tenant_id <> '00000000-0000-0000-0000-000000000000'",
                new NpgsqlParameter("ids", candidateIds)).ToListAsync(ct);
#pragma warning restore EF1002
            referenced.UnionWith(found);
        }
        referenced.UnionWith(await db.PlatformAdmins.Where(a => candidateIds.Contains(a.UserId)).Select(a => a.UserId).ToListAsync(ct));
        var doomed = candidates.Where(c => !referenced.Contains(c.Id)).ToList();
        if (doomed.Count == 0) return 0;
        var doomedIds = doomed.Select(c => c.Id).ToArray();
        var emails = doomed.Where(c => c.Email != null).Select(c => c.Email!.ToLowerInvariant()).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // The account's own rows outside any business (sessions, tokens, notifications, push subscriptions), then the account. A customer
        // session's refresh token (a learner, parent or patient signed in with no business) carries the empty tenant id: it is the
        // account's own row too, so it doesn't keep the account (above) and goes with it. A doomed account has no other business rows.
        var own = Tables("UserId", exclude: typeof(AppUser)).Where(t => !HasColumn(t.Table, "tenant_id") || IsNullableTenant(t.Table) || t.Table == "refresh_tokens").ToList();
        await DeleteInOrderAsync(own, "user_id", doomedIds, ct);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM otp_codes WHERE lower(target) = ANY(@emails)", [new NpgsqlParameter("emails", emails)], ct);
        var deleted = await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = ANY(@ids) AND is_demo", [new NpgsqlParameter("ids", doomedIds)], ct);
        await tx.CommitAsync(ct);
        return deleted;
    }

    private readonly Dictionary<string, HashSet<string>> columns = [];
    private readonly HashSet<string> nullableTenant = [];

    private bool HasColumn(string table, string column) => columns.TryGetValue(table, out var c) && c.Contains(column);
    private bool IsNullableTenant(string table) => nullableTenant.Contains(table);

    /// <summary>
    /// The mapped tables with <paramref name="property"/> (their schema-less names), children before parents by the model's foreign keys.
    /// </summary>
    private List<(string Table, IEntityType Type)> Tables(string property, Type exclude)
    {
        var byTable = new Dictionary<string, IEntityType>();
        foreach (var e in db.Model.GetEntityTypes())
        {
            if (e.IsOwned() || e.ClrType == exclude || e.GetTableName() is not { } table || e.GetViewName() is not null) continue;
            var store = StoreObjectIdentifier.Table(table, e.GetSchema());
            if (!columns.TryGetValue(table, out var cols)) columns[table] = cols = [];
            foreach (var p in e.GetProperties()) if (p.GetColumnName(store) is { } col) cols.Add(col);
            if (e.FindProperty(nameof(ITenantEntity.TenantId)) is { } tp && tp.IsNullable) nullableTenant.Add(table);
            if (e.FindProperty(property) is null) continue;
            byTable.TryAdd(table, e);
        }
        // Children first: a table is listed after every table that references it... reversed.
        var order = new List<string>();
        var state = new Dictionary<string, int>();
        void Visit(string table)
        {
            if (state.GetValueOrDefault(table) != 0) return; // 1 visiting (a cycle: left to the retry), 2 done
            state[table] = 1;
            foreach (var fk in byTable[table].GetForeignKeys())
                if (fk.PrincipalEntityType.GetTableName() is { } parent && parent != table && byTable.ContainsKey(parent)) Visit(parent);
            state[table] = 2;
            order.Add(table);
        }
        foreach (var table in byTable.Keys.Order(StringComparer.Ordinal)) Visit(table);
        order.Reverse(); // parents were added first; delete children first
        return order.Select(t => (t, byTable[t])).ToList();
    }

    /// <summary>
    /// Deletes rows of each table whose <paramref name="column"/> is in <paramref name="ids"/>. A delete blocked by a foreign key (a cycle
    /// the order couldn't settle) is rolled back to its savepoint and retried after the others, until a pass makes no progress.
    /// </summary>
    private async Task<int> DeleteInOrderAsync(List<(string Table, IEntityType Type)> tables, string column, Guid[] ids, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction ?? throw new InvalidOperationException("Run inside a transaction.");
        var pending = tables.Select(t => t.Table).ToList();
        var total = 0;
        while (pending.Count > 0)
        {
            var blocked = new List<string>();
            PostgresException? last = null;
            foreach (var table in pending)
            {
                await tx.CreateSavepointAsync("demo_delete", ct);
                try
                {
#pragma warning disable EF1002 // table and column names come from the model, never from input
                    total += await db.Database.ExecuteSqlRawAsync($"DELETE FROM \"{table}\" WHERE \"{column}\" = ANY(@ids)", [new NpgsqlParameter("ids", ids)], ct);
#pragma warning restore EF1002
                    await tx.ReleaseSavepointAsync("demo_delete", ct);
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                {
                    await tx.RollbackToSavepointAsync("demo_delete", ct);
                    blocked.Add(table);
                    last = ex;
                }
            }
            if (blocked.Count == pending.Count) throw new InvalidOperationException($"Demo data removal is stuck on {string.Join(", ", blocked)}: {last?.MessageText}");
            pending = blocked;
        }
        return total;
    }
}
