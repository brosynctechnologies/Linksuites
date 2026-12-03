using Microsoft.Extensions.DependencyInjection;
using Saas.Domain.Core;
using Saas.Infrastructure.Demo;

namespace Saas.IntegrationTests;

/// <summary>
/// The demo data tests get their own API and database (a second <see cref="ApiFixture"/>): seeding makes hundreds of people and removal
/// deletes every demo business, which must not meet the main suite's data. It runs alone, after the main collection: the suite was
/// written for one collection at a time (shared test state and timing-sensitive job tests).
/// </summary>
[CollectionDefinition(nameof(DemoCollection), DisableParallelization = true)]
public sealed class DemoCollection : ICollectionFixture<ApiFixture>;

public static class DemoTestKit
{
    public const string OwnerEmail = "guysky19@gmail.com";

    /// <summary>Runs the demo command as the server would (<c>dotnet Saas.Api.dll demo ...</c>) and returns its exit code and output.</summary>
    public static async Task<(int Code, string Output)> CliAsync(ApiFixture api, params string[] args)
    {
        var output = new StringWriter();
        var code = await Saas.Api.Infrastructure.DemoCli.RunAsync(api.Services, ["demo", .. args], output, TestContext.Current.CancellationToken);
        return (code, output.ToString());
    }

    /// <summary>Seeds one product through the service and returns its outcome.</summary>
    public static async Task<DemoSeedOutcome> SeedAsync(ApiFixture api, string product, bool reseed = false)
    {
        using var scope = api.Services.CreateScope();
        var demo = scope.ServiceProvider.GetRequiredService<DemoDataService>();
        var outcomes = await demo.SeedAsync(OwnerEmail, product, reseed, TextWriter.Null, TestContext.Current.CancellationToken);
        return outcomes.Single();
    }

    /// <summary>The owner account as a real production user: it exists before any seeding, with a password.</summary>
    public static async Task<Guid> EnsureOwnerAsync(ApiFixture api)
    {
        using var scope = api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
        if (await users.FindByEmailAsync(OwnerEmail) is { } existing) return existing.Id;
        var owner = new AppUser { FullName = "Guy Owner", Email = OwnerEmail, UserName = OwnerEmail, EmailConfirmed = true };
        var created = await users.CreateAsync(owner, "owner-password-123");
        Assert.True(created.Succeeded);
        return owner.Id;
    }
}
