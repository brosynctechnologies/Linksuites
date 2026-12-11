using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Api.Infrastructure;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Authenticator-app (TOTP) two-step sign-in for the admin console: enrolment with a QR code and a confirming code, an encrypted secret,
/// one-time recovery codes, the code asked for at sign-in instead of an emailed one, the "require for all admins" switch (enforced by the
/// API), turning it off, a super admin's reset, the server command, and guards so no change leaves the console without a super admin.
/// In the security collection (its own database, run alone): the require switch is platform-wide.
/// Codes are worked out from a fixed clock given to the API (<see cref="TotpClock"/>), so a test steps time on by 30 seconds for a new code.
/// </summary>
[Collection(nameof(SecurityCollection))]
public sealed class AdminTotpTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Password = "orchid-lantern-73";
    private const string Base = "/api/platform/account/authenticator";

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Next() => Now = Now.AddSeconds(Totp.StepSeconds);
    }

    /// <summary>The API with the authenticator clock fixed at <see cref="Clock"/> (the same database as the fixture).</summary>
    private sealed class TotpHost : IAsyncDisposable
    {
        public MovableClock Clock { get; } = new(new DateTimeOffset(2030, 1, 1, 9, 0, 0, TimeSpan.Zero));
        public WebApplicationFactory<Program> Host { get; }

        public TotpHost(ApiFixture api) => Host = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new TotpClock(Clock))));

        public string Code(string secret, int stepsFromNow = 0) => Totp.Code(Totp.FromBase32(secret), Totp.Step(Clock.Now) + stepsFromNow);

        public HttpClient Client(string? token = null)
        {
            var client = Host.CreateClient();
            if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed record Admin(HttpClient Client, Guid UserId, string Email, string Token);
    private sealed record Enrolled(Admin Admin, string Secret, string[] RecoveryCodes);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {r.RequestMessage?.Method} {r.RequestMessage?.RequestUri} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode status, string? code = null)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {r.RequestMessage?.RequestUri} {text}");
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
        if (code is not null) Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    /// <summary>A new admin signed in the usual way (password + emailed code), with a client on <paramref name="host"/>.</summary>
    private async Task<Admin> AdminAsync(TotpHost host, PlatformRole role = PlatformRole.Support)
    {
        var (_, userId, token) = await PlatformAuthTests.PanelAdminAsync(api, role);
        var email = await api.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.Email!).SingleAsync(Ct));
        return new Admin(host.Client(token), userId, email, token);
    }

    /// <summary>A new admin with an authenticator set up and confirmed (the confirming code's step is then used).</summary>
    private async Task<Enrolled> EnrolledAsync(TotpHost host, PlatformRole role = PlatformRole.Support)
    {
        var admin = await AdminAsync(host, role);
        var setup = await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct));
        var secret = setup.GetProperty("secret").GetString()!;
        var confirmed = await Json(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(secret) }, Ct));
        return new Enrolled(admin, secret, confirmed.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray());
    }

    private static async Task<(Guid ChallengeId, string Method)> LoginAsync(HttpClient client, string email)
    {
        var challenge = await Json(await client.PostAsJsonAsync("/api/platform/auth/login", new { email, password = Password }, Ct));
        return (challenge.GetProperty("challengeId").GetGuid(), challenge.GetProperty("method").GetString()!);
    }

    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, Guid challengeId, string code) =>
        client.PostAsJsonAsync("/api/platform/auth/verify", new { challengeId, code }, Ct);

    /// <summary>Signs in with an authenticator code (or recovery code): the session token.</summary>
    private static async Task<string> SignInAsync(TotpHost host, string email, string code)
    {
        var client = host.Client();
        var (challengeId, method) = await LoginAsync(client, email);
        Assert.Equal("authenticator", method);
        return (await Json(await VerifyAsync(client, challengeId, code))).GetProperty("accessToken").GetString()!;
    }

    private Task<int> AdminCodesSentAsync(string email) =>
        api.WithDbAsync(db => db.Notifications.CountAsync(n => n.TemplateKey == "admin.code" && n.Recipient == email, Ct));

    private Task<bool> AuditedAsync(string action, Guid userId) =>
        api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == action && a.EntityId == userId.ToString(), Ct));

    private Task SetRequiredAsync(bool on) => api.WithDbAsync(async db =>
    {
        var row = await db.PlatformSignInSettings.FirstOrDefaultAsync(Ct);
        if (row is null) db.PlatformSignInSettings.Add(new PlatformSignInSettings { RequireAuthenticator = on });
        else row.RequireAuthenticator = on;
        return await db.SaveChangesAsync(Ct);
    });

    // ---------- 1. Enrolment ----------

    [Fact]
    public async Task Enrolment_shows_a_qr_code_and_the_secret_and_switches_on_only_with_a_current_code()
    {
        await using var host = new TotpHost(api);
        var admin = await AdminAsync(host);

        var before = await Json(await admin.Client.GetAsync(Base, Ct));
        Assert.False(before.GetProperty("enabled").GetBoolean());

        var setup = await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct));
        var secret = setup.GetProperty("secret").GetString()!;
        Assert.Equal(Totp.SecretBytes, Totp.FromBase32(secret).Length);
        Assert.Equal(Totp.SetupUri("LinkSuite Admin", admin.Email, secret), setup.GetProperty("otpauthUri").GetString());
        // Drawn by the API itself (no outside QR service): an SVG image.
        Assert.StartsWith("<svg", setup.GetProperty("qrSvg").GetString()!.TrimStart().Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "").TrimStart());

        // Not on until confirmed: sign-in still emails a code.
        Assert.Equal("email", (await LoginAsync(host.Client(), admin.Email)).Method);

        var wrong = host.Code(secret) == "000000" ? "111111" : "000000";
        await ProblemAsync(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = wrong }, Ct), HttpStatusCode.BadRequest);
        Assert.False((await Json(await admin.Client.GetAsync(Base, Ct))).GetProperty("enabled").GetBoolean());

        var confirmed = await Json(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(secret) }, Ct));
        var codes = confirmed.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());

        var after = await Json(await admin.Client.GetAsync(Base, Ct));
        Assert.True(after.GetProperty("enabled").GetBoolean());
        Assert.Equal(10, after.GetProperty("recoveryCodesLeft").GetInt32());
        Assert.True(await AuditedAsync("admin.totp_enabled", admin.UserId));
        // Set up once: starting again needs turning it off first.
        await ProblemAsync(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct), HttpStatusCode.Conflict);
        Assert.Equal("authenticator", (await LoginAsync(host.Client(), admin.Email)).Method);
    }

    [Fact]
    public async Task Starting_set_up_again_before_confirming_replaces_the_secret()
    {
        await using var host = new TotpHost(api);
        var admin = await AdminAsync(host);
        var first = (await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct))).GetProperty("secret").GetString()!;
        var second = (await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct))).GetProperty("secret").GetString()!;
        Assert.NotEqual(first, second);
        await ProblemAsync(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(first) }, Ct), HttpStatusCode.BadRequest);
        await Json(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(second) }, Ct));
    }

    // ---------- 2. The secret at rest ----------

    [Fact]
    public async Task The_secret_is_stored_encrypted_and_never_returned_or_audited()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var userId = enrolled.Admin.UserId;

        var stored = await api.WithDbAsync(db => db.AdminAuthenticators.SingleAsync(a => a.UserId == userId, Ct));
        Assert.DoesNotContain(enrolled.Secret, stored.SecretProtected, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(enrolled.Secret, api.Services.GetRequiredService<ISecretProtector>().Unprotect(stored.SecretProtected));

        var status = await enrolled.Admin.Client.GetStringAsync(Base, Ct);
        Assert.DoesNotContain(enrolled.Secret, status, StringComparison.OrdinalIgnoreCase);
        var me = await enrolled.Admin.Client.GetStringAsync("/api/platform/me", Ct);
        Assert.DoesNotContain(enrolled.Secret, me, StringComparison.OrdinalIgnoreCase);

        var rows = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.EntityId == userId.ToString() || a.ActorId == userId)
            .Select(a => new { a.BeforeJson, a.AfterJson }).ToListAsync(Ct));
        var audit = rows.Select(a => $"{a.BeforeJson}{a.AfterJson}").ToList();
        Assert.NotEmpty(audit);
        Assert.All(audit, json => Assert.DoesNotContain(enrolled.Secret, json, StringComparison.OrdinalIgnoreCase));
        // The recovery codes are kept only as hashes.
        var hashes = await api.WithDbAsync(db => db.AdminRecoveryCodes.Where(c => c.UserId == userId).Select(c => c.CodeHash).ToListAsync(Ct));
        Assert.Equal(10, hashes.Count);
        Assert.All(enrolled.RecoveryCodes, code => Assert.DoesNotContain(hashes, h => h.Contains(code.Replace("-", ""), StringComparison.OrdinalIgnoreCase)));
    }

    // ---------- 4. Sign-in ----------

    [Fact]
    public async Task Sign_in_asks_for_the_authenticator_code_and_emails_nothing()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var email = enrolled.Admin.Email;
        var sentBefore = await AdminCodesSentAsync(email);
        host.Clock.Next();

        var client = host.Client();
        var (challengeId, method) = await LoginAsync(client, email);
        Assert.Equal("authenticator", method);
        Assert.Equal(sentBefore, await AdminCodesSentAsync(email));
        var auth = await Json(await VerifyAsync(client, challengeId, host.Code(enrolled.Secret)));
        var token = auth.GetProperty("accessToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await host.Client(token).GetAsync("/api/platform/health", Ct)).StatusCode);
        Assert.Equal("otp", new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Single(c => c.Type == "amr").Value);
        Assert.Equal(sentBefore, await AdminCodesSentAsync(email));
    }

    [Fact]
    public async Task A_code_works_once_and_one_step_either_side()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var email = enrolled.Admin.Email;
        host.Clock.Next();
        var code = host.Code(enrolled.Secret);
        await SignInAsync(host, email, code);

        // The same code again (a new challenge) is refused, and so is the step before it.
        var client = host.Client();
        var (again, _) = await LoginAsync(client, email);
        await ProblemAsync(await VerifyAsync(client, again, code), HttpStatusCode.BadRequest);
        var (earlier, _) = await LoginAsync(client, email);
        await ProblemAsync(await VerifyAsync(client, earlier, host.Code(enrolled.Secret, -1)), HttpStatusCode.BadRequest);

        // One step ahead (the phone's clock a little fast) works; two steps either side never do.
        var (ahead, _) = await LoginAsync(client, email);
        await ProblemAsync(await VerifyAsync(client, ahead, host.Code(enrolled.Secret, 2)), HttpStatusCode.BadRequest);
        var (ahead2, _) = await LoginAsync(client, email);
        await Json(await VerifyAsync(client, ahead2, host.Code(enrolled.Secret, 1)));

        // One step behind works when that step hasn't been used.
        host.Clock.Next();
        host.Clock.Next();
        host.Clock.Next();
        var (behind, _) = await LoginAsync(client, email);
        await ProblemAsync(await VerifyAsync(client, behind, host.Code(enrolled.Secret, -2)), HttpStatusCode.BadRequest);
        var (behind2, _) = await LoginAsync(client, email);
        await Json(await VerifyAsync(client, behind2, host.Code(enrolled.Secret, -1)));
    }

    [Fact]
    public async Task Five_wrong_authenticator_codes_burn_the_challenge()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        host.Clock.Next();
        var client = host.Client();
        var (challengeId, _) = await LoginAsync(client, enrolled.Admin.Email);
        var right = host.Code(enrolled.Secret);
        var wrong = right == "000000" ? "111111" : "000000";
        for (var i = 0; i < Saas.Infrastructure.Auth.AuthService.MaxCodeAttempts; i++) await ProblemAsync(await VerifyAsync(client, challengeId, wrong), HttpStatusCode.BadRequest);

        await ProblemAsync(await VerifyAsync(client, challengeId, right), HttpStatusCode.BadRequest);
        // A new challenge still works (the per-challenge limit, not the right code, stopped it).
        await SignInAsync(host, enrolled.Admin.Email, right);
    }

    [Fact]
    public async Task Wrong_authenticator_codes_count_toward_the_daily_cap_on_wrong_codes()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        host.Clock.Next();
        var right = host.Code(enrolled.Secret);
        var wrong = right == "000000" ? "111111" : "000000";
        var client = host.Client();
        for (var spent = 0; spent < Saas.Infrastructure.Auth.AuthService.FailedCodesPerDay;)
        {
            var (challengeId, _) = await LoginAsync(client, enrolled.Admin.Email);
            for (var i = 0; i < Saas.Infrastructure.Auth.AuthService.MaxCodeAttempts && spent < Saas.Infrastructure.Auth.AuthService.FailedCodesPerDay; i++, spent++)
                await ProblemAsync(await VerifyAsync(client, challengeId, wrong), HttpStatusCode.BadRequest);
        }
        var (last, _) = await LoginAsync(client, enrolled.Admin.Email);
        await ProblemAsync(await VerifyAsync(client, last, right), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Admins_without_an_authenticator_keep_the_emailed_code()
    {
        await using var host = new TotpHost(api);
        var admin = await AdminAsync(host);
        var sent = await AdminCodesSentAsync(admin.Email);
        var (_, method) = await LoginAsync(host.Client(), admin.Email);
        Assert.Equal("email", method);
        Assert.Equal(sent + 1, await AdminCodesSentAsync(admin.Email));
    }

    [Fact]
    public async Task An_emailed_challenge_is_refused_once_the_admin_has_an_authenticator()
    {
        await using var host = new TotpHost(api);
        var admin = await AdminAsync(host);
        var client = host.Client();
        var (challengeId, method) = await LoginAsync(client, admin.Email);
        Assert.Equal("email", method);
        var emailed = (await api.WithDbAsync(db => db.Notifications.Where(n => n.TemplateKey == "admin.code" && n.Recipient == admin.Email)
            .OrderByDescending(n => n.CreatedAt).FirstAsync(Ct))).Payload["code"];

        var secret = (await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct))).GetProperty("secret").GetString()!;
        await Json(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(secret) }, Ct));

        await ProblemAsync(await VerifyAsync(client, challengeId, emailed), HttpStatusCode.BadRequest);
    }

    // ---------- 3. Recovery codes ----------

    [Fact]
    public async Task A_recovery_code_signs_in_once_and_is_audited()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var code = enrolled.RecoveryCodes[3];

        var token = await SignInAsync(host, enrolled.Admin.Email, code.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.OK, (await host.Client(token).GetAsync("/api/platform/health", Ct)).StatusCode);
        Assert.True(await AuditedAsync("admin.totp_recovery_used", enrolled.Admin.UserId));

        var client = host.Client();
        var (again, _) = await LoginAsync(client, enrolled.Admin.Email);
        await ProblemAsync(await VerifyAsync(client, again, code), HttpStatusCode.BadRequest);
        Assert.Equal(9, (await Json(await host.Client(token).GetAsync(Base, Ct))).GetProperty("recoveryCodesLeft").GetInt32());
        // Another admin's recovery code is no use.
        var other = await EnrolledAsync(host);
        var (theirs, _) = await LoginAsync(client, enrolled.Admin.Email);
        await ProblemAsync(await VerifyAsync(client, theirs, other.RecoveryCodes[0]), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Regenerating_recovery_codes_needs_a_current_code_and_retires_the_old_ones()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var client = enrolled.Admin.Client;
        host.Clock.Next();

        await ProblemAsync(await client.PostAsJsonAsync($"{Base}/recovery-codes", new { code = "000000" == host.Code(enrolled.Secret) ? "111111" : "000000" }, Ct),
            HttpStatusCode.BadRequest);
        // A recovery code isn't enough to get new ones.
        await ProblemAsync(await client.PostAsJsonAsync($"{Base}/recovery-codes", new { code = enrolled.RecoveryCodes[0] }, Ct), HttpStatusCode.BadRequest);

        var fresh = (await Json(await client.PostAsJsonAsync($"{Base}/recovery-codes", new { code = host.Code(enrolled.Secret) }, Ct)))
            .GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, fresh.Length);
        Assert.Empty(fresh.Intersect(enrolled.RecoveryCodes));
        Assert.True(await AuditedAsync("admin.totp_recovery_regenerated", enrolled.Admin.UserId));

        var login = host.Client();
        var (old, _) = await LoginAsync(login, enrolled.Admin.Email);
        await ProblemAsync(await VerifyAsync(login, old, enrolled.RecoveryCodes[0]), HttpStatusCode.BadRequest);
        await SignInAsync(host, enrolled.Admin.Email, fresh[0]);
    }

    // ---------- 6. Turning it off and resets ----------

    [Fact]
    public async Task Turning_it_off_needs_a_current_code()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host);
        var client = enrolled.Admin.Client;
        host.Clock.Next();
        var right = host.Code(enrolled.Secret);

        await ProblemAsync(await client.PostAsJsonAsync($"{Base}/disable", new { code = right == "000000" ? "111111" : "000000" }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await client.PostAsJsonAsync($"{Base}/disable", new { }, Ct), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"{Base}/disable", new { code = right }, Ct)).StatusCode);

        Assert.False((await Json(await client.GetAsync(Base, Ct))).GetProperty("enabled").GetBoolean());
        Assert.False(await api.WithDbAsync(db => db.AdminAuthenticators.AnyAsync(a => a.UserId == enrolled.Admin.UserId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.AdminRecoveryCodes.AnyAsync(a => a.UserId == enrolled.Admin.UserId, Ct)));
        Assert.True(await AuditedAsync("admin.totp_disabled", enrolled.Admin.UserId));
        Assert.Equal("email", (await LoginAsync(host.Client(), enrolled.Admin.Email)).Method);
    }

    [Fact]
    public async Task A_super_admin_can_reset_another_admins_authenticator_and_the_admin_is_told()
    {
        await using var host = new TotpHost(api);
        var super = await AdminAsync(host, PlatformRole.SuperAdmin);
        var target = await EnrolledAsync(host);
        var adminRowId = await api.WithDbAsync(db => db.PlatformAdmins.Where(a => a.UserId == target.Admin.UserId).Select(a => a.Id).SingleAsync(Ct));

        var listed = (await Json(await super.Client.GetAsync("/api/platform/admins", Ct))).EnumerateArray()
            .Single(a => a.GetProperty("userId").GetGuid() == target.Admin.UserId);
        Assert.True(listed.GetProperty("authenticatorEnabled").GetBoolean());

        // Only a super admin may.
        var support = await AdminAsync(host);
        await ProblemAsync(await support.Client.PostAsJsonAsync($"/api/platform/admins/{adminRowId}/reset-authenticator", new { }, Ct), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.NoContent,
            (await super.Client.PostAsJsonAsync($"/api/platform/admins/{adminRowId}/reset-authenticator", new { }, Ct)).StatusCode);
        Assert.False(await api.WithDbAsync(db => db.AdminAuthenticators.AnyAsync(a => a.UserId == target.Admin.UserId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.AdminRecoveryCodes.AnyAsync(a => a.UserId == target.Admin.UserId, Ct)));
        var audit = await api.WithDbAsync(db => db.AuditLogs.SingleAsync(a => a.Action == "admin.totp_reset" && a.EntityId == target.Admin.UserId.ToString(), Ct));
        Assert.Equal(super.UserId, audit.ActorId);
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "admin.totp_reset" && n.Recipient == target.Admin.Email, Ct)));
        Assert.Equal("email", (await LoginAsync(host.Client(), target.Admin.Email)).Method);

        // Nothing to reset now; an unknown admin is a 404.
        await ProblemAsync(await super.Client.PostAsJsonAsync($"/api/platform/admins/{adminRowId}/reset-authenticator", new { }, Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await super.Client.PostAsJsonAsync($"/api/platform/admins/{Guid.NewGuid()}/reset-authenticator", new { }, Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_super_admin_cannot_reset_their_own_authenticator()
    {
        await using var host = new TotpHost(api);
        var super = await EnrolledAsync(host, PlatformRole.SuperAdmin);
        var ownRow = await api.WithDbAsync(db => db.PlatformAdmins.Where(a => a.UserId == super.Admin.UserId).Select(a => a.Id).SingleAsync(Ct));
        await ProblemAsync(await super.Admin.Client.PostAsJsonAsync($"/api/platform/admins/{ownRow}/reset-authenticator", new { }, Ct), HttpStatusCode.BadRequest);
        Assert.True(await api.WithDbAsync(db => db.AdminAuthenticators.AnyAsync(a => a.UserId == super.Admin.UserId && a.EnabledAt != null, Ct)));
    }

    // ---------- 5 and 7. Requiring it for every admin, without locking anyone out ----------

    [Fact]
    public async Task Requiring_an_authenticator_sends_admins_without_one_to_set_up_before_anything_else()
    {
        await using var host = new TotpHost(api);
        var super = await EnrolledAsync(host, PlatformRole.SuperAdmin);
        try
        {
            var settings = await Json(await super.Admin.Client.PutAsJsonAsync("/api/platform/settings/admin-sign-in", new { requireAuthenticator = true }, Ct));
            Assert.True(settings.GetProperty("requireAuthenticator").GetBoolean());
            Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "admin.require_totp" && a.ActorId == super.Admin.UserId, Ct)));

            // A Finance admin without one signs in with the emailed code as before...
            var admin = await AdminAsync(host, PlatformRole.Finance);
            // ...and the API refuses everything except setting one up (and seeing who they are).
            await ProblemAsync(await admin.Client.GetAsync("/api/platform/payments", Ct), HttpStatusCode.Forbidden, "authenticator_required");
            await ProblemAsync(await admin.Client.GetAsync("/api/platform/health", Ct), HttpStatusCode.Forbidden, "authenticator_required");
            await ProblemAsync(await admin.Client.GetAsync("/api/admin/payouts", Ct), HttpStatusCode.Forbidden, "authenticator_required");
            var me = await Json(await admin.Client.GetAsync("/api/platform/me", Ct));
            Assert.True(me.GetProperty("mustSetUpAuthenticator").GetBoolean());
            Assert.False(me.GetProperty("authenticatorEnabled").GetBoolean());
            Assert.True((await Json(await admin.Client.GetAsync(Base, Ct))).GetProperty("required").GetBoolean());

            var secret = (await Json(await admin.Client.PostAsJsonAsync($"{Base}/setup", new { }, Ct))).GetProperty("secret").GetString()!;
            await Json(await admin.Client.PostAsJsonAsync($"{Base}/confirm", new { code = host.Code(secret) }, Ct));

            Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/api/platform/payments", Ct)).StatusCode);
            Assert.False((await Json(await admin.Client.GetAsync("/api/platform/me", Ct))).GetProperty("mustSetUpAuthenticator").GetBoolean());

            // While it's required, turning your own off is refused (it would only send you back to set-up).
            host.Clock.Next();
            await ProblemAsync(await admin.Client.PostAsJsonAsync($"{Base}/disable", new { code = host.Code(secret) }, Ct), HttpStatusCode.Conflict);
        }
        finally
        {
            await SetRequiredAsync(false);
        }
    }

    [Fact]
    public async Task Only_a_super_admin_with_an_authenticator_can_require_it_for_everyone()
    {
        await using var host = new TotpHost(api);
        var super = await AdminAsync(host, PlatformRole.SuperAdmin);
        try
        {
            Assert.False((await Json(await super.Client.GetAsync("/api/platform/settings/admin-sign-in", Ct))).GetProperty("requireAuthenticator").GetBoolean());
            // Without one of their own, switching it on could leave no super admin who has one: refused.
            await ProblemAsync(await super.Client.PutAsJsonAsync("/api/platform/settings/admin-sign-in", new { requireAuthenticator = true }, Ct), HttpStatusCode.Conflict);
            Assert.False(await api.WithDbAsync(db => db.PlatformSignInSettings.AnyAsync(s => s.RequireAuthenticator, Ct)));

            var support = await AdminAsync(host);
            await ProblemAsync(await support.Client.PutAsJsonAsync("/api/platform/settings/admin-sign-in", new { requireAuthenticator = false }, Ct), HttpStatusCode.Forbidden);
        }
        finally
        {
            await SetRequiredAsync(false);
        }
    }

    [Fact]
    public async Task While_required_a_super_admin_without_one_can_reset_nobody()
    {
        // While the switch is on, a super admin can only reset someone else's when they have one themselves, so a reset never leaves the
        // console with no super admin who has one. Here the actor's own was removed on the server (the CLI) after they signed in.
        await using var host = new TotpHost(api);
        var actor = await EnrolledAsync(host, PlatformRole.SuperAdmin);
        var other = await EnrolledAsync(host, PlatformRole.SuperAdmin);
        var otherRow = await api.WithDbAsync(db => db.PlatformAdmins.Where(a => a.UserId == other.Admin.UserId).Select(a => a.Id).SingleAsync(Ct));
        try
        {
            await Json(await actor.Admin.Client.PutAsJsonAsync("/api/platform/settings/admin-sign-in", new { requireAuthenticator = true }, Ct));
            Assert.Equal(0, await AdminCli.RunAsync(api.Services, ["admin", "reset-totp", actor.Admin.Email], new StringWriter(), Ct));

            await ProblemAsync(await actor.Admin.Client.PostAsJsonAsync($"/api/platform/admins/{otherRow}/reset-authenticator", new { }, Ct),
                HttpStatusCode.Forbidden, "authenticator_required");
            await ProblemAsync(await actor.Admin.Client.PutAsJsonAsync("/api/platform/settings/admin-sign-in", new { requireAuthenticator = false }, Ct),
                HttpStatusCode.Forbidden, "authenticator_required");
            Assert.True(await api.WithDbAsync(db => db.AdminAuthenticators.AnyAsync(a => a.UserId == other.Admin.UserId && a.EnabledAt != null, Ct)));
            // The other super admin can still sign in with theirs.
            host.Clock.Next();
            await SignInAsync(host, other.Admin.Email, host.Code(other.Secret));
        }
        finally
        {
            await SetRequiredAsync(false);
        }
    }

    [Fact]
    public async Task The_server_command_resets_an_admins_authenticator_and_is_audited()
    {
        await using var host = new TotpHost(api);
        var enrolled = await EnrolledAsync(host, PlatformRole.SuperAdmin);
        var output = new StringWriter();

        Assert.Equal(0, await AdminCli.RunAsync(api.Services, ["admin", "reset-totp", enrolled.Admin.Email.ToUpperInvariant()], output, Ct));
        Assert.Contains(enrolled.Admin.Email, output.ToString());
        Assert.False(await api.WithDbAsync(db => db.AdminAuthenticators.AnyAsync(a => a.UserId == enrolled.Admin.UserId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.AdminRecoveryCodes.AnyAsync(a => a.UserId == enrolled.Admin.UserId, Ct)));
        Assert.True(await AuditedAsync("admin.totp_reset_cli", enrolled.Admin.UserId));
        Assert.Equal("email", (await LoginAsync(host.Client(), enrolled.Admin.Email)).Method);

        Assert.Equal(1, await AdminCli.RunAsync(api.Services, ["admin", "reset-totp", $"nobody-{Guid.NewGuid():N}@example.com"], new StringWriter(), Ct));
        Assert.Equal(2, await AdminCli.RunAsync(api.Services, ["admin", "reset-totp"], new StringWriter(), Ct));
        // Running it again for someone without one says so and succeeds (nothing to do).
        Assert.Equal(0, await AdminCli.RunAsync(api.Services, ["admin", "reset-totp", enrolled.Admin.Email], new StringWriter(), Ct));
    }
}
