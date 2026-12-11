using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Bookings;
using Saas.Domain.Core;
using Saas.Domain.Orders;

namespace Saas.Application.Sms;

/// <summary>
/// The hook every product calls where it already emails or builds a WhatsApp link. A queued text is a row added to the caller's context
/// and saved by the caller's own SaveChanges (like an outbox email); the delivery job sends it later and only then takes the credit.
/// Each hook does nothing (and answers false) when SMS is off on this server, the business hasn't switched that kind of text on, the
/// number isn't usable, or the business has too little credit left for it (the email or WhatsApp link the caller already made is the
/// fallback). Texts never carry more than the email does (CareLink: no clinical detail).
/// </summary>
public sealed class SmsOutbox(IAppDbContext db, SmsOptions options, TimeProvider clock, AppUrls urls, ILogger<SmsOutbox> logger)
{
    /// <summary>How long a queued business text may wait (quiet hours, retries) before it is dropped.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);
    /// <summary>A sign-in code is useless after its 10 minutes.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    private readonly Dictionary<Guid, (SmsAccount? Account, string Country, long Queued)> accounts = [];

    public bool Enabled => options.Enabled;

    /// <summary>
    /// Queues a business text of <paramref name="type"/> to <paramref name="phone"/>: <paramref name="text"/>, plus <paramref name="tail"/>
    /// (a link) when both fit one page. Not urgent: it waits out the quiet hours. True when queued.
    /// </summary>
    public async Task<bool> QueueAsync(Guid tenantId, SmsType type, string? phone, string text, string? tail, CancellationToken ct,
        DateTimeOffset? expiresAt = null)
    {
        if (!options.Enabled || type is SmsType.SignInCode or SmsType.PhoneCode || string.IsNullOrWhiteSpace(phone)) return false;
        if (!accounts.TryGetValue(tenantId, out var entry))
        {
            var business = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == tenantId)
                .Select(t => new { t.Country, t.IsDemo }).FirstOrDefaultAsync(ct);
            // A demo business never texts (it holds no credit either): treated as having no SMS account.
            var account = business?.IsDemo == true ? null
                : await db.SmsAccounts.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);
            accounts[tenantId] = entry = (account, business?.Country ?? "NG", 0);
        }
        if (entry.Account is not { } acct || !SmsRules.IsOn(acct, type)) return false;
        var to = PhoneNumbers.Normalize(phone, entry.Country);
        if (to is null) return false;
        var body = SmsRules.Fit(text, tail);
        var cost = SmsRules.Count(body).Pages * options.PriceMinor;
        // A first check only, so a business with no credit doesn't fill the queue: the delivery job's debit is the one that counts.
        if (acct.BalanceMinor - entry.Queued < cost) return false;
        accounts[tenantId] = entry with { Queued = entry.Queued + cost };
        var now = clock.GetUtcNow();
        db.SmsMessages.Add(new SmsMessage
        {
            TenantId = tenantId, Type = type, To = to, Text = body, Pages = SmsRules.Count(body).Pages, CostMinor = cost,
            NextAttemptAt = SmsRules.QuietEnds(now), ExpiresAt = expiresAt ?? now + DefaultLifetime,
        });
        return true;
    }

    public const string NigeriaOnly = "Codes can only be texted to Nigerian numbers (+234).";
    public const string CapReached = "We can't send more texts today. Try again tomorrow.";

    /// <summary>
    /// Security pass (SMS pumping): the number a platform-paid text may go to, as wa.me digits, or null. Only Nigerian mobile numbers
    /// (+234 and 10 digits), so nobody can make the platform pay for texts to premium or foreign numbers.
    /// </summary>
    public static string? PlatformNumber(string? phone)
    {
        var to = PhoneNumbers.Normalize(phone, "NG");
        return to is { Length: 13 } && to.StartsWith("234", StringComparison.Ordinal) ? to : null;
    }

    /// <summary>
    /// Security pass: true (and a warning logged) once <see cref="SmsOptions.DailyCap"/> platform-paid texts were queued this UTC day.
    /// </summary>
    private async Task<bool> DailyCapReachedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var today = await db.SmsMessages.IgnoreQueryFilters()
            .CountAsync(m => (m.Type == SmsType.SignInCode || m.Type == SmsType.PhoneCode) && m.CreatedAt >= dayStart, ct);
        if (today < options.DailyCap) return false;
        logger.LogWarning("Platform-paid SMS daily cap reached: {Count} sign-in and phone codes today (cap {Cap}); refusing more until midnight UTC.",
            today, options.DailyCap);
        return true;
    }

    /// <summary>
    /// The code that confirms <paramref name="phone"/> as the account's new number, paid by the platform. Urgent, lives 10 minutes. False when
    /// SMS is off or the number isn't a Nigerian one; <see cref="TooManyRequestsException"/> past the platform's daily cap. The caller limits
    /// how many it sends per account.
    /// </summary>
    public async Task<bool> PhoneCodeAsync(Guid userId, string phone, string code, string brand, CancellationToken ct)
    {
        if (!options.Enabled) return false;
        var to = PlatformNumber(phone);
        if (to is null) return false;
        if (await DailyCapReachedAsync(ct)) throw new TooManyRequestsException(CapReached);
        var now = clock.GetUtcNow();
        var text = SmsRules.Fit($"Your {brand} code to confirm this phone number is {code}. It expires in 10 minutes. Don't share it with anyone.", null);
        db.SmsMessages.Add(new SmsMessage
        {
            UserId = userId, Type = SmsType.PhoneCode, To = to, Text = text, Pages = SmsRules.Count(text).Pages,
            CostMinor = SmsRules.Count(text).Pages * options.PriceMinor, Urgent = true, NextAttemptAt = now, ExpiresAt = now + CodeLifetime,
        });
        return true;
    }

    /// <summary>
    /// A sign-in code to the account's phone, paid by the platform. Urgent (any hour), lives 10 minutes. False when SMS is off, the
    /// account has no usable confirmed phone (or no confirmed email), or it already had <see cref="SmsOptions.SignInCodesPerHour"/> codes by
    /// SMS this hour. The caller holds a per-account lock, so the hourly count and the new text are one step.
    /// </summary>
    public async Task<bool> SignInCodeAsync(AppUser user, string code, string brand, CancellationToken ct)
    {
        if (!options.Enabled || !user.PhoneNumberConfirmed || !user.EmailConfirmed) return false;
        var to = PlatformNumber(user.PhoneNumber);
        if (to is null) return false;
        var now = clock.GetUtcNow();
        var hourAgo = now.AddHours(-1);
        var recent = await db.SmsMessages.CountAsync(m => m.UserId == user.Id && m.Type == SmsType.SignInCode && m.CreatedAt > hourAgo, ct);
        if (recent >= options.SignInCodesPerHour) return false;
        // Past the platform's daily cap the code still goes by email (the caller always emails it); only the text is skipped.
        if (await DailyCapReachedAsync(ct)) return false;
        var text = SmsRules.Fit($"Your {brand} sign-in code is {code}. It expires in 10 minutes. Don't share it with anyone.", null);
        db.SmsMessages.Add(new SmsMessage
        {
            UserId = user.Id, Type = SmsType.SignInCode, To = to, Text = text, Pages = SmsRules.Count(text).Pages,
            CostMinor = SmsRules.Count(text).Pages * options.PriceMinor, Urgent = true, NextAttemptAt = now, ExpiresAt = now + CodeLifetime,
        });
        return true;
    }

    // ---------- Product hooks: one call each where the product already reminds or alerts ----------

    /// <summary>BookLink: the appointment reminder to the customer's phone, dropped if it can't go before the appointment.</summary>
    public Task<bool> BookingReminderAsync(Booking booking, string business, string when, string manageUrl, CancellationToken ct) =>
        QueueAsync(booking.TenantId, SmsType.AppointmentReminder, booking.Customer?.Phone,
            $"Reminder: {booking.ServiceName} at {business}, {when}.", $"Change it: {manageUrl}", ct, booking.StartsAt);

    /// <summary>CareLink: the day-before reminder to the patient's own phone. The clinic and the time only, never the reason.</summary>
    public async Task<bool> CareAppointmentReminderAsync(Guid tenantId, Guid patientId, DateTimeOffset start, CancellationToken ct)
    {
        if (!options.Enabled) return false;
        var patient = await db.Patients.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == patientId && p.TenantId == tenantId)
            .Select(p => new { p.FirstName, p.Phone, p.Status }).FirstOrDefaultAsync(ct);
        if (patient is null || patient.Status == Saas.Domain.Care.PatientStatus.Deceased) return false;
        var clinic = await db.ClinicProfiles.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == tenantId).Select(c => c.Name).FirstOrDefaultAsync(ct)
            ?? "the clinic";
        var time = start.ToOffset(SmsRules.LagosOffset).ToString("HH:mm", CultureInfo.InvariantCulture);
        return await QueueAsync(tenantId, SmsType.AppointmentReminder, patient.Phone,
            $"{patient.FirstName} has an appointment at {clinic} tomorrow at {time}.", null, ct, start);
    }

    /// <summary>SchoolLink: the absence alert to the primary guardian's phone.</summary>
    public Task<bool> AbsenceAlertAsync(Guid tenantId, string? guardianPhone, string child, string school, string when, CancellationToken ct) =>
        QueueAsync(tenantId, SmsType.AbsenceAlert, guardianPhone,
            $"{child} was marked absent at {school} {when}. Please contact the school if this is unexpected.", null, ct);

    /// <summary>OrderLink: the customer is told their order moved on (confirmed, paid, delivered or cancelled), with the tracking link when it fits.</summary>
    public async Task<bool> OrderStatusAsync(Order order, OrderStatus status, CancellationToken ct)
    {
        var phrase = status switch
        {
            OrderStatus.Confirmed => "has been confirmed",
            OrderStatus.Paid => "is paid. Thank you",
            OrderStatus.Delivered => "has been delivered",
            OrderStatus.Cancelled => "was cancelled",
            _ => null,
        };
        if (phrase is null || !options.Enabled) return false;
        var store = await db.Stores.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == order.StoreId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "Your store";
        return await QueueAsync(order.TenantId, SmsType.OrderUpdate, order.Phone, $"{store}: your order #{order.Number} {phrase}.",
            $"Track it: {urls.OrderUrl(order.PublicToken)}", ct);
    }
}
