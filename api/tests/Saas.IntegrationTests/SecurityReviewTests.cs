using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Security pass (files branch): smaller findings outside file storage.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecurityReviewTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    [Fact]
    public async Task Platform_overview_shows_money_to_finance_and_super_admins_only()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        foreach (var client in new[] { finance, super })
        {
            var overview = await Json(await client.GetAsync("/api/platform/overview", Ct));
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("mrrMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("fees").GetProperty("totalMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("queues").GetProperty("payoutsMinor").ValueKind);
            var courses = await Json(await client.GetAsync("/api/admin/overview", Ct));
            Assert.Equal(JsonValueKind.Number, courses.GetProperty("salesThisMonthMinor").ValueKind);
        }

        foreach (var role in new[] { PlatformRole.Support, PlatformRole.Moderator })
        {
            var (client, _, _) = await PlatformAuthTests.PanelAdminAsync(api, role);
            var overview = await Json(await client.GetAsync("/api/platform/overview", Ct));
            Assert.True(overview.GetProperty("products").GetArrayLength() > 0);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("mrrMinor").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("mrrByCurrency").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("fees").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("queues").GetProperty("payoutsMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("queues").GetProperty("payouts").ValueKind);
            var courses = await Json(await client.GetAsync("/api/admin/overview", Ct));
            Assert.Equal(JsonValueKind.Null, courses.GetProperty("salesThisMonthMinor").ValueKind);
            Assert.Equal(JsonValueKind.Null, courses.GetProperty("platformFeesThisMonthMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, courses.GetProperty("courses").ValueKind);
        }
    }

    [Fact]
    public async Task Search_text_is_matched_literally_not_as_a_like_pattern()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync($"Like School {Guid.NewGuid().ToString("N")[..6]}");
        await Json(await school.Owner.PostAsJsonAsync("/api/school/library/books", new { title = "Things Fall Apart", copies = 1 }, Ct));
        await Json(await school.Owner.PostAsJsonAsync("/api/school/library/books", new { title = "100% Jollof", copies = 1 }, Ct));
        int Count(JsonElement e) => e.GetArrayLength();
        // "%" finds only the title that really contains a percent sign (as a wildcard it listed every book).
        Assert.Equal(1, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=%25", Ct))));
        Assert.Equal(0, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=_", Ct))));
        Assert.Equal(0, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=Things_Fall", Ct))));
        Assert.Equal(1, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=100%25", Ct))));
        Assert.Equal(1, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=fall", Ct))));
        Assert.Empty((await Json(await school.Owner.GetAsync("/api/school/library/borrowers?q=%25%25", Ct))).EnumerateArray());
    }

    [Fact]
    public async Task Invoice_csv_export_neutralises_formula_cells()
    {
        var (owner, _) = await api.SignupInvoicesAsync("CsvSec");
        var client = await Json(await owner.PostAsJsonAsync("/api/clients", new { name = "Csv client" }, Ct));
        // The API trims names, but imported or older rows can start with a tab: the old guard only knew = + - @.
        var clientId = client.GetProperty("id").GetGuid();
        await api.WithDbAsync(db => db.Clients.IgnoreQueryFilters().Where(c => c.Id == clientId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "\t=HYPERLINK(\"http://x\")"), Ct));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await Json(await owner.PostAsJsonAsync("/api/invoices", new Saas.Application.Invoices.SaveInvoiceRequest
        {
            ClientId = client.GetProperty("id").GetGuid(), IssueDate = today, DueDate = today.AddDays(7), Currency = "NGN",
            Items = [new Saas.Application.Invoices.LineRequest(null, "Work", 1, 10_000, 0, null)],
        }, Ct));
        var csv = await (await owner.GetAsync("/api/invoices/export.csv", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"'\t=HYPERLINK", csv);
    }

    [Fact]
    public async Task Api_docs_are_not_published_outside_development()
    {
        var client = api.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/docs", Ct)).StatusCode);
        var root = await client.GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Equal("LinkSuite API", (await root.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("service").GetString());

        using var development = api.WithWebHostBuilder(b => { b.UseEnvironment("Development"); b.UseSetting("Database:MigrateOnStartup", "false"); });
        var dev = development.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await dev.GetAsync("/openapi/v1.json", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await dev.GetAsync("/", Ct)).StatusCode);
    }

    [Fact]
    public void The_request_log_records_the_route_pattern_not_the_token_in_the_path()
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Path = "/api/public/invoices/secret-token-123";
        Assert.Equal("/api/public/invoices/secret-token-123", Saas.Api.Infrastructure.RequestLogPaths.For(http)); // no route matched
        Microsoft.AspNetCore.Http.EndpointHttpContextExtensions.SetEndpoint(http, new Microsoft.AspNetCore.Routing.RouteEndpoint(_ => Task.CompletedTask,
            Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse("/api/public/invoices/{token}"), 0, null, null));
        Assert.Equal("/api/public/invoices/{token}", Saas.Api.Infrastructure.RequestLogPaths.For(http));

        var options = new Serilog.AspNetCore.RequestLoggingOptions();
        Saas.Api.Infrastructure.RequestLogPaths.Configure(options);
        var properties = options.GetMessageTemplateProperties(http, "/api/public/invoices/secret-token-123", 12.5, 200).ToList();
        Assert.DoesNotContain(properties, p => p.Value.ToString().Contains("secret-token-123"));
        Assert.Contains(properties, p => p.Name == "RequestPath" && p.Value.ToString().Contains("{token}"));
    }

    [Fact]
    public void Production_refuses_to_start_without_a_real_email_sender_or_with_sms_only_logged()
    {
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Production(params (string Key, string Value)[] settings) =>
            api.WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("Database:MigrateOnStartup", "false");
                foreach (var (key, value) in settings) b.UseSetting(key, value);
            });

        using (var noEmail = Production())
            Assert.Contains("No email provider is configured in Production", Assert.ThrowsAny<Exception>(() => noEmail.Server).ToString());
        using (var loggedSms = Production(("Email:SmtpHost", "smtp.invalid"), ("Sms:Enabled", "true"), ("Sms:Provider", "Log")))
            Assert.Contains("texts would only be written to the log", Assert.ThrowsAny<Exception>(() => loggedSms.Server).ToString());
        using (var configured = Production(("Email:SmtpHost", "smtp.invalid")))
        {
            _ = configured.Server;
            using var scope = configured.Services.CreateScope();
            Assert.IsNotType<Saas.Infrastructure.Notifications.LogEmailSender>(scope.ServiceProvider.GetRequiredService<Saas.Infrastructure.Notifications.IEmailSender>());
        }
    }

    [Fact]
    public async Task Log_senders_never_write_message_bodies_outside_development()
    {
        var logger = new ListLogger();
        var testing = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Testing" };
        await new Saas.Infrastructure.Notifications.LogEmailSender(new Microsoft.Extensions.Logging.Logger<Saas.Infrastructure.Notifications.LogEmailSender>(logger), testing)
            .SendAsync(new("a@example.com", "Your code", "<p>code 482913</p>", "code 482913"), Ct);
        await new Saas.Infrastructure.Notifications.LogSmsSender(new Microsoft.Extensions.Logging.Logger<Saas.Infrastructure.Notifications.LogSmsSender>(logger), testing)
            .SendAsync("+2348031234567", "Your LinkSuite code is 771204", Ct);
        Assert.Equal(2, logger.Lines.Count);
        Assert.DoesNotContain(logger.Lines, l => l.Contains("482913") || l.Contains("771204"));

        var development = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Development" };
        await new Saas.Infrastructure.Notifications.LogSmsSender(new Microsoft.Extensions.Logging.Logger<Saas.Infrastructure.Notifications.LogSmsSender>(logger), development)
            .SendAsync("+2348031234567", "Your LinkSuite code is 771204", Ct);
        Assert.Contains(logger.Lines, l => l.Contains("771204")); // development still shows codes in the console
    }

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILoggerFactory, Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Lines { get; } = [];
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    [Fact]
    public async Task A_request_that_reaches_another_tenants_data_is_refused_not_a_server_error()
    {
        var courses = new CourseFlowTests(api);
        var (tutorA, _) = await courses.TutorAsync("TenantA");
        var (tutorB, _) = await courses.TutorAsync("TenantB");
        var course = await courses.CreateCourseAsync(tutorA, "Tenant A's course", 0, isFree: true);
        // Tutor B's session is scoped to business B; the learner route looks the course up across businesses and would switch to A.
        var response = await tutorB.GetAsync($"/api/learn/courses/{course}", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
