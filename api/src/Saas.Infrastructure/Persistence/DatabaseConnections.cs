using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Saas.Infrastructure.Persistence;

/// <summary>
/// Least privilege: the API serves requests as a limited role (<c>DB_APP_USER</c>/<c>DB_APP_PASSWORD</c>, rows only, see
/// deploy/db-least-privilege.sql) and runs migrations and startup seeding, which need DDL, over <c>ConnectionStrings:Migrations</c>.
/// </summary>
/// <param name="App">The connection every request and job uses.</param>
/// <param name="Migrations">The admin connection for migrations and seeding (defaults to <c>ConnectionStrings:Default</c>).</param>
/// <param name="Warning">Set when the API would serve requests as a superuser-like account because no limited role is configured.</param>
public sealed record DatabaseConnections(string App, string Migrations, string? Warning)
{
    public const string AppUserKey = "DB_APP_USER";
    public const string AppPasswordKey = "DB_APP_PASSWORD";
    public const string DefaultAppUser = "linksuite_app";

    public static DatabaseConnections Resolve(IConfiguration config)
    {
        var configured = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not set.");
        var migrations = config.GetConnectionString("Migrations") is { Length: > 0 } m ? m : configured;
        var password = config[AppPasswordKey];
        if (string.IsNullOrEmpty(password))
        {
            var user = new NpgsqlConnectionStringBuilder(configured).Username;
            var warning = string.Equals(user, "postgres", StringComparison.OrdinalIgnoreCase)
                ? $"The API connects to the database as '{user}' because {AppPasswordKey} is not set. Create the limited role with " +
                  "deploy/db-least-privilege.sql and set DB_APP_PASSWORD (docs/deploy-vps-handoff.md)."
                : null;
            return new DatabaseConnections(configured, migrations, warning);
        }
        var limited = new NpgsqlConnectionStringBuilder(configured)
        {
            Username = config[AppUserKey] is { Length: > 0 } u ? u : DefaultAppUser,
            Password = password,
        };
        return new DatabaseConnections(limited.ConnectionString, migrations, null);
    }

    /// <summary>A context of its own over <paramref name="connectionString"/>, for migrations and seeding at startup.</summary>
    public static AppDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery).UseNetTopologySuite())
            .UseSnakeCaseNamingConvention()
            .Options;
        return new AppDbContext(options, new TenantContext(), new NoUser());
    }
}
