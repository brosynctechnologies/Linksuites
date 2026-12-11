using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Saas.Application.Billing;
using Saas.Infrastructure.Demo;
using Saas.Infrastructure.Persistence;

namespace Saas.IntegrationTests;

/// <summary>
/// The API serving as the limited database role from deploy/db-least-privilege.sql, with migrations and seeding over the admin
/// (ConnectionStrings:Migrations) connection: everyday flows still work, and the role can't change the schema.
/// </summary>
[Collection(nameof(SecurityCollection))]
public sealed partial class LeastPrivilegeDbTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Role = "linksuite_app";
    private const string Password = "limited-role-test-password-0123456789";

    [GeneratedRegex(@"^\\.*$", RegexOptions.Multiline)]
    private static partial Regex PsqlMetaCommand();

    /// <summary>Runs deploy/db-least-privilege.sql as psql would with <c>-v app_password=...</c> (meta-commands dropped).</summary>
    private async Task RunScriptAsync()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "deploy", "db-least-privilege.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var sql = await File.ReadAllTextAsync(Path.Combine(dir.FullName, "deploy", "db-least-privilege.sql"), Ct);
        sql = PsqlMetaCommand().Replace(sql, "").Replace(":'app_password'", $"'{Password}'");
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private string LimitedConnectionString() =>
        new NpgsqlConnectionStringBuilder(api.ConnectionString) { Username = Role, Password = Password }.ConnectionString;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    private async Task<(HttpClient Client, JsonElement Auth)> SignUpAsync(WebApplicationFactory<Program> host, object body)
    {
        var client = host.CreateClient();
        var auth = await Json(await api.SignUpAsync(client, "/api/auth/signup", body, Ct));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return (client, auth);
    }

    [Fact]
    public async Task The_api_runs_as_the_limited_role_and_that_role_cannot_change_the_schema()
    {
        await RunScriptAsync();
        await RunScriptAsync(); // idempotent

        // The deploy: requests as linksuite_app (DB_APP_USER / DB_APP_PASSWORD), migrations and seeding as postgres.
        var host = api.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Migrations", api.ConnectionString);
            b.UseSetting("DB_APP_USER", Role);
            b.UseSetting("DB_APP_PASSWORD", Password);
        });
        _ = host.Server; // boots: migrates and seeds over the admin connection

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(Role, (await db.Database.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").ToListAsync(Ct)).Single());
            Assert.Equal(api.ConnectionString, scope.ServiceProvider.GetRequiredService<DatabaseConnections>().Migrations);
        }

        // A school adds a student.
        var id = Guid.NewGuid().ToString("N")[..8];
        var (school, _) = await SignUpAsync(host, new
        {
            fullName = "Limited Proprietor", email = $"limited-school-{id}@example.com", password = "orchid-lantern-73", country = "NG",
            product = "school", businessName = $"Limited Academy {id}",
        });
        var level = await Json(await school.PostAsJsonAsync("/api/school/levels", new { name = "JSS 1", stage = "Jss", order = 10, hasStudentLogins = true }, Ct));
        var klass = await Json(await school.PostAsJsonAsync("/api/school/classes", new { levelId = level.GetProperty("id").GetGuid(), arm = "A" }, Ct));
        await Json(await school.PostAsJsonAsync("/api/school/students",
            new { admissionNo = $"ADM-{id}", firstName = "Ada", lastName = "Obi", gender = "Female", classId = klass.GetProperty("id").GetGuid() }, Ct));

        // A store takes an order (document counters and order numbers are raw UPDATE ... RETURNING).
        var (store, storeAuth) = await SignUpAsync(host, new
        {
            fullName = "Limited Seller", email = $"limited-store-{id}@example.com", password = "orchid-lantern-73", storeName = $"Limited Store {id}",
            whatsappNumber = "08031234567", country = "NG",
        });
        var rice = await Json(await store.PostAsJsonAsync("/api/products", new { name = "Rice", priceMinor = 300_000, inStock = true, isActive = true }, Ct));
        var order = await Json(await host.CreateClient().PostAsJsonAsync($"/api/public/stores/{storeAuth.GetProperty("tenant").GetProperty("slug").GetString()}/orders", new
        {
            items = new[] { new { productId = rice.GetProperty("id").GetGuid(), quantity = 1 } },
            fulfilment = "Pickup", customerName = "Bola", phone = "0803 000 0000",
        }, Ct));
        Assert.Equal(1001, order.GetProperty("number").GetInt64());

        // Demo data: seed and remove (raw DELETEs across every tenant table) as the limited role.
        using (var scope = host.Services.CreateScope())
        {
            await DemoTestKit.EnsureOwnerAsync(api);
            var demo = scope.ServiceProvider.GetRequiredService<DemoDataService>();
            var seeded = await demo.SeedAsync(DemoTestKit.OwnerEmail, Products.WhatsAppOrders, false, TextWriter.Null, Ct);
            Assert.NotEmpty(seeded);
            var removed = await demo.RemoveAsync(Products.WhatsAppOrders, Ct);
            Assert.True(removed.Businesses > 0);
        }

        // DDL is refused for the role.
        await using var limited = new NpgsqlConnection(LimitedConnectionString());
        await limited.OpenAsync(Ct);
        foreach (var ddl in new[]
                 {
                     "CREATE TABLE limited_probe (id int)", "ALTER TABLE tenants ADD COLUMN limited_probe int", "DROP TABLE job_runs",
                     "TRUNCATE notifications", "CREATE SCHEMA limited_probe",
                 })
        {
            await using var command = new NpgsqlCommand(ddl, limited);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.True(refused.SqlState is PostgresErrorCodes.InsufficientPrivilege, $"{ddl}: {refused.SqlState} {refused.MessageText}");
        }
        await using (var check = new NpgsqlCommand("SELECT rolsuper OR rolbypassrls OR rolcreatedb OR rolcreaterole FROM pg_roles WHERE rolname = current_user", limited))
            Assert.False((bool)(await check.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public void Without_a_limited_role_the_api_keeps_the_configured_connection_and_warns()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Host=db;Database=saas;Username=postgres;Password=pw",
        }).Build();
        var connections = DatabaseConnections.Resolve(config);
        Assert.Equal("Host=db;Database=saas;Username=postgres;Password=pw", connections.App);
        Assert.Equal(connections.App, connections.Migrations);
        Assert.Contains("DB_APP_PASSWORD", connections.Warning);

        var limited = DatabaseConnections.Resolve(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Host=db;Database=saas;Username=postgres;Password=pw",
            ["ConnectionStrings:Migrations"] = "Host=db;Database=saas;Username=postgres;Password=pw",
            ["DB_APP_PASSWORD"] = "app-secret",
        }).Build());
        var app = new NpgsqlConnectionStringBuilder(limited.App);
        Assert.Equal(("linksuite_app", "app-secret"), (app.Username, app.Password));
        Assert.Equal("postgres", new NpgsqlConnectionStringBuilder(limited.Migrations).Username);
        Assert.Null(limited.Warning);
    }
}
