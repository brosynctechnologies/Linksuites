using System.Data.Common;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Platform;

/// <summary>
/// The Data Protection keys (which encrypt Paystack secret keys and clinical text at rest) are stored in PostgreSQL. With a certificate
/// configured (<c>DataProtection:CertificatePath</c>, a PFX, and <c>DataProtection:CertificatePassword</c>), every new key is written
/// encrypted with it, so a copy of the database alone no longer holds the keys that decrypt those columns. Older certificates (after a
/// renewal) go in <c>DataProtection:PreviousCertificatePaths</c>, with the same password, so keys written under them stay readable.
/// </summary>
public static class DataKeyCertificates
{
    public const string Section = "DataProtection";

    public static string? PathFrom(IConfiguration config) => Blank(config[$"{Section}:CertificatePath"]);

    public static IDataProtectionBuilder ProtectWithConfiguredCertificate(this IDataProtectionBuilder builder, IConfiguration config)
    {
        if (PathFrom(config) is not { } path) return builder;
        var password = config[$"{Section}:CertificatePassword"];
        var current = Load(path, password);
        var previous = config.GetSection($"{Section}:PreviousCertificatePaths").Get<string[]>() ?? [];
        return builder.ProtectKeysWithCertificate(current)
            .UnprotectKeysWithAnyCertificate([current, .. previous.Select(Blank).OfType<string>().Select(p => Load(p, password))]);
    }

    /// <summary>Loads a PFX with its private key. Keys stay in memory (nothing written to the machine's key store) where the OS allows it.</summary>
    public static X509Certificate2 Load(string path, string? password)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"DataProtection:CertificatePath points to {path}, which doesn't exist.");
        var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        var cert = X509CertificateLoader.LoadPkcs12FromFile(path, password, flags);
        if (!cert.HasPrivateKey) throw new InvalidOperationException($"The certificate at {path} has no private key; it must be a PFX with its key.");
        return cert;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>Warns at startup in Production when the Data Protection keys are stored without a certificate.</summary>
