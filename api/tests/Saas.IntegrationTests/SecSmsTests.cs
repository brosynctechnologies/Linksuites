using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Sms;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Security pass (sec-auth, SMS pumping): texts the platform pays for go only to Nigerian numbers, and stop for the day past a
/// platform-wide cap (429, warning logged).
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SecSmsTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpClient Parent, Guid UserId)> ParentAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host)
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync($"Sec Sms School {Guid.NewGuid().ToString("N")[..6]}");
        var classId = await kit.ClassAsync(school);
        var studentId = await kit.StudentAsync(school, classId, "Ada");
        var guardianId = await kit.GuardianAsync(school, studentId, "Ada Parent", "08030000009", $"sec-sms-{Guid.NewGuid():N}@example.com");
        var (signedIn, userId) = await kit.ParentAsync(school, guardianId);
        return (ApiFixture.On(host, signedIn), userId);
    }

    private static string NigerianMobile() => "080" + Random.Shared.Next(10_000_000, 99_999_999);

    private Task<int> PlatformTextsTodayAsync() => api.WithDbAsync(db =>
    {
        var dayStart = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        return db.SmsMessages.IgnoreQueryFilters().CountAsync(m => (m.Type == SmsType.SignInCode || m.Type == SmsType.PhoneCode) && m.CreatedAt >= dayStart, Ct);
    });

    [Fact]
    public async Task Phone_check_codes_only_go_to_Nigerian_numbers()
    {
        await using var host = api.WithWebHostBuilder(b => b.UseSetting("Sms:Enabled", "true").UseSetting("Sms:Provider", "Log").UseSetting("Jobs:SmsEnabled", "false"));
        var (parent, userId) = await ParentAsync(host);
        foreach (var foreign in new[] { "+44 7700 900123", "+1 202 555 0143", "00881 2345 6789" })
        {
            var response = await parent.PutAsJsonAsync("/api/parent/profile/phone", new { phone = foreign }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Nigerian", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(0, await api.WithDbAsync(db => db.SmsMessages.IgnoreQueryFilters().CountAsync(m => m.UserId == userId, Ct)));
        Assert.Equal(HttpStatusCode.OK, (await parent.PutAsJsonAsync("/api/parent/profile/phone", new { phone = NigerianMobile() }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Platform_paid_texts_stop_at_the_daily_cap()
    {
        var cap = await PlatformTextsTodayAsync() + 1;
        await using var host = api.WithWebHostBuilder(b => b.UseSetting("Sms:Enabled", "true").UseSetting("Sms:Provider", "Log")
            .UseSetting("Jobs:SmsEnabled", "false").UseSetting("Sms:DailyCap", cap.ToString()));
        var (parent, userId) = await ParentAsync(host);

        Assert.Equal(HttpStatusCode.OK, (await parent.PutAsJsonAsync("/api/parent/profile/phone", new { phone = NigerianMobile() }, Ct)).StatusCode);
        var refused = await parent.PutAsJsonAsync("/api/parent/profile/phone", new { phone = NigerianMobile() }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(SmsOutbox.CapReached, (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct)).GetProperty("detail").GetString());
        Assert.Equal(1, await api.WithDbAsync(db => db.SmsMessages.IgnoreQueryFilters().CountAsync(m => m.UserId == userId, Ct)));
    }
}
