using System.Data.Common;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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
/// Moves everything off the Data Protection keys that were stored before the certificate was configured: checks every stored value made
/// with an unencrypted key (any text column, and text-list jsonb columns, holding "CfDJ8…" payloads) can be read, makes sure there is a
/// current key written under the certificate (creating one when there isn't), revokes the unencrypted keys so it becomes the default,
/// then re-encrypts those values under it and deletes the unencrypted key rows in one transaction. Safe to run again: with no unencrypted keys left it changes nothing. Run it with the API stopped, so no running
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

        var protector = provider.CreateProtector(Purpose);
        var persisted = (IPersistedDataProtector)protector;
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);

        // Pass 1: find every value made with a plain key and check it can be read, before anything changes.
        var found = new List<(TextColumn Column, string[] Key, string Value)>();
        foreach (var column in TextColumns())
        {
            await using var select = connection.CreateCommand();
            select.CommandText = $"SELECT {string.Join(", ", column.KeyColumns.Select(k => $"{Quote(k)}::text"))}, {Quote(column.Column)}::text " +
                $"FROM {column.Table} WHERE {Quote(column.Column)}::text LIKE '%{Marker}%'";
            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                found.Add((column, column.KeyColumns.Select((_, i) => reader.GetString(i)).ToArray(), reader.GetString(column.KeyColumns.Count)));
        }
        int values = 0, unreadable = 0;
        var touched = new List<(TextColumn Column, string[] Key, string Value)>();
        foreach (var row in found)
        {
            var (_, count, bad) = Rewrite(row.Column.Json, row.Value, plainIds, v => { persisted.DangerousUnprotect(Bytes(v), true, out _, out _); return v; });
            unreadable += bad;
            values += count;
            if (count > 0) touched.Add(row);
        }
        var columns = touched.GroupBy(r => $"{r.Column.Table}.{r.Column.Column}").Select(g => $"{g.Key}: {g.Count()}").ToList();
        if (dryRun) return new(plainRows.Count, false, values, touched.Count, unreadable, 0, columns);
        if (unreadable > 0)
            throw new InvalidOperationException($"{unreadable} stored value(s) made with an unencrypted key could not be decrypted; nothing was changed. " +
                "Check the data, then run the command again.");

        // A current key written under the certificate, and the plain keys revoked so it becomes the default (a revoked key still decrypts
        // below, through DangerousUnprotect; if a later step fails, running the command again finishes the move).
        var now = clock.GetUtcNow();
        var newKey = false;
        var all = keys.GetAllKeys();
        if (!all.Any(k => !plainIds.Contains(k.KeyId) && !k.IsRevoked && k.ActivationDate <= now && k.ExpirationDate > now.AddDays(2)))
        {
            keys.CreateNewKey(now, now.AddDays(90));
            newKey = true;
        }
        foreach (var k in all.Where(k => plainIds.Contains(k.KeyId) && !k.IsRevoked))
            keys.RevokeKey(k.KeyId, "Moved under the Data Protection certificate (security rotate-data-keys).");
        // The key ring is refreshed in the background after a change: wait until new payloads are made with the certificate's key.
        for (var attempt = 0; ; attempt++)
        {
            if (PayloadKeyId(protector.Protect("probe")) is { } probe && !plainIds.Contains(probe)) break;
            if (attempt >= 120) throw new InvalidOperationException("The new key didn't become the default; nothing was changed. Run the command again.");
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        // Pass 2: re-encrypt under the new default key and delete the plain keys, in one transaction.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var transaction = tx.GetDbTransaction();
        foreach (var (column, key, value) in touched)
        {
            var (rewritten, _, _) = Rewrite(column.Json, value, plainIds, v =>
            {
                var plain = Encoding.UTF8.GetString(persisted.DangerousUnprotect(Bytes(v), true, out _, out _));
                var again = protector.Protect(plain);
                if (PayloadKeyId(again) is { } id && plainIds.Contains(id))
                    throw new InvalidOperationException("The default key is still an unencrypted one; nothing was changed. Run the command again.");
                return again;
            });
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            var where = string.Join(" AND ", column.KeyColumns.Select((k, i) => $"{Quote(k)}::text = @k{i}"));
            update.CommandText = $"UPDATE {column.Table} SET {Quote(column.Column)} = @v{(column.Json ? "::jsonb" : "")} WHERE {where}";
            Add(update, "v", rewritten);
            for (var i = 0; i < key.Length; i++) Add(update, $"k{i}", key[i]);
            await update.ExecuteNonQueryAsync(ct);
        }
        var ids = plainRows.Select(r => r.Id).ToList();
        var removed = await db.DataProtectionKeys.Where(k => ids.Contains(k.Id)).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return new(plainRows.Count, newKey, values, touched.Count, 0, removed, columns);
    }

    private static byte[] Bytes(string payload) => WebEncoders.Base64UrlDecode(payload);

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

    private static (string Value, int Count, int Unreadable) Rewrite(bool json, string value, HashSet<Guid> plainIds, Func<string, string> transform) =>
        json ? RewriteList(value, plainIds, transform) : RewriteOne(value, plainIds, transform);

    /// <summary>Applies <paramref name="transform"/> to a payload made with one of the plain keys; anything else is left alone.</summary>
    private static (string Value, int Count, int Unreadable) RewriteOne(string value, HashSet<Guid> plainIds, Func<string, string> transform)
    {
        if (!value.StartsWith(Marker, StringComparison.Ordinal) || PayloadKeyId(value) is not { } id || !plainIds.Contains(id)) return (value, 0, 0);
        try
        {
            return (transform(value), 1, 0);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return (value, 0, 1);
        }
    }

    private static (string Value, int Count, int Unreadable) RewriteList(string json, HashSet<Guid> plainIds, Func<string, string> transform)
    {
        List<string>? items;
        try { items = JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return (json, 0, 0); }
        if (items is null) return (json, 0, 0);
        int count = 0, bad = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var (v, c, u) = RewriteOne(items[i], plainIds, transform);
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