public sealed class DataKeyCertificateCheck(IHostEnvironment env, IConfiguration config, ILogger<DataKeyCertificateCheck> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (env.IsProduction() && DataKeyCertificates.PathFrom(config) is null)
            logger.LogWarning("DataProtection:CertificatePath is not set: Data Protection keys are stored in the database unencrypted. " +
                "Set DATA_PROTECTION_CERT_PATH and DATA_PROTECTION_CERT_PASSWORD, then run `security rotate-data-keys` (docs/deploy-vps-handoff.md).");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>What <see cref="DataKeyRotation"/> found or did.</summary>
public sealed record DataKeyRotationReport(
    int UnencryptedKeys, bool NewKeyCreated, int Values, int Rows, int Unreadable, int KeysRemoved, IReadOnlyList<string> Columns);

/// <summary>
/// Moves everything off the Data Protection keys that were stored before the certificate was configured: makes sure the current key is
/// one written under the certificate (creating one when it isn't), re-encrypts every stored value made with an unencrypted key (any
/// text column, and text-list jsonb columns, holding "CfDJ8…" payloads) under the current key in one transaction, then deletes the
/// unencrypted key rows. Safe to run again: with no unencrypted keys left it changes nothing. Run it with the API stopped, so no running
/// instance keeps encrypting with a key that is about to be removed.
/// </summary>
public sealed class DataKeyRotation(
    AppDbContext db, IKeyManager keys, IDataProtectionProvider provider, IOptions<KeyManagementOptions> keyOptions, TimeProvider clock)
{
    /// <summary>The purpose every stored secret uses (SecretProtector, and so ClinicalText).</summary>
    public const string Purpose = "Saas.Secrets.v1";
    private const string Marker = "CfDJ8";
    private static readonly byte[] Magic = [0x09, 0xF0, 0xC9, 0xF0];

    public bool CertificateConfigured => keyOptions.Value.XmlEncryptor is not null;

    public async Task<DataKeyRotationReport> RunAsync(bool dryRun, CancellationToken ct)
    {
        if (!CertificateConfigured)
            throw new InvalidOperationException("No certificate is configured (DataProtection:CertificatePath). Set it first, so the new key is stored encrypted.");

        var rows = await db.DataProtectionKeys.AsNoTracking().ToListAsync(ct);
        var plainRows = rows.Where(r => r.Xml is { } xml && IsPlainKey(xml)).ToList();
        var plainIds = plainRows.Select(r => KeyIdOf(r.Xml!)).OfType<Guid>().ToHashSet();
        if (plainRows.Count == 0) return new(0, false, 0, 0, 0, 0, []);

        var newKey = false;
        if (!dryRun)
        {
            var now = clock.GetUtcNow();
            var usable = keys.GetAllKeys().Any(k => !plainIds.Contains(k.KeyId) && !k.IsRevoked && k.ActivationDate <= now && k.ExpirationDate > now.AddDays(2));
            if (!usable)
            {
                keys.CreateNewKey(now, now.AddDays(90));
                newKey = true;
            }
        }

        var protector = provider.CreateProtector(Purpose);
        int values = 0, changedRows = 0, unreadable = 0;
        var columns = new List<string>();
        await using var tx = dryRun ? null : await db.Database.BeginTransactionAsync(ct);
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        var transaction = tx?.GetDbTransaction();

        foreach (var column in TextColumns())
        {
            var found = new List<(string[] Key, string Value)>();
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"SELECT {string.Join(", ", column.KeyColumns.Select(k => $"{Quote(k)}::text"))}, {Quote(column.Column)}::text " +
                    $"FROM {column.Table} WHERE {Quote(column.Column)}::text LIKE '%{Marker}%'";
                await using var reader = await select.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    found.Add((column.KeyColumns.Select((_, i) => reader.GetString(i)).ToArray(), reader.GetString(column.KeyColumns.Count)));
            }
            var touched = 0;
            foreach (var (key, value) in found)
            {
                var (rewritten, count, bad) = column.Json ? RewriteList(value, plainIds, protector) : RewriteOne(value, plainIds, protector);
                unreadable += bad;
                if (count == 0 || rewritten == value) continue;
                values += count;
                touched++;
                if (dryRun) continue;
                await using var update = connection.CreateCommand();
                update.Transaction = transaction;
                var where = string.Join(" AND ", column.KeyColumns.Select((k, i) => $"{Quote(k)}::text = @k{i}"));
                update.CommandText = $"UPDATE {column.Table} SET {Quote(column.Column)} = @v{(column.Json ? "::jsonb" : "")} WHERE {where}";
                Add(update, "v", rewritten);
                for (var i = 0; i < key.Length; i++) Add(update, $"k{i}", key[i]);
                await update.ExecuteNonQueryAsync(ct);
            }
            if (touched == 0) continue;
            changedRows += touched;
            columns.Add($"{column.Table}.{column.Column}: {touched}");
        }

        var removed = 0;
        if (!dryRun)
        {
            if (unreadable > 0)
                throw new InvalidOperationException($"{unreadable} stored value(s) made with an unencrypted key could not be decrypted; nothing was changed. " +
                    "Check the data, then run the command again.");
            var ids = plainRows.Select(r => r.Id).ToList();
            removed = await db.DataProtectionKeys.Where(k => ids.Contains(k.Id)).ExecuteDeleteAsync(ct);
            await tx!.CommitAsync(ct);
        }
        return new(plainRows.Count, newKey, values, changedRows, unreadable, dryRun ? 0 : removed, columns);
    }

    private sealed record TextColumn(string Table, string Column, IReadOnlyList<string> KeyColumns, bool Json);

    /// <summary>Every text column (and text-list jsonb column) in the model, once per table, with its table's primary key columns.</summary>
    private List<TextColumn> TextColumns()
    {
        var list = new List<TextColumn>();
        var seen = new HashSet<string>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            if (entity.GetTableName() is not { } tableName || entity.ClrType == typeof(Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey)) continue;
            var table = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            var pk = entity.FindPrimaryKey()?.Properties.Select(p => p.GetColumnName(table)).OfType<string>().ToList();
            if (pk is null || pk.Count == 0) continue;
            var qualified = entity.GetSchema() is { } schema ? $"{Quote(schema)}.{Quote(tableName)}" : Quote(tableName);
            foreach (var property in entity.GetProperties())
            {
                if (property.GetColumnName(table) is not { } column || property.IsPrimaryKey()) continue;
                var type = property.GetColumnType();
                var json = type == "jsonb" && (property.ClrType == typeof(List<string>) || property.ClrType == typeof(string[]));
                var text = property.ClrType == typeof(string) && (type == "text" || type.StartsWith("character varying", StringComparison.Ordinal));
                if (!json && !text) continue;
                if (seen.Add($"{qualified}.{column}")) list.Add(new(qualified, column, pk, json));
            }
        }
        return list;
    }

    private static (string Value, int Count, int Unreadable) RewriteOne(string value, HashSet<Guid> plainIds, IDataProtector protector)
    {
        if (!value.StartsWith(Marker, StringComparison.Ordinal) || PayloadKeyId(value) is not { } id || !plainIds.Contains(id)) return (value, 0, 0);
        try
        {
            return (protector.Protect(protector.Unprotect(value)), 1, 0);
        }
        catch (CryptographicException)
        {
            return (value, 0, 1);
        }
    }

    private static (string Value, int Count, int Unreadable) RewriteList(string json, HashSet<Guid> plainIds, IDataProtector protector)
    {
        List<string>? items;
        try { items = JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return (json, 0, 0); }
        if (items is null) return (json, 0, 0);
        int count = 0, bad = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var (v, c, u) = RewriteOne(items[i], plainIds, protector);
            items[i] = v;
            count += c;
            bad += u;
        }
        return (count == 0 ? json : JsonSerializer.Serialize(items), count, bad);
    }

    /// <summary>The key id inside a Data Protection payload: 4 magic bytes, then the key's 16-byte id.</summary>
    public static Guid? PayloadKeyId(string payload)
    {
        if (payload.Length < 28) return null;
        byte[] head;
        try { head = WebEncoders.Base64UrlDecode(payload[..28]); }
        catch (FormatException) { return null; }
        if (head.Length < 20 || !head.AsSpan(0, 4).SequenceEqual(Magic)) return null;
        return new Guid(head.AsSpan(4, 16));
    }

    /// <summary>A key element stored as plain XML: its secret is readable by anyone holding the database.</summary>
    public static bool IsPlainKey(string xml)
    {
        try
        {
            var element = XElement.Parse(xml);
            return element.Name.LocalName == "key" && !element.Descendants().Any(d => d.Name.LocalName == "encryptedSecret");
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    private static Guid? KeyIdOf(string xml) =>
        Guid.TryParse(XElement.Parse(xml).Attribute("id")?.Value, out var id) ? id : null;

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static void Add(DbCommand command, string name, string value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }
}
