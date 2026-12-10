using System.Text.Json;
using Saas.Application.Auth;

namespace Saas.UnitTests;

/// <summary>Security pass: no personal address ships as the bootstrap admin, and an empty setting means no bootstrap admin.</summary>
public class PlatformOptionsTests
{
    [Fact]
    public void Blank_admin_entries_never_make_anyone_an_admin()
    {
        var options = new PlatformOptions { AdminEmails = ["", "  "] };
        Assert.False(options.IsAdmin(""));
        Assert.False(options.IsAdmin("  "));
        Assert.False(options.IsAdmin("someone@example.com"));
        Assert.False(new PlatformOptions().IsAdmin("someone@example.com"));
        Assert.True(new PlatformOptions { AdminEmails = [" Boss@Example.com "] }.IsAdmin("boss@example.com"));
    }

    [Fact]
    public void The_committed_appsettings_names_no_admin_email()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Saas.Api", "appsettings.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "src", "Saas.Api", "appsettings.json")));
        var emails = json.RootElement.GetProperty("Platform").GetProperty("AdminEmails");
        Assert.All(emails.EnumerateArray(), e => Assert.True(string.IsNullOrWhiteSpace(e.GetString())));
    }
}
