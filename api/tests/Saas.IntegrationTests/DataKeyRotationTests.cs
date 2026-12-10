using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Infrastructure.Platform;

namespace Saas.IntegrationTests;

/// <summary>
/// Its own database: the rotation deletes the suite's Data Protection keys, which would pull the keys out from under every other test.
/// Runs alone, like the demo tests.
/// </summary>
[CollectionDefinition(nameof(DataKeysCollection), DisableParallelization = true)]
public sealed class DataKeysCollection : ICollectionFixture<ApiFixture>;

/// <summary>Security pass item 13: Data Protection keys stored encrypted with a certificate, and the command that moves old data onto them.</summary>
[Collection(nameof(DataKeysCollection))]
public sealed class DataKeyRotationTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Password = "test-pfx-password";

    /// <summary>A self-signed RSA certificate with its private key, written as a password-protected PFX.</summary>
    private static string WritePfx()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=linksuite-data-protection-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var path = Path.Combine(Path.GetTempPath(), $"saas-dp-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, Password));
        return path;
    }

    private static async Task<(int Code, string Output)> RunAsync(IServiceProvider services, params string[] args)
    {
        var output = new StringWriter();
        var code = await Saas.Api.Infrastructure.SecurityCli.RunAsync(services, args, output, Ct);
        return (code, output.ToString());
    }

    private Task<List<string>> KeyXmlAsync() =>
        api.WithDbAsync(db => db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml!).ToListAsync(Ct));

    [Fact]
    public async Task Rotation_moves_secrets_onto_a_certificate_protected_key_and_deletes_the_plain_keys()
    {
        // Before: a secret stored under the key the host made without a certificate, which sits in the database as plain XML.
        var (_, auth) = await api.SignupInvoicesAsync("DataKeys");
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var stored = api.Services.GetRequiredService<ISecretProtector>().Protect("sk_test_rotate_me");
        await api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.PaystackSecretKeyProtected, stored), Ct));
        var oldKey = DataKeyRotation.PayloadKeyId(stored);
        Assert.NotNull(oldKey);
        Assert.All(await KeyXmlAsync(), xml => Assert.True(DataKeyRotation.IsPlainKey(xml)));

        // Without a certificate the command refuses: the new key would be just as exposed.
        var refused = await RunAsync(api.Services, "security", "rotate-data-keys");
        Assert.Equal(1, refused.Code);
        Assert.Contains("certificate", refused.Output);
        Assert.Equal(2, (await RunAsync(api.Services, "security", "rotate-data-keys", "--yes")).Code);

        var pfx = WritePfx();
        try
        {
            using var host = api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Database:MigrateOnStartup", "false");
                b.UseSetting("DataProtection:CertificatePath", pfx);
                b.UseSetting("DataProtection:CertificatePassword", Password);
            });

            // Dry run: reports, changes nothing.
            var dry = await RunAsync(host.Services, "security", "rotate-data-keys", "--dry-run");
            Assert.Equal(0, dry.Code);
            Assert.Contains("Would re-encrypt", dry.Output);
            Assert.Contains("business_settings.paystack_secret_key_protected", dry.Output.Replace("\"", ""));
            Assert.Equal(stored, await StoredAsync(tenantId));
            Assert.All(await KeyXmlAsync(), xml => Assert.True(DataKeyRotation.IsPlainKey(xml)));

            var run = await RunAsync(host.Services, "security", "rotate-data-keys");
            Assert.True(run.Code == 0, run.Output);
            Assert.Contains("Deleted", run.Output);

            // After: only certificate-protected keys in the database, the secret re-encrypted under one of them and still readable.
            var keys = await KeyXmlAsync();
            Assert.NotEmpty(keys);
            Assert.DoesNotContain(keys, DataKeyRotation.IsPlainKey);
            Assert.All(keys.Where(x => x.StartsWith("<key", StringComparison.Ordinal)), x => Assert.Contains("encryptedSecret", x));
            var rotated = await StoredAsync(tenantId);
            Assert.NotEqual(stored, rotated);
            Assert.NotEqual(oldKey, DataKeyRotation.PayloadKeyId(rotated!));
            Assert.Equal("sk_test_rotate_me", host.Services.GetRequiredService<ISecretProtector>().Unprotect(rotated!));

            // Running it again changes nothing.
            var again = await RunAsync(host.Services, "security", "rotate-data-keys");
            Assert.Equal(0, again.Code);
            Assert.Contains("Nothing to do", again.Output);
            Assert.Equal(rotated, await StoredAsync(tenantId));
        }
        finally
        {
            File.Delete(pfx);
        }
    }

    private Task<string?> StoredAsync(Guid tenantId) =>
        api.WithDbAsync(db => db.BusinessSettings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId)
            .Select(b => b.PaystackSecretKeyProtected).SingleAsync(Ct));
}
