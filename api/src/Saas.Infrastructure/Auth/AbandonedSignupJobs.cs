using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saas.Application.School;
using Saas.Infrastructure.Demo;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Auth;

/// <summary>
/// Security pass: removes sign-ups nobody confirmed. An account qualifies 48 hours after it was made when its email was never confirmed, it
/// never signed in or had a session, it is not a demo, student or platform admin account, and every business it belongs to is a real
/// (non-demo) one it is the only member of, holding nothing made or changed after its sign-up's provisioning. Those businesses go with all
/// their rows, then the account. Anything else (a confirmed account, a demo business, a business with data or other members) is kept.
/// </summary>
public sealed class AbandonedSignupJobs(AppDbContext db, DemoDataService removal, ILogger<AbandonedSignupJobs> logger)
{
    public static readonly TimeSpan Age = TimeSpan.FromHours(48);
    private const int Batch = 200;

    /// <param name="only">Tests: consider only these accounts.</param>
    public async Task<(int Accounts, int Businesses)> RunOnceAsync(DateTimeOffset now, CancellationToken ct, IReadOnlyCollection<Guid>? only = null)
    {
        var cutoff = now - Age;
        var candidates = await db.Users
            .Where(u => !u.EmailConfirmed && u.EmailConfirmedAt == null && !u.IsDemo && u.LastLoginAt == null && u.CreatedAt < cutoff)
            .Where(u => only == null || only.Contains(u.Id))
            .Where(u => !db.RefreshTokens.IgnoreQueryFilters().Any(t => t.UserId == u.Id) && !db.PlatformAdmins.Any(a => a.UserId == u.Id))
            .OrderBy(u => u.CreatedAt).Select(u => new { u.Id, u.Email }).Take(Batch).ToListAsync(ct);
        candidates = candidates.Where(c => !StudentLogins.IsStudentEmail(c.Email)).ToList();
        if (candidates.Count == 0) return (0, 0);

        var ids = candidates.Select(c => c.Id).ToList();
        var memberships = await db.Memberships.IgnoreQueryFilters().Where(m => ids.Contains(m.UserId)).Select(m => new { m.UserId, m.TenantId }).ToListAsync(ct);
        var tenantIds = memberships.Select(m => m.TenantId).Distinct().ToList();
        var members = await db.Memberships.IgnoreQueryFilters().Where(m => tenantIds.Contains(m.TenantId))
            .GroupBy(m => m.TenantId).Select(g => new { TenantId = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.TenantId, g => g.Count, ct);
        // Only real businesses with no other member and nothing beyond their provisioning (a demo business never qualifies).
        var untouched = (await removal.UntouchedSinceSignupAsync(tenantIds.Where(t => members.GetValueOrDefault(t) == 1).ToList(), ct)).ToHashSet();

        var accounts = 0;
        var businesses = 0;
        foreach (var user in ids)
        {
            var own = memberships.Where(m => m.UserId == user).Select(m => m.TenantId).ToList();
            if (own.Any(t => !untouched.Contains(t))) continue; // belongs somewhere real: kept
            try
            {
                var (b, a) = await removal.RemoveAbandonedAsync(own, [user], ct);
                businesses += b;
                accounts += a;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Something real points at it after all (the removal refuses): kept, and the rest go on.
                logger.LogWarning(ex, "Kept unconfirmed sign-up {UserId}: it could not be removed", user);
                db.ChangeTracker.Clear();
            }
        }
        if (accounts > 0) logger.LogInformation("Removed {Accounts} sign-ups never confirmed and {Businesses} empty businesses they made", accounts, businesses);
        return (accounts, businesses);
    }
}

/// <summary>Runs <see cref="AbandonedSignupJobs"/> once a day (first run 10 minutes after start). An advisory lock keeps it to one API instance.</summary>
public sealed class AbandonedSignupJobsHostedService(IServiceScopeFactory scopes, ILogger<AbandonedSignupJobsHostedService> logger) : BackgroundService
{
    private const long LockKey = 0x1_1A5_05E5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                await Jobs.JobRuns.TrackAsync(scopes, "signups", () => RunOnceAsync(stoppingToken), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Abandoned sign-up clean-up failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        var locked = (await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"").ToListAsync(ct)).Single();
        if (!locked) return;
        try
        {
            await scope.ServiceProvider.GetRequiredService<AbandonedSignupJobs>().RunOnceAsync(DateTimeOffset.UtcNow, ct);
        }
        finally
        {
            await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({LockKey}) AS \"Value\"").ToListAsync(CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }
}
