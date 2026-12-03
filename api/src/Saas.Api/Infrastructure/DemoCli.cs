using Saas.Application.Common;
using Saas.Infrastructure.Demo;

namespace Saas.Api.Infrastructure;

/// <summary>
/// Demo data from the server, without a web request (like <see cref="AdminCli"/>):
/// <list type="bullet">
/// <item><c>dotnet Saas.Api.dll demo seed --owner owner@example.com --product school|care|all [--reseed]</c></item>
/// <item><c>dotnet Saas.Api.dll demo remove --yes [--product school|care]</c></item>
/// <item><c>dotnet Saas.Api.dll demo status</c></item>
/// </list>
/// Seeding prints the demo businesses, the sign-in addresses it made (they sign in with emailed codes; no password is ever set or
/// printed) and the counts. Both commands are audited.
/// </summary>
public static class DemoCli
{
    private const string Usage = """
        Usage:
          demo seed --owner <email> --product <school|care|all> [--reseed]
          demo remove --yes [--product <school|care>]
          demo status
        """;

    /// <summary>0 done; 1 refused or failed; 2 a bad command.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, CancellationToken ct)
    {
        if (args is not ["demo", var command, ..] || command is not ("seed" or "remove" or "status"))
        {
            await output.WriteLineAsync(Usage);
            return 2;
        }
        string? Option(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
        }
        bool Flag(string name) => args.Contains(name);

        using var scope = services.CreateScope();
        var demo = scope.ServiceProvider.GetRequiredService<DemoDataService>();
        try
        {
            switch (command)
            {
                case "seed":
                {
                    var owner = Option("--owner");
                    var product = Option("--product")?.Trim().ToLowerInvariant();
                    if (owner is null || product is null)
                    {
                        await output.WriteLineAsync(Usage);
                        return 2;
                    }
                    var outcomes = await demo.SeedAsync(owner, product, Flag("--reseed"), output, ct);
                    foreach (var o in outcomes.Where(o => !o.Skipped))
                    {
                        await output.WriteLineAsync($"\n{o.Product} sign-ins (emailed codes, no passwords):");
                        foreach (var l in o.Logins) await output.WriteLineAsync($"  {l.Business,-34} {l.Role,-28} {l.Email}");
                    }
                    return 0;
                }
                case "remove":
                {
                    if (!Flag("--yes"))
                    {
                        await output.WriteLineAsync("This deletes every demo business, its data and the accounts made only for it. Run again with --yes to go ahead.");
                        return 1;
                    }
                    var r = await demo.RemoveAsync(Option("--product")?.Trim().ToLowerInvariant(), ct);
                    await output.WriteLineAsync($"Removed {r.Businesses} demo businesses ({r.Rows} rows) and {r.Accounts} demo accounts."
                        + (r.AccountsKept > 0 ? $" Kept {r.AccountsKept} accounts that also belong to real businesses." : ""));
                    return 0;
                }
                default:
                {
                    var s = await demo.StatusAsync(ct);
                    await output.WriteLineAsync($"{s.Businesses.Count} demo businesses, {s.DemoAccounts} demo accounts. Seeders: {string.Join(", ", s.Products)}.");
                    foreach (var b in s.Businesses)
                        await output.WriteLineAsync($"  {b.DemoKey,-16} {b.Name,-36} /{b.Slug,-30} {(b.SeededAt is { } at ? $"seeded {at:yyyy-MM-dd HH:mm}" : "INCOMPLETE")}");
                    return 0;
                }
            }
        }
        catch (AppException ex)
        {
            await output.WriteLineAsync(ex.Message);
            return 1;
        }
    }
}
