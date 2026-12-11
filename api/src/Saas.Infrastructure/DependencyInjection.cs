using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;
using Microsoft.AspNetCore.DataProtection;
using Saas.Application.Invoices;
using Saas.Infrastructure.Auth;
using Saas.Infrastructure.Invoices;
using Saas.Infrastructure.Notifications;
using Saas.Infrastructure.Payments;
using Saas.Infrastructure.Persistence;
using Saas.Infrastructure.Storage;

namespace Saas.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        // Least privilege: requests run as the limited role when DB_APP_PASSWORD is set; migrations use ConnectionStrings:Migrations.
        var connections = DatabaseConnections.Resolve(config);
        services.AddSingleton(connections);
        var connectionString = connections.App;
        services.AddDbContext<AppDbContext>(o => o
            .UseNpgsql(connectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery).UseNetTopologySuite())
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());

        services.AddSingleton(new AppUrls(
            config["App:WebBaseUrl"] ?? "http://localhost:3700",
            config["App:ApiBaseUrl"] ?? "http://localhost:5080",
            config.GetSection("App:ProductWebUrls").Get<Dictionary<string, string>>()));

        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10; // security pass: new passwords only; existing ones keep working
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddPasswordValidator<Auth.CommonPasswordValidator>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();
        // Password reset links work for 10 minutes, once (the security stamp changes on reset). Only reset uses this provider.
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromMinutes(10));

        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.AddScoped<AuthService>();
        services.AddScoped<PlatformAuthService>();
        services.AddScoped<AdminAuthenticatorService>();
        services.AddScoped<PlatformSignInSettingsService>();
        services.AddSingleton(sp => new Saas.Application.Platform.TotpClock(sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<PasswordService>();
        services.AddScoped<ParentProfileService>();
        // Demo data (demo seed / demo remove, the admin console's Demo data page): one IDemoSeeder per product.
        services.AddScoped<Saas.Infrastructure.Demo.DemoDataService>();
        // Security pass: the daily clean-up of sign-ups nobody confirmed (and the empty businesses they made).
        services.AddScoped<Auth.AbandonedSignupJobs>();
        if (config.GetValue("Jobs:SignupsEnabled", true))
            services.AddHostedService<Auth.AbandonedSignupJobsHostedService>();
        // Every seeder in this assembly (one file per product), found by type so adding a product's seeder needs no line here.
        foreach (var seeder in typeof(Saas.Infrastructure.Demo.IDemoSeeder).Assembly.GetTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(Saas.Infrastructure.Demo.IDemoSeeder).IsAssignableFrom(t))
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
            services.AddScoped(typeof(Saas.Infrastructure.Demo.IDemoSeeder), seeder);
        services.AddScoped<ViewAsService>();
        services.AddScoped<AccountActivityService>();

        services.Configure<EmailOptions>(config.GetSection(EmailOptions.Section));
        if (!string.IsNullOrWhiteSpace(config[$"{EmailOptions.Section}:SmtpHost"]))
            services.AddScoped<IEmailSender, SmtpEmailSender>();
        else if (!string.IsNullOrWhiteSpace(config[$"{EmailOptions.Section}:BrevoApiKey"]))
            services.AddHttpClient<IEmailSender, BrevoEmailSender>();
        else
            services.AddScoped<IEmailSender, LogEmailSender>(); // Development and tests only: Production refuses to start with it
        // Production with no real email sender (or SMS on but only logged) refuses to start.
        services.AddHostedService<ProductionSendersCheck>();
        if (config.GetValue("Notifications:DispatcherEnabled", true))
            services.AddHostedService<NotificationDispatcher>();

        // Wave 4 (PWA): Web Push. Off (nothing queued, no dispatcher) until both VAPID keys are set.
        var webPush = config.GetSection(WebPushOptions.Section).Get<WebPushOptions>() ?? new WebPushOptions();
        webPush.Validate();
        services.AddSingleton(webPush.Enabled ? new PushSettings(true, webPush.PublicKey!.Trim()) : PushSettings.Disabled);
        if (webPush.Enabled)
        {
            services.AddSingleton(webPush);
            services.AddHttpClient<IWebPushSender, WebPushSender>();
            if (webPush.DispatcherEnabled) services.AddHostedService<PushDispatcher>();
        }

        // Wave 4 (paid SMS): Termii in production, the log in development. Off (nothing queued, no delivery job) until Sms:Enabled.
        var sms = config.GetSection(Saas.Application.Sms.SmsOptions.Section).Get<Saas.Application.Sms.SmsOptions>() ?? new();
        sms.Validate();
        services.AddSingleton(sms);
        if (string.Equals(sms.Provider, Saas.Application.Sms.SmsOptions.Termii, StringComparison.OrdinalIgnoreCase))
            services.AddHttpClient<Saas.Application.Sms.ISmsSender, TermiiSmsSender>(c => c.Timeout = TimeSpan.FromSeconds(20));
        else
            services.AddScoped<Saas.Application.Sms.ISmsSender, LogSmsSender>();
        if (sms.Enabled && config.GetValue("Jobs:SmsEnabled", true))
            services.AddHostedService<SmsDeliveryHostedService>();
        // Wave 4 (telemedicine): Daily's REST API. Off (no video booking or joining) until Daily:Enabled, with Daily:ApiKey and Daily:Domain.
        var daily = config.GetSection(Saas.Application.Care.DailyOptions.Section).Get<Saas.Application.Care.DailyOptions>() ?? new();
        daily.Validate();
        services.AddSingleton(daily);
        services.AddHttpClient<Saas.Application.Care.IDailyClient, Saas.Infrastructure.Care.DailyClient>(c => c.Timeout = TimeSpan.FromSeconds(15));

        // "SMS me the code" requests are looked up and texted off the request path (a constant-time answer).
        services.AddSingleton<SmsCodeQueue>();
        services.AddHostedService(sp => sp.GetRequiredService<SmsCodeQueue>());
        // Security pass: "email me a code" and "forgot password" too, so their answer never shows whether an account exists.
        services.AddSingleton<AccountEmailQueue>();
        services.AddHostedService(sp => sp.GetRequiredService<AccountEmailQueue>());

        services.Configure<StorageOptions>(config.GetSection(StorageOptions.Section));
        if (string.Equals(config[$"{StorageOptions.Section}:Provider"], "R2", StringComparison.OrdinalIgnoreCase))
        {
            // Checked at startup: a missing private bucket would put ID documents and patients' results in the public one.
            (config.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions()).ValidateR2();
            services.AddSingleton<IFileStorage, R2FileStorage>();
        }
        else
            services.AddSingleton<IFileStorage>(sp => new LocalFileStorage(
                sp.GetRequiredService<IOptions<StorageOptions>>(), sp.GetRequiredService<AppUrls>(), contentRoot));

        services.Configure<PaystackOptions>(config.GetSection(PaystackOptions.Section));
        // A hung Paystack call gives up after 20 seconds (the default is 100) and reads as "Paystack didn't answer".
        services.AddHttpClient<PaystackClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton(sp => new Saas.Application.Billing.MerchantKeyRules(sp.GetRequiredService<IOptions<PaystackOptions>>().Value.AllowLocalFixtureKeys));
        services.AddScoped<IMerchantPayments>(sp => sp.GetRequiredService<PaystackClient>());
        services.AddScoped<PaystackGateway>();

        // Platform payments (plans, course sales, stays, boosts): Paystack or OPay, chosen in Payment settings (else Billing:PlanProvider)
        // for new checkouts; each payment is verified, re-checked and refunded with the provider that took it (PlanGateways, SalesGateways).
        services.Configure<OpayOptions>(config.GetSection(OpayOptions.Section));
        services.AddHttpClient<OpayClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<OpayGateway>();
        services.AddScoped<IPlanPaymentGateway>(sp => sp.GetRequiredService<PaystackGateway>());
        services.AddScoped<IPlanPaymentGateway>(sp => sp.GetRequiredService<OpayGateway>());
        var billing = config.GetSection(BillingOptions.Section).Get<BillingOptions>() ?? new BillingOptions();
        var planProvider = string.IsNullOrWhiteSpace(billing.PlanProvider) ? BillingOptions.Paystack : billing.PlanProvider.Trim().ToLowerInvariant();
        if (planProvider is not (BillingOptions.Paystack or BillingOptions.Opay))
            throw new InvalidOperationException(
                $"Billing:PlanProvider (BILLING_PROVIDER) is \"{billing.PlanProvider}\". Set it to \"{BillingOptions.Paystack}\" or \"{BillingOptions.Opay}\".");
        if (string.IsNullOrWhiteSpace(billing.TransferReferenceKey)) billing.TransferReferenceKey = "transfer-reference:" + config["Jwt:SigningKey"];
        services.AddSingleton(billing);
        services.AddScoped<PlanGateways>();
        services.AddHostedService<OpayStartupCheck>();
        if (config.GetValue("Jobs:BillingEnabled", true))
            services.AddHostedService<Billing.PlanPaymentJobsHostedService>();

        // Invoice Generator
        // Keys in PostgreSQL, encrypted with the certificate when one is configured (DataProtection:CertificatePath, security pass).
        Platform.DataKeyCertificates.ProtectWithConfiguredCertificate(
            services.AddDataProtection().SetApplicationName("saas").PersistKeysToDbContext<AppDbContext>(), config);
        services.AddHostedService<Platform.DataKeyCertificateCheck>();
        services.AddScoped<Platform.DataKeyRotation>();
        services.AddScoped<Platform.PrivateMediaMove>();
        services.AddSingleton<ISecretProtector, SecretProtector>();
        services.AddHttpClient("pdf-logo");
        services.AddSingleton<IDocumentPdfRenderer, QuestPdfRenderer>();
        services.AddHttpClient<IExchangeRateProvider, OpenErApiRates>(c => c.Timeout = TimeSpan.FromSeconds(10));
        if (config.GetValue("Jobs:InvoicesEnabled", true))
            services.AddHostedService<InvoiceJobsHostedService>();

        // Payouts to sellers (courses, stays): Paystack Transfers and subaccounts on the platform's account, each behind its own switch.
        services.AddSingleton(config.GetSection(Saas.Application.Payouts.PayoutOptions.Section).Get<Saas.Application.Payouts.PayoutOptions>() ?? new());
        services.AddHttpClient<PaystackTransfersClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<Saas.Application.Payouts.IPayoutProvider>(sp => sp.GetRequiredService<PaystackTransfersClient>());
        if (config.GetValue("Jobs:PayoutsEnabled", true))
            services.AddHostedService<Payouts.PayoutJobsHostedService>();

        // Online Course Platform
        services.AddSingleton(config.GetSection("Platform").Get<Saas.Application.Auth.PlatformOptions>() ?? new());
        services.AddSingleton<Saas.Application.Platform.IErrorLog, Saas.Infrastructure.Platform.ErrorLogRecorder>();
        var media = config.GetSection(Saas.Application.Courses.MediaOptions.Section).Get<Saas.Application.Courses.MediaOptions>() ?? new();
        if (string.IsNullOrWhiteSpace(media.SigningKey)) media.SigningKey = "media:" + config["Jwt:SigningKey"]; // separate purpose, same secret store
        services.AddSingleton(media);
        services.AddSingleton<Saas.Application.Courses.MediaSigner>();
        services.AddSingleton<Saas.Application.Courses.ICertificateRenderer, Courses.CertificateRenderer>();
        services.Configure<Courses.VideoOptions>(config.GetSection(Courses.VideoOptions.Section));
        if (config.GetValue("Video:ProcessorEnabled", true))
            services.AddHostedService<Courses.VideoProcessor>();

        // Property Listing Website
        services.AddSingleton<Saas.Application.Property.IListingTokens, Property.ListingTokens>();
        if (config.GetValue("Jobs:PropertyEnabled", true))
            services.AddHostedService<Property.PropertyJobsHostedService>();
        if (config.GetValue("Photos:ProcessorEnabled", true))
            services.AddHostedService<Property.PhotoProcessor>();

        // SchoolLink
        services.AddScoped<Schools.StudentLoginService>();
        if (config.GetValue("Jobs:SchoolEnabled", true))
            services.AddHostedService<Schools.SchoolJobsHostedService>();
        services.AddSingleton<Saas.Application.School.IStudentPhotoProcessor, Schools.StudentPhotoProcessor>();
        services.AddSingleton<Saas.Application.School.ISchoolPdf, Schools.SchoolPdf>();
        services.AddSingleton<Saas.Application.Care.ICarePdf, Care.CarePdf>();
        if (config.GetValue("Jobs:CareEnabled", true))
            services.AddHostedService<Care.CareJobsHostedService>();
        services.AddSingleton<Saas.Application.School.ISpreadsheetReader, Schools.SpreadsheetReader>();
        services.AddSingleton<Saas.Application.School.Imports.IImportTemplateWriter, Schools.ImportTemplateWriter>();

        // OrderLink custom domains (Wave 3): DNS checks here; certificates and nginx sites by deploy/custom-domains.sh on the host.
        var customDomains = config.GetSection(Saas.Application.Orders.CustomDomainOptions.Section).Get<Saas.Application.Orders.CustomDomainOptions>() ?? new();
        services.AddSingleton(customDomains);
        services.AddSingleton<Saas.Application.Orders.IDomainResolver, Platform.SystemDomainResolver>();
        if (config.GetValue("Jobs:CustomDomainsEnabled", true))
            services.AddHostedService<Platform.CustomDomainJobsHostedService>();
        // OrderLink online order payments: the stranded checkout re-check and retiring a replaced Paystack key.
        if (config.GetValue("Jobs:OrdersEnabled", true))
            services.AddHostedService<Platform.OrderJobsHostedService>();
        // Admin console email campaigns (Wave 4): the daily and hourly caps, and the job that queues them.
        services.AddSingleton(config.GetSection(Saas.Application.Platform.CampaignOptions.Section).Get<Saas.Application.Platform.CampaignOptions>() ?? new());
        if (config.GetValue("Jobs:CampaignsEnabled", true))
            services.AddHostedService<Platform.CampaignJobsHostedService>();

        // Booking System
        services.AddSingleton<IDbErrors, Bookings.PostgresDbErrors>();
        services.AddSingleton<IKeyedHash>(new Auth.HmacKeyedHash(config["Jwt:SigningKey"] ?? ""));
        if (config.GetValue("Jobs:BookingsEnabled", true))
            services.AddHostedService<Bookings.BookingJobsHostedService>();

        return services;
    }
}
