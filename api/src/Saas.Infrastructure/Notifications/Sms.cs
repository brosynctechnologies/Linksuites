using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saas.Application.Sms;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Notifications;

/// <summary>
/// Termii (developers.termii.com): <c>POST {base}/api/sms/send</c> with <c>api_key</c>, <c>to</c> (international digits), <c>from</c> (the
/// sender ID), <c>sms</c>, <c>type</c> "plain" and <c>channel</c> ("dnd" or "generic"); the answer carries <c>code</c> "ok" and
/// <c>message_id</c>. <c>GET {base}/api/get-balance?api_key=</c> answers <c>balance</c> and <c>currency</c>. Each account has its own base
/// URL on the Termii dashboard (<see cref="SmsOptions.BaseUrl"/>). The key travels in the query string of the balance call only;
/// HttpClient's own logs redact query strings (.NET 9 and later).
/// </summary>
public sealed class TermiiSmsSender(HttpClient http, SmsOptions options, ILogger<TermiiSmsSender> logger) : ISmsSender
{
    public string Name => "Termii";

    private string Base => options.BaseUrl.TrimEnd('/');

    public async Task<SmsSendResult> SendAsync(string to, string text, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync($"{Base}/api/sms/send", new Dictionary<string, string>
        {
            ["api_key"] = options.ApiKey ?? "", ["to"] = to, ["from"] = options.SenderId, ["sms"] = text, ["type"] = "plain", ["channel"] = options.Channel,
        }, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            // A 4xx (a bad number, an unapproved sender ID) won't change by trying again; 429 and 5xx might.
            var permanent = code is >= 400 and < 500 && response.StatusCode != HttpStatusCode.TooManyRequests;
            throw new SmsSendException($"Termii answered {code}: {Cut(Message(body) ?? body)}", permanent);
        }
        string? id = null, status = null, message = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            id = Text(root, "message_id_str") ?? Text(root, "message_id");
            status = Text(root, "code");
            message = Text(root, "message");
        }
        catch (JsonException)
        {
            logger.LogWarning("Termii answered a send with a body that isn't JSON");
        }
        if (id is null && !string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
            throw new SmsSendException($"Termii didn't take the text: {Cut(message ?? body)}", permanent: true);
        return new SmsSendResult(id);
    }

    public async Task<SmsProviderBalance?> BalanceAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Base}/api/get-balance?api_key={Uri.EscapeDataString(options.ApiKey ?? "")}", ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Termii answered {(int)response.StatusCode}: {Cut(Message(body) ?? body)}");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("balance", out var b)) return null;
        var amount = b.ValueKind == JsonValueKind.Number ? b.GetDecimal()
            : decimal.TryParse(b.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
        return new SmsProviderBalance(amount, Text(root, "currency") ?? "NGN");
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    private static string? Message(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Text(doc.RootElement, "message");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Cut(string s) => s.Length > 300 ? s[..300] : s;
}

/// <summary>Development and tests: writes the text to the log instead of sending it (sign-in codes show in the console).</summary>
/// <summary>Development sender: texts are written to the log. Outside Development the text itself (often a sign-in code) is never logged.</summary>
public sealed class LogSmsSender(ILogger<LogSmsSender> logger, IHostEnvironment env) : ISmsSender
{
    public string Name => "Log";

    public Task<SmsSendResult> SendAsync(string to, string text, CancellationToken ct)
    {
        if (env.IsDevelopment()) logger.LogInformation("SMS to {To}: {Text}", to, text);
        else logger.LogWarning("SMS to {To} not sent: SMS goes only to the log here ({Length} characters, not logged).", to, text.Length);
        return Task.FromResult(new SmsSendResult($"log-{Guid.NewGuid():N}"));
    }

    public Task<SmsProviderBalance?> BalanceAsync(CancellationToken ct) => Task.FromResult<SmsProviderBalance?>(null);
}

/// <summary>
/// Runs <see cref="SmsDelivery"/> every <see cref="SmsOptions.DeliverySeconds"/> seconds. An advisory lock keeps it to one API instance
/// (each text is also claimed with a conditional update).
/// </summary>
public sealed class SmsDeliveryHostedService(IServiceScopeFactory scopes, SmsOptions options, ILogger<SmsDeliveryHostedService> logger) : BackgroundService
{
    private const long LockKey = 0x1_1A5_0535;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.DeliverySeconds)));
        do
        {
            try
            {
                await Jobs.JobRuns.TrackAsync(scopes, "sms", () => RunOnceAsync(stoppingToken), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "SMS delivery failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        var locked = (await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"").ToListAsync(ct)).Single();
        if (!locked) return;
        try
        {
            await scope.ServiceProvider.GetRequiredService<SmsDelivery>().RunOnceAsync(DateTimeOffset.UtcNow, ct);
        }
        finally
        {
            await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({LockKey}) AS \"Value\"").ToListAsync(CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }
}
