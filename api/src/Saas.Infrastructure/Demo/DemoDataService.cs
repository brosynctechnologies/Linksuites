using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    /// The owner's account is used as it is and must already exist (400 on <c>owner</c> otherwise).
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
        // Only an existing account: the demo logins are plus-addresses of its own address, so an unknown (or mistyped) address would hand
        // them to whoever owns that mailbox. Never made here.
        return await db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), ct)
            ?? throw BadRequestException.Field("owner", $"No account has the email {email}. Give the email of an existing account; the demo owner's account is never made here.");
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
    private async Task<(int Rows, int Accounts, int Kept)> RemoveTenantsAsync(List<Guid> tenantIds, CancellationToken ct, bool abandoned = false)
    {
        if (tenantIds.Count == 0) return (0, abandoned ? 0 : await RemoveDemoAccountsAsync([], ct), 0);
        var ids = tenantIds.ToArray();
        // Accounts that were members of these businesses: candidates for removal once the businesses are gone.
        var touchedUsers = await db.Memberships.IgnoreQueryFilters().Where(m => ids.Contains(m.TenantId)).Select(m => m.UserId).Distinct().ToListAsync(ct);
        // The platform audit log is evidence of what admins (and the businesses) did: kept, even for a demo business. A clinic's own
        // record-access log belongs to the clinic and goes with it.
        var tables = Tables(nameof(ITenantEntity.TenantId), exclude: typeof(Tenant)).Where(t => t.Type.ClrType != typeof(AuditLog)).ToList();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await EnsureNothingRealDependsAsync(tables, ids, ct);
        var files = await StoredKeysAsync(tables, ids, ct);
        var rows = 0;
        rows += await DeleteInOrderAsync(tables, "tenant_id", ids, ct);
        rows += await db.Database.ExecuteSqlRawAsync("DELETE FROM branch_groups WHERE head_tenant_id = ANY(@ids)", [new NpgsqlParameter("ids", ids)], ct);
        // A demo removal only ever deletes demo businesses; the abandoned sign-up clean-up (security pass) only ever real ones.
        rows += await db.Database.ExecuteSqlRawAsync(abandoned ? "DELETE FROM tenants WHERE id = ANY(@ids) AND NOT is_demo" : "DELETE FROM tenants WHERE id = ANY(@ids) AND is_demo",
            [new NpgsqlParameter("ids", ids)], ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        await DeleteFilesAsync(files, ct);
        if (abandoned) return (rows, 0, 0);
        var accounts = await RemoveDemoAccountsAsync(touchedUsers, ct);
        var kept = await db.Users.CountAsync(u => u.IsDemo && touchedUsers.Contains(u.Id), ct);
        return (rows, accounts, kept);
    }

    /// <summary>
    /// 409 <c>demo_in_use</c> when removing would reach a real business: a branch group headed by a demo business with a real branch in
    /// it, or a real (or business-less) row pointing at a demo row through a foreign key that cascades. Nothing is removed then.
    /// </summary>
    private async Task EnsureNothingRealDependsAsync(List<(string Table, IEntityType Type)> tables, Guid[] ids, CancellationToken ct)
    {
        var realBranches = await (from m in db.BranchGroupMembers
                                  join g in db.BranchGroups on m.GroupId equals g.Id
                                  join t in db.Tenants.IgnoreQueryFilters() on m.TenantId equals t.Id
                                  where ids.Contains(g.HeadTenantId) && !t.IsDemo
                                  select t.Name).Distinct().ToListAsync(ct);
        if (realBranches.Count > 0)
            throw new ConflictException($"A demo business heads a branch group with real businesses in it ({string.Join(", ", realBranches)}). " +
                "Take them out of the group first; removing demo data never touches a real business.", "demo_in_use");

        // Which rows go: every row of the tenant tables with a demo tenant_id, the demo tenants and the branch groups they head.
        var principals = tables.ToDictionary(t => t.Table, _ => "tenant_id", StringComparer.Ordinal);
        principals["tenants"] = "id";
        principals["branch_groups"] = "head_tenant_id";
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in db.Model.GetEntityTypes())
        {
            if (e.IsOwned() || e.GetTableName() is not { } table || e.GetViewName() is not null || !HasColumn(table, "tenant_id")) continue;
            var store = StoreObjectIdentifier.Table(table, e.GetSchema());
            foreach (var fk in e.GetForeignKeys())
            {
                if (fk.DeleteBehavior != DeleteBehavior.Cascade || fk.PrincipalEntityType.GetTableName() is not { } parent
                    || !principals.TryGetValue(parent, out var owner)) continue;
                var parentStore = StoreObjectIdentifier.Table(parent, fk.PrincipalEntityType.GetSchema());
                var cols = fk.Properties.Select(p => p.GetColumnName(store)).ToList();
                var keys = fk.PrincipalKey.Properties.Select(p => p.GetColumnName(parentStore)).ToList();
                if (cols.Any(c => c is null) || keys.Any(k => k is null) || cols is ["tenant_id"]) continue; // its own tenant: a demo row
                if (!seen.Add($"{table}:{string.Join(",", cols)}->{parent}")) continue;
                var on = string.Join(" AND ", cols.Zip(keys, (c, k) => $"d.\"{c}\" = p.\"{k}\""));
#pragma warning disable EF1002 // table and column names come from the model, never from input
                var count = await db.Database.SqlQueryRaw<int>(
                    $"SELECT count(*)::int AS \"Value\" FROM \"{table}\" d JOIN \"{parent}\" p ON {on} WHERE p.\"{owner}\" = ANY(@ids) AND (d.tenant_id IS NULL OR NOT d.tenant_id = ANY(@ids))",
                    new NpgsqlParameter("ids", ids)).SingleAsync(ct);
#pragma warning restore EF1002
                if (count > 0) found.Add($"{table} ({count} pointing at {parent})");
            }
        }
        if (found.Count > 0)
            throw new ConflictException($"Rows of real businesses point at demo data and would be deleted with it: {string.Join(", ", found)}. " +
                "Remove or detach them first; removing demo data never touches a real business.", "demo_in_use");
    }

    /// <summary>Property names that hold a storage key (a file in <see cref="IFileStorage"/>) on a business's rows.</summary>
    private static readonly HashSet<string> StorageKeyProperties =
    [
        "LogoKey", "SignatureKey", "StampKey", "PhotoKey", "FileKey", "ResultFileKey", "AttachmentKey", "StorageKey", "ReceiptKey",
        "BrochureKey", "OriginalKey", "SourceKey", "PlaybackKey",
    ];

    /// <summary>The storage keys of the demo businesses' files: <c>stored_files</c> and the key columns of their rows (logos, signatures, ...).</summary>
    private async Task<List<string>> StoredKeysAsync(List<(string Table, IEntityType Type)> tables, Guid[] ids, CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (table, type) in tables)
        {
            var store = StoreObjectIdentifier.Table(table, type.GetSchema());
            var cols = type.GetProperties().Where(p => p.ClrType == typeof(string) && (StorageKeyProperties.Contains(p.Name) || (type.ClrType == typeof(StoredFile) && p.Name == nameof(StoredFile.Key))))
                .Select(p => p.GetColumnName(store)).OfType<string>().Distinct();
            foreach (var col in cols)
            {
#pragma warning disable EF1002 // table and column names come from the model, never from input
                keys.UnionWith(await db.Database.SqlQueryRaw<string>($"SELECT DISTINCT \"{col}\" AS \"Value\" FROM \"{table}\" WHERE tenant_id = ANY(@ids) AND \"{col}\" IS NOT NULL AND \"{col}\" <> ''",
                    new NpgsqlParameter("ids", ids)).ToListAsync(ct));
#pragma warning restore EF1002
            }
        }
        return keys.ToList();
    }

    /// <summary>After the commit: deletes the files, best effort (a failure is logged and the rest go on).</summary>
    private async Task DeleteFilesAsync(List<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var storage = services.GetService<IFileStorage>();
        var logger = services.GetService<ILogger<DemoDataService>>();
        if (storage is null) return;
        foreach (var key in keys)
        {
            try { await storage.DeleteAsync(key, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Demo removal: could not delete stored file {Key}", key);
            }
        }
    }

    /// <summary>
    /// Deletes demo accounts (<see cref="AppUser.IsDemo"/>) that no longer belong to anything: no row of any business (a membership, a
    /// guardian, a student, a patient link, ...) and no admin role points at them. Their own rows (sessions, notifications, codes) go too.
    /// </summary>
    private async Task<int> RemoveDemoAccountsAsync(List<Guid> touched, CancellationToken ct)
    {
        var candidates = await db.Users.Where(u => u.IsDemo).Select(u => new Account(u.Id, u.Email)).ToListAsync(ct);
        return await RemoveAccountsAsync(candidates, "is_demo", ct);
    }

    private sealed record Account(Guid Id, string? Email);

    /// <summary>
    /// Deletes the <paramref name="candidates"/> no business row names (nor the platform admin list), with their own rows outside any
    /// business, where <paramref name="guard"/> (fixed SQL) still holds on the account.
    /// </summary>
    private async Task<int> RemoveAccountsAsync(List<Account> candidates, string guard, CancellationToken ct)
    {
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
#pragma warning disable EF1002 // the guard is one of this class's fixed strings, never input
        var deleted = await db.Database.ExecuteSqlRawAsync($"DELETE FROM users WHERE id = ANY(@ids) AND {guard}", [new NpgsqlParameter("ids", doomedIds)], ct);
#pragma warning restore EF1002
        await tx.CommitAsync(ct);
        return deleted;
    }

    // ---------- Security pass: sign-ups never confirmed (AbandonedSignupJobs decides which) ----------

    private const string AbandonedGuard = "NOT is_demo AND NOT email_confirmed AND last_login_at IS NULL";

    /// <summary>
    /// Of <paramref name="tenantIds"/>, the real businesses holding nothing made or changed after their sign-up's provisioning (every row of
    /// every business table created and last updated within 10 minutes of the business itself).
    /// </summary>
    internal async Task<List<Guid>> UntouchedSinceSignupAsync(List<Guid> tenantIds, CancellationToken ct)
    {
        if (tenantIds.Count == 0) return [];
        var ids = tenantIds.ToArray();
        var touched = new HashSet<Guid>(await db.Tenants.IgnoreQueryFilters()
            .Where(t => ids.Contains(t.Id) && (t.IsDemo || (t.UpdatedAt != null && t.UpdatedAt > t.CreatedAt.AddMinutes(10)))).Select(t => t.Id).ToListAsync(ct));
        foreach (var (table, _) in Tables(nameof(ITenantEntity.TenantId), exclude: typeof(Tenant)))
        {
            if (!HasColumn(table, "created_at")) continue;
            var updated = HasColumn(table, "updated_at") ? " OR d.updated_at > t.created_at + interval '10 minutes'" : "";
#pragma warning disable EF1002 // table and column names come from the model, never from input
            touched.UnionWith(await db.Database.SqlQueryRaw<Guid>(
                $"SELECT DISTINCT d.tenant_id AS \"Value\" FROM \"{table}\" d JOIN tenants t ON t.id = d.tenant_id WHERE d.tenant_id = ANY(@ids) " +
                $"AND (d.created_at > t.created_at + interval '10 minutes'{updated})", new NpgsqlParameter("ids", ids)).ToListAsync(ct));
#pragma warning restore EF1002
        }
        return tenantIds.Where(id => !touched.Contains(id)).ToList();
    }

    /// <summary>Removes the given abandoned sign-ups' businesses (never a demo one) and then the accounts (never a confirmed or demo one).</summary>
    internal async Task<(int Businesses, int Accounts)> RemoveAbandonedAsync(List<Guid> tenantIds, List<Guid> userIds, CancellationToken ct)
    {
        await RemoveTenantsAsync(tenantIds, ct, abandoned: true);
        var accounts = await db.Users.Where(u => userIds.Contains(u.Id) && !u.IsDemo && !u.EmailConfirmed).Select(u => new Account(u.Id, u.Email)).ToListAsync(ct);
        return (tenantIds.Count, await RemoveAccountsAsync(accounts, AbandonedGuard, ct));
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
