using Saas.Infrastructure.Platform;

namespace Saas.Api.Infrastructure;

/// <summary>
/// Server-side security maintenance, run with the API stopped:
/// <c>dotnet Saas.Api.dll security rotate-data-keys [--dry-run]</c> moves stored secrets off Data Protection keys written before the
/// certificate was configured, then deletes those keys (see <see cref="DataKeyRotation"/>);
/// <c>dotnet Saas.Api.dll security move-private-media [--dry-run]</c> moves course media and photo originals stored before the security
/// pass into private storage (see <see cref="PrivateMediaMove"/>).
/// </summary>
public static class SecurityCli
{
    private const string Usage = """
        Usage:
          security rotate-data-keys [--dry-run]
          security move-private-media [--dry-run]
        """;

    /// <summary>0 when done (or nothing to do); 1 when it can't run (no certificate, unreadable data); 2 for a bad command.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, CancellationToken ct)
    {
        var dryRun = args.Skip(2).Contains("--dry-run");
        var unknown = args.Skip(2).Any(a => a != "--dry-run");
        if (args is not ["security", var command, ..] || unknown) return await BadAsync(output);
        return command switch
        {
            "rotate-data-keys" => await RotateAsync(services, dryRun, output, ct),
            "move-private-media" => await MoveAsync(services, dryRun, output, ct),
            _ => await BadAsync(output),
        };
    }

    private static async Task<int> BadAsync(TextWriter output)
    {
        await output.WriteLineAsync(Usage);
        return 2;
    }

    private static async Task<int> RotateAsync(IServiceProvider services, bool dryRun, TextWriter output, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var rotation = scope.ServiceProvider.GetRequiredService<DataKeyRotation>();
        DataKeyRotationReport report;
        try
        {
            report = await rotation.RunAsync(dryRun, ct);
        }
        catch (InvalidOperationException ex)
        {
            await output.WriteLineAsync(ex.Message);
            return 1;
        }
        if (report.UnencryptedKeys == 0)
        {
            await output.WriteLineAsync("No unencrypted Data Protection keys are stored. Nothing to do.");
            return 0;
        }
        var verb = dryRun ? "Would re-encrypt" : "Re-encrypted";
        await output.WriteLineAsync($"{report.UnencryptedKeys} unencrypted key(s) found.{(report.NewKeyCreated ? " Created a new key under the certificate." : "")}");
        await output.WriteLineAsync($"{verb} {report.Values} value(s) in {report.Rows} row(s).");
        foreach (var column in report.Columns) await output.WriteLineAsync($"  {column}");
        if (report.Unreadable > 0) await output.WriteLineAsync($"{report.Unreadable} value(s) could not be decrypted.");
        await output.WriteLineAsync(dryRun ? "Dry run: nothing was changed." : $"Deleted {report.KeysRemoved} unencrypted key(s).");
        return 0;
    }

    private static async Task<int> MoveAsync(IServiceProvider services, bool dryRun, TextWriter output, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var move = scope.ServiceProvider.GetRequiredService<PrivateMediaMove>();
        var report = await move.RunAsync(dryRun, output.WriteLine, ct);
        await output.WriteLineAsync($"{(dryRun ? "Would move" : "Moved")} {report.Moved} file(s); {report.Missing} missing; {report.Failed} failed.");
        if (dryRun) await output.WriteLineAsync("Dry run: nothing was changed.");
        return report.Failed > 0 ? 1 : 0;
    }
}
