using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;

namespace Saas.IntegrationTests;

/// <summary>Security pass (files): private uploads never leak through /uploads, whatever the spelling of the path.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecurityFilesTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> SaveAsync(string key, string body = "secret")
    {
        using var scope = api.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        await storage.SaveAsync(key, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)), "text/plain", Ct);
        return key;
    }

    /// <summary>
    /// Sends the path exactly as given (HttpClient would tidy dot segments away), and also as Kestrel hands it over after decoding
    /// everything except %2F: the worst status of the two is returned.
    /// </summary>
    private async Task<HttpStatusCode> RawStatusAsync(string path)
    {
        var statuses = new List<int>();
        foreach (var form in new[] { path, path.Replace("%2E", ".").Replace("%5C", "\\") })
        {
            var context = await api.Server.SendAsync(c =>
            {
                c.Request.Method = "GET";
                c.Request.Path = new Microsoft.AspNetCore.Http.PathString(form);
            }, Ct);
            statuses.Add(context.Response.StatusCode);
        }
        return (HttpStatusCode)statuses.FirstOrDefault(s => s != 404, 404);
    }

    [Fact]
    public async Task Private_uploads_are_never_served_whatever_the_path_spelling()
    {
        var id = Guid.NewGuid().ToString("N");
        await SaveAsync($"private/sec/{id}.txt");
        await SaveAsync($"public-sec/{id}.txt", "public");

        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync($"/uploads/public-sec/{id}.txt", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await RawStatusAsync($"/uploads/public-sec/{id}.txt"));
        foreach (var path in new[]
        {
            $"/uploads/private/sec/{id}.txt",
            $"/uploads//private/sec/{id}.txt",
            $"/uploads///private/sec/{id}.txt",
            $"/uploads/./private/sec/{id}.txt",
            $"/uploads/%2Fprivate/sec/{id}.txt",
            $"/uploads/%2fprivate/sec/{id}.txt",
            $"/Uploads/Private/sec/{id}.txt",
            $"/uploads/PRIVATE/sec/{id}.txt",
            $"/uploads/public-sec/../private/sec/{id}.txt",
            $"/uploads/public-sec/%2E%2E/private/sec/{id}.txt",
            $"/uploads/%5Cprivate/sec/{id}.txt",
            $"/uploads/private%2Fsec/{id}.txt",
        })
        {
            var status = await RawStatusAsync(path);
            Assert.True(status == HttpStatusCode.NotFound, $"{path}: {(int)status}");
        }
    }

    [Fact]
    public async Task Uploads_paths_with_double_slashes_or_dot_segments_are_refused()
    {
        var id = Guid.NewGuid().ToString("N");
        await SaveAsync($"public-sec/{id}.txt", "public");
        foreach (var path in new[] { $"/uploads//public-sec/{id}.txt", $"/uploads/./public-sec/{id}.txt", $"/uploads/public-sec/.//{id}.txt" })
            Assert.Equal(HttpStatusCode.NotFound, await RawStatusAsync(path));
    }

    [Fact]
    public async Task Local_storage_refuses_keys_that_escape_into_a_sibling_folder()
    {
        using var scope = api.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        // The uploads root is ".../saas-it-uploads"; "../saas-it-uploads-evil/x" starts with the same characters but is outside it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenReadAsync("../saas-it-uploads-evil/x.txt", Ct));
    }
}
