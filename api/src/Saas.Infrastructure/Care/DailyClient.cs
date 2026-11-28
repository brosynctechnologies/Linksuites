using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Saas.Application.Care;
using Saas.Application.Common;

namespace Saas.Infrastructure.Care;

/// <summary>
/// Daily's REST API (docs.daily.co/reference/rest-api), with <c>Authorization: Bearer {Daily:ApiKey}</c>:
/// <list type="bullet">
/// <item><c>POST /rooms</c> with <c>name</c>, <c>privacy</c> "private" (a meeting token is needed to join) and <c>properties.exp</c> (unix
/// seconds; nobody joins after it) and <c>properties.eject_at_room_exp</c> (the call ends then). The answer carries <c>name</c> and <c>url</c>.
/// No <c>enable_recording</c> is sent, so the room asks for no recording.</item>
/// <item><c>POST /meeting-tokens</c> with <c>properties.room_name</c> (the token opens that room only), <c>exp</c>, <c>is_owner</c>,
/// <c>user_name</c> and <c>eject_at_token_exp</c>. The answer is <c>{ token }</c>.</item>
/// </list>
/// A refusal or no answer is a 503 for the caller; the key never appears in a message.
/// </summary>
public sealed class DailyClient(HttpClient http, DailyOptions options, ILogger<DailyClient> logger) : IDailyClient
{
    private string Base => options.BaseUrl.TrimEnd('/');

    public async Task<DailyRoom> CreateRoomAsync(string name, DateTimeOffset expiresAt, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["name"] = name,
            ["privacy"] = "private",
            ["properties"] = new Dictionary<string, object> { ["exp"] = expiresAt.ToUnixTimeSeconds(), ["eject_at_room_exp"] = true },
        };
        using var doc = await PostAsync("rooms", body, ct);
        var root = doc.RootElement;
        var roomName = Text(root, "name") ?? name;
        var url = Text(root, "url") ?? $"https://{options.Host}/{roomName}";
        return new DailyRoom(roomName, url);
    }

    public async Task<string> CreateTokenAsync(string roomName, DateTimeOffset expiresAt, bool isOwner, string userName, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["properties"] = new Dictionary<string, object>
            {
                ["room_name"] = roomName, ["exp"] = expiresAt.ToUnixTimeSeconds(), ["is_owner"] = isOwner, ["user_name"] = userName,
                ["eject_at_token_exp"] = true,
            },
        };
        using var doc = await PostAsync("meeting-tokens", body, ct);
        return Text(doc.RootElement, "token") ?? throw new ServiceUnavailableException("The video service didn't return a meeting token. Try again in a minute.");
    }

    public async Task DeleteRoomAsync(string name, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, $"rooms/{Uri.EscapeDataString(name)}", null, ct, notFoundIsDone: true);
    }

    private Task<JsonDocument> PostAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool notFoundIsDone = false)
    {
        using var request = new HttpRequestMessage(method, $"{Base}/{path}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new ServiceUnavailableException("The video service didn't answer. Try again in a minute.");
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (notFoundIsDone && response.StatusCode == System.Net.HttpStatusCode.NotFound) return JsonDocument.Parse("{}");
            if (response.IsSuccessStatusCode && method == HttpMethod.Delete) return JsonDocument.Parse("{}"); // the answer isn't needed
            if (!response.IsSuccessStatusCode)
            {
                string? info = null;
                try
                {
                    using var error = JsonDocument.Parse(text);
                    info = Text(error.RootElement, "info") ?? Text(error.RootElement, "error");
                }
                catch (JsonException) { }
                // Wave 4 review: Daily's own words stay in the server log; the caller gets a plain message.
                logger.LogWarning("Daily refused {Method} {Path}: {Status} {Info}", method.Method, path, (int)response.StatusCode, Cut(info ?? text));
                throw new ServiceUnavailableException("The video service refused the request. Try again in a minute.");
            }
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                throw new ServiceUnavailableException("The video service gave an answer that couldn't be read. Try again in a minute.");
            }
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Cut(string s) => s.Length > 200 ? s[..200] : s;
}
