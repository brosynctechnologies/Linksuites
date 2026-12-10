using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Security pass (sec-auth): sign-up never accepts a password as proof for an existing account, every password check counts failures,
/// one-time codes are counted and spent atomically, and sign-in answers don't reveal which emails have accounts.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SecAuthTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Password = "kestrel-meadow-42";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {r.RequestMessage?.Method} {r.RequestMessage?.RequestUri} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode status, string? detail = null, string? code = null)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {r.RequestMessage?.RequestUri} {text}");
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
        if (detail is not null) Assert.Equal(detail, problem.GetProperty("detail").GetString());
        if (code is not null) Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    private static string NewEmail(string what) => $"{what}-{Guid.NewGuid():N}@example.com";

    private static object Business(string email, string password, string product = "invoices") =>
        new { fullName = "Sec Owner", email, password, country = "NG", product, businessName = $"Sec Biz {Guid.NewGuid():N}"[..20] };

    private Task<int> SentAsync(string email, string template) =>
        api.WithDbAsync(db => db.Notifications.CountAsync(n => n.TemplateKey == template && n.Recipient == email, Ct));

    private Task<int> TenantsOwnedAsync(string email, string product) => api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
        .CountAsync(m => m.Tenant!.Product == product && db.Users.Any(u => u.Id == m.UserId && u.Email == email), Ct));

    private Task<int> FailedCountAsync(string email) =>
        api.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.AccessFailedCount).FirstAsync(Ct));

    private static HttpClient Bearer(HttpClient client, JsonElement auth)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    // ---------- 1. Sign-up never takes a password as proof for an existing account ----------

    /// <summary>
    /// A confirmed account's address signed up again (another product) is answered exactly like a new sign-up, whether the password is right
    /// or wrong: no session, no business added, no failure counted. The account is emailed a notice instead (no code).
    /// </summary>
    [Fact]
    public async Task Signup_on_a_confirmed_address_never_signs_in_and_answers_like_a_new_signup()
    {
        var email = NewEmail("sec-existing");
        await Json(await api.SignUpAsync(api.CreateClient(), "/api/auth/signup", Business(email, Password), Ct));
        var codesBefore = await SentAsync(email, "otp");

        var fresh = await (await api.CreateClient().PostAsJsonAsync("/api/auth/signup", Business(NewEmail("sec-fresh"), Password, "bookings"), Ct)).Content.ReadAsStringAsync(Ct);
        foreach (var password in new[] { Password, "wrong-password-1" })
        {
            var response = await api.CreateClient().PostAsJsonAsync("/api/auth/signup", Business(email, password, "bookings"), Ct);
            var answer = await Json(response);
            Assert.True(answer.GetProperty("confirmationRequired").GetBoolean());
            Assert.Equal(email, answer.GetProperty("email").GetString());
            Assert.False(answer.TryGetProperty("accessToken", out _));
            // Same shape as a fresh sign-up's answer.
            Assert.Equal(JsonSerializer.Deserialize<JsonElement>(fresh).EnumerateObject().Select(p => p.Name).Order(),
                answer.EnumerateObject().Select(p => p.Name).Order());
        }
        Assert.Equal(0, await TenantsOwnedAsync(email, "bookings"));
        Assert.Equal(codesBefore, await SentAsync(email, "otp"));
        Assert.Equal(2, await SentAsync(email, "account.exists"));
        Assert.Equal(0, await FailedCountAsync(email));
        var notice = await api.WithDbAsync(db => db.Notifications.Where(n => n.TemplateKey == "account.exists" && n.Recipient == email).FirstAsync(Ct));
        Assert.Equal("bookings", notice.Payload["product"]);

        // The same product again says nothing different either.
        await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/signup", Business(email, Password), Ct));
        Assert.Equal(1, await TenantsOwnedAsync(email, "invoices"));
    }

    /// <summary>A customer sign-up on a confirmed address answers "check your email" too (not "you already have an account"), and the account gets the notice.</summary>
    [Fact]
    public async Task Customer_signup_on_a_confirmed_address_answers_like_a_new_signup()
    {
        var email = NewEmail("sec-existing-customer");
        await Json(await api.SignUpAsync(api.CreateClient(), "/api/auth/parent/signup", new { fullName = "Sec Parent", email, password = Password }, Ct));
        var answer = await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/patient/signup", new { fullName = "Sec Parent", email, password = "anything-else-1" }, Ct));
        Assert.True(answer.GetProperty("confirmationRequired").GetBoolean());
        Assert.Equal(1, await SentAsync(email, "account.exists"));
    }

    /// <summary>A wrong current password on the parent's email change and on a password change counts toward the lockout, like a wrong sign-in.</summary>
    [Fact]
    public async Task Email_change_and_password_change_count_wrong_passwords()
    {
        var email = NewEmail("sec-email-change");
        var parent = Bearer(api.CreateClient(), await Json(await api.SignUpAsync(api.CreateClient(), "/api/auth/parent/signup", new { fullName = "Sec Parent", email, password = Password }, Ct)));
        await ProblemAsync(await parent.PostAsJsonAsync("/api/parent/profile/email", new { email = NewEmail("sec-new"), currentPassword = "not-my-password" }, Ct),
            HttpStatusCode.BadRequest);
        Assert.Equal(1, await FailedCountAsync(email));
        await ProblemAsync(await parent.PostAsJsonAsync("/api/auth/password/change", new { currentPassword = "not-my-password", newPassword = "another-good-one-9" }, Ct),
            HttpStatusCode.BadRequest);
        Assert.Equal(2, await FailedCountAsync(email));
        for (var i = 0; i < 3; i++)
            await parent.PostAsJsonAsync("/api/auth/password/change", new { currentPassword = "not-my-password", newPassword = "another-good-one-9" }, Ct);
        // Locked: even the right password is refused for now.
        await ProblemAsync(await parent.PostAsJsonAsync("/api/parent/profile/email", new { email = NewEmail("sec-new"), currentPassword = Password }, Ct),
            HttpStatusCode.BadRequest);
        await ProblemAsync(await parent.PostAsJsonAsync("/api/auth/password/change", new { currentPassword = Password, newPassword = "another-good-one-9" }, Ct),
            HttpStatusCode.BadRequest);
    }

    // ---------- 3. One-time codes: attempts counted and codes spent atomically, and a daily cap ----------

    private async Task<string> ConfirmedOwnerAsync(string what)
    {
        var email = NewEmail(what);
        await Json(await api.SignUpAsync(api.CreateClient(), "/api/auth/signup", Business(email, Password), Ct));
        return email;
    }

    private async Task<string> RequestCodeAsync(string email)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsJsonAsync("/api/auth/otp/request", new { email }, Ct)).StatusCode);
        return await api.LatestCodeAsync(email);
    }

    private static string Wrong(string code, int i) => ((int.Parse(code) + 1 + i) % 1_000_000).ToString("D6");

    /// <summary>Twenty wrong guesses sent at once use up the code's five tries: none is lost to a shared read, so the right code is refused after.</summary>
    [Fact]
    public async Task Parallel_wrong_guesses_each_count()
    {
        var email = await ConfirmedOwnerAsync("sec-race-guess");
        var code = await RequestCodeAsync(email);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code = Wrong(code, i), product = "invoices" }, Ct)));
        Assert.Equal(5, await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Target == email).OrderByDescending(o => o.CreatedAt).Select(o => o.Attempts).FirstAsync(Ct)));
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code, product = "invoices" }, Ct), HttpStatusCode.BadRequest);
    }

    /// <summary>The right code sent ten times at once signs in once.</summary>
    [Fact]
    public async Task One_code_signs_in_once_even_in_parallel()
    {
        var email = await ConfirmedOwnerAsync("sec-race-spend");
        var code = await RequestCodeAsync(email);
        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code, product = "invoices" }, Ct)));
        Assert.Equal(1, answers.Count(a => a.IsSuccessStatusCode));
        // The others are refused cleanly as a spent code (no server error from two requests going on with one code).
        Assert.All(answers.Where(a => !a.IsSuccessStatusCode), a => Assert.Equal(HttpStatusCode.BadRequest, a.StatusCode));
    }

    /// <summary>The admin console's code: guesses at once each count, and the code is spent once.</summary>
    [Fact]
    public async Task Admin_console_code_is_counted_and_spent_atomically()
    {
        var (_, userId) = await PlatformRoleTests.AdminWithRoleAsync(api, PlatformRole.Support);
        var email = await api.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.Email!).SingleAsync(Ct));
        async Task<(Guid Challenge, string Code)> ChallengeAsync()
        {
            var challenge = await Json(await api.CreateClient().PostAsJsonAsync("/api/platform/auth/login", new { email, password = "password123" }, Ct));
            var code = (await api.WithDbAsync(db => db.Notifications.Where(n => n.TemplateKey == "admin.code" && n.Recipient == email)
                .OrderByDescending(n => n.CreatedAt).FirstAsync(Ct))).Payload["code"];
            return (challenge.GetProperty("challengeId").GetGuid(), code);
        }

        var (first, firstCode) = await ChallengeAsync();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            api.CreateClient().PostAsJsonAsync("/api/platform/auth/verify", new { challengeId = first, code = Wrong(firstCode, i) }, Ct)));
        Assert.Equal(5, await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Id == first).Select(o => o.Attempts).FirstAsync(Ct)));
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/platform/auth/verify", new { challengeId = first, code = firstCode }, Ct),
            HttpStatusCode.BadRequest);

        var (second, secondCode) = await ChallengeAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            api.CreateClient().PostAsJsonAsync("/api/platform/auth/verify", new { challengeId = second, code = secondCode }, Ct)));
        Assert.Equal(1, answers.Count(a => a.IsSuccessStatusCode));
        Assert.All(answers.Where(a => !a.IsSuccessStatusCode), a => Assert.Equal(HttpStatusCode.BadRequest, a.StatusCode));
    }

    /// <summary>
    /// Twenty wrong codes in a day (across codes) stop code sign-in for that account until the day is over: a new code, even the right one,
    /// is refused. Password sign-in still works.
    /// </summary>
    [Fact]
    public async Task Twenty_wrong_codes_a_day_stop_code_sign_in()
    {
        var email = await ConfirmedOwnerAsync("sec-daily-cap");
        for (var round = 0; round < 4; round++)
        {
            // Three codes may go out per 10 minutes: the earlier ones are moved back so the next can be sent.
            await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Target == email)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, o => o.CreatedAt.AddMinutes(-11)), Ct));
            var code = await RequestCodeAsync(email);
            for (var i = 0; i < 5; i++)
                await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code = Wrong(code, i), product = "invoices" }, Ct),
                    HttpStatusCode.BadRequest);
        }
        await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Target == email)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, o => o.CreatedAt.AddMinutes(-11)), Ct));
        var fresh = await RequestCodeAsync(email);
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code = fresh, product = "invoices" }, Ct),
            HttpStatusCode.BadRequest);
        await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password = Password, product = "invoices" }, Ct));

        // A day later the count starts again.
        await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Target == email)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, o => o.CreatedAt.AddDays(-1)), Ct));
        await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code = await RequestCodeAsync(email), product = "invoices" }, Ct));
    }

    // ---------- 4. Refresh rotation, the console's failure count, keyed code hashes ----------

    /// <summary>One refresh token sent five times at once is rotated once: one new session, the rest refused (and treated as reuse).</summary>
    [Fact]
    public async Task Refresh_token_rotates_once_under_parallel_use()
    {
        var email = NewEmail("sec-refresh");
        var session = await Json(await api.SignUpAsync(api.CreateClient(), "/api/auth/signup", Business(email, Password), Ct));
        var refreshToken = session.GetProperty("refreshToken").GetString();
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            api.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken }, Ct)));
        Assert.Equal(1, answers.Count(a => a.IsSuccessStatusCode));
        Assert.All(answers.Where(a => !a.IsSuccessStatusCode), a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode));
    }

    /// <summary>Ten wrong console passwords at once all count: the console locks, and then even the right password is refused.</summary>
    [Fact]
    public async Task Console_failures_sent_at_once_all_count()
    {
        var (_, userId) = await PlatformRoleTests.AdminWithRoleAsync(api, PlatformRole.Moderator);
        var email = await api.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.Email!).SingleAsync(Ct));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            api.CreateClient().PostAsJsonAsync("/api/platform/auth/login", new { email, password = $"wrong-console-{i}" }, Ct)));
        Assert.NotNull(await api.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.ConsoleLockoutEnd).SingleAsync(Ct)));
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/platform/auth/login", new { email, password = "password123" }, Ct),
            HttpStatusCode.BadRequest);
    }

    /// <summary>One-time codes are stored as keyed hashes (HMAC with the server's secret), not a plain SHA-256 a database reader could brute-force.</summary>
    [Fact]
    public async Task Codes_are_stored_as_keyed_hashes()
    {
        var email = await ConfirmedOwnerAsync("sec-keyed");
        var code = await RequestCodeAsync(email);
        var stored = await api.WithDbAsync(db => db.OtpCodes.Where(o => o.Target == email).OrderByDescending(o => o.CreatedAt).Select(o => o.CodeHash).FirstAsync(Ct));
        Assert.NotEqual(Saas.Application.Common.Codes.Sha256($"{email}:{code}"), stored);
        // And the code still signs in.
        await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/otp/verify", new { email, code, product = "invoices" }, Ct));
    }

    // ---------- 6. Sign-in answers don't reveal which emails have accounts ----------

    private const string Generic = "Email or password is incorrect.";

    /// <summary>
    /// An unknown email, a wrong password and a locked account (even with the right password) all get the same answer, on the business and
    /// the customer sign-in.
    /// </summary>
    [Theory]
    [InlineData("/api/auth/login")]
    [InlineData("/api/auth/parent/login")]
    public async Task Unknown_wrong_and_locked_look_the_same(string path)
    {
        var email = await ConfirmedOwnerAsync("sec-enum");
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync(path, new { email = NewEmail("sec-nobody"), password = Password }, Ct), HttpStatusCode.BadRequest, Generic);
        for (var i = 0; i < 5; i++)
            await ProblemAsync(await api.CreateClient().PostAsJsonAsync(path, new { email, password = $"wrong-pass-{i}x" }, Ct), HttpStatusCode.BadRequest, Generic);
        // Locked now: the right password gets the same answer as a wrong one.
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync(path, new { email, password = Password }, Ct), HttpStatusCode.BadRequest, Generic);
    }

    /// <summary>An unfinished sign-up says "confirm your email first" only to someone who typed the sign-up's password; anyone else gets the generic answer.</summary>
    [Fact]
    public async Task Email_unconfirmed_is_told_only_after_the_right_password()
    {
        var email = NewEmail("sec-unconfirmed");
        await Json(await api.CreateClient().PostAsJsonAsync("/api/auth/signup", Business(email, Password), Ct));
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password = "someone-guessing-1" }, Ct),
            HttpStatusCode.BadRequest, Generic);
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/patient/login", new { email, password = "someone-guessing-1" }, Ct),
            HttpStatusCode.BadRequest, Generic);
        await ProblemAsync(await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password = Password }, Ct),
            HttpStatusCode.Forbidden, code: "email_unconfirmed");
    }

    /// <summary>A code request and a forgotten-password request answer at once and the same way for any address; the email still goes to a real account.</summary>
    [Fact]
    public async Task Code_and_reset_requests_are_handled_off_the_request()
    {
        var email = await ConfirmedOwnerAsync("sec-queue");
        foreach (var who in new[] { email, NewEmail("sec-nobody") })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsJsonAsync("/api/auth/otp/request", new { email = who }, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsJsonAsync("/api/auth/password/forgot", new { email = who }, Ct)).StatusCode);
        }
        await api.DrainAccountEmailsAsync();
        Assert.Equal(1, await SentAsync(email, "password.reset"));
        Assert.True(await SentAsync(email, "otp") >= 2); // the sign-up's code and this one
    }
}
