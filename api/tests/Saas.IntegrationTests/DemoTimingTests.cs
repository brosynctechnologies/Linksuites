using System.Diagnostics;

namespace Saas.IntegrationTests;

/// <summary>
/// Times a full seed of every product as the server command runs it (explicit: run with
/// <c>--filter-query "/*/*/DemoTimingTests/*"</c> or by name). Writes the command's output and the time to demo-seed-timing.txt in the temp folder.
/// </summary>
[Collection(nameof(DemoCollection))]
public sealed class DemoTimingTests(ApiFixture api)
{
    [Fact(Explicit = true)]
    public async Task Full_seed_of_all_products_timed()
    {
        await DemoTestKit.EnsureOwnerAsync(api);
        var watch = Stopwatch.StartNew();
        var (code, text) = await DemoTestKit.CliAsync(api, "seed", "--owner", DemoTestKit.OwnerEmail, "--product", "all", "--reseed");
        watch.Stop();
        var removeWatch = Stopwatch.StartNew();
        var (removeCode, removeText) = await DemoTestKit.CliAsync(api, "remove", "--yes");
        removeWatch.Stop();
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "demo-seed-timing.txt"),
            $"seed all: {watch.Elapsed.TotalSeconds:0.0}s (exit {code})\nremove all: {removeWatch.Elapsed.TotalSeconds:0.0}s (exit {removeCode})\n\n{text}\n{removeText}",
            TestContext.Current.CancellationToken);
        Assert.Equal(0, code);
        Assert.Equal(0, removeCode);
    }
}
