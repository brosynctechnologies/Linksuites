using Saas.Infrastructure.Jobs;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Application.Billing;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Notifications;

/// <param name="FromName">Display name for this email; null uses <see cref="EmailOptions.FromName"/>.</param>
/// <param name="ReplyTo">Where replies go; null means replies go to the sending address.</param>
/// <param name="ListUnsubscribe">Campaign emails: the one-click unsubscribe URL, sent as the List-Unsubscribe header (RFC 8058).</param>
public sealed record EmailMessage(string To, string Subject, string Html, string Text, string? FromName = null, string? ReplyTo = null,
    string? ListUnsubscribe = null);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public string FromEmail { get; set; } = "no-reply@example.com";
    public string FromName { get; set; } = "OrderLink";
    /// <summary>Brevo API key. When empty (and no <see cref="SmtpHost"/>), emails are only written to the log (development).</summary>
    public string? BrevoApiKey { get; set; }
    /// <summary>SMTP relay host. When set, it is used instead of Brevo.</summary>
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 25;
    /// <summary>Optional; leave empty for a relay that trusts the sender's network (e.g. Postfix on the host).</summary>
    public string? SmtpUsername { get; set; }
    public string? SmtpPassword { get; set; }
    /// <summary>None, StartTls, SslOnConnect or Auto (STARTTLS when the server offers it).</summary>
    public string SmtpSecurity { get; set; } = "Auto";
}

/// <summary>
/// Development sender: logs the email instead of sending it, so OTP codes show in the console. Only in Development is the body (with its
/// codes and links) written; anywhere else the log says an email went nowhere, without what it said. Production refuses to start with this
/// sender (<see cref="ProductionSendersCheck"/>).
/// </summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger, IHostEnvironment env) : IEmailSender
{
    public Task SendAsync(EmailMessage m, CancellationToken ct)
    {
        if (env.IsDevelopment())
            logger.LogInformation("EMAIL to {To} from {From} (reply-to {ReplyTo}): {Subject}\n{Text}",
                m.To, m.FromName ?? "(default)", m.ReplyTo ?? "(default)", m.Subject, m.Text);
        else
            logger.LogWarning("EMAIL to {To} not sent: no email provider is configured (Email:SmtpHost or Email:BrevoApiKey). Body not logged.", m.To);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Production must really deliver email (sign-in codes, invites, receipts) and texts: without an email provider, or with SMS switched on but
/// only written to the log, the API refuses to start instead of silently dropping (or logging) codes.
/// </summary>
public sealed class ProductionSendersCheck(IHostEnvironment env, IServiceProvider services, Saas.Application.Sms.SmsOptions sms) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!env.IsProduction()) return Task.CompletedTask;
        using (var scope = services.CreateScope())
        {
            if (scope.ServiceProvider.GetRequiredService<IEmailSender>() is LogEmailSender)
                throw new InvalidOperationException(
                    "No email provider is configured in Production: set Email:SmtpHost (SMTP_HOST) or Email:BrevoApiKey (BREVO_API_KEY). The API won't start with email going only to the log.");
        }
        if (sms.Enabled && !string.Equals(sms.Provider, Saas.Application.Sms.SmsOptions.Termii, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Sms:Enabled is true with Sms:Provider \"Log\" in Production: texts would only be written to the log. Set SMS_PROVIDER=Termii or SMS_ENABLED=false.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Brevo transactional email (free tier is about 300 emails a day).</summary>
public sealed class BrevoEmailSender(HttpClient http, IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage m, CancellationToken ct)
    {
        var o = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = m.FromName ?? o.FromName, email = o.FromEmail },
                to = new[] { new { email = m.To } },
                replyTo = m.ReplyTo is null ? null : new { email = m.ReplyTo },
                subject = m.Subject,
                htmlContent = m.Html,
                textContent = m.Text,
                headers = m.ListUnsubscribe is null ? null : new Dictionary<string, string>
                {
                    ["List-Unsubscribe"] = $"<{m.ListUnsubscribe}>", ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
                },
            }, options: new System.Text.Json.JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
        };
        request.Headers.Add("api-key", o.BrevoApiKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Brevo returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
    }
}

/// <summary>Sends through any SMTP server: a local Postfix relay, a mailbox provider, or Brevo's SMTP endpoint.</summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage m, CancellationToken ct)
    {
        var o = options.Value;
        var message = new MimeKit.MimeMessage();
        message.From.Add(new MimeKit.MailboxAddress(m.FromName ?? o.FromName, o.FromEmail));
        message.To.Add(MimeKit.MailboxAddress.Parse(m.To));
        if (m.ReplyTo is not null && MimeKit.MailboxAddress.TryParse(m.ReplyTo, out var replyTo))
            message.ReplyTo.Add(new MimeKit.MailboxAddress(m.FromName ?? o.FromName, replyTo.Address));
        message.Subject = m.Subject;
        if (m.ListUnsubscribe is not null)
        {
            message.Headers.Add("List-Unsubscribe", $"<{m.ListUnsubscribe}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }
        message.Body = new MimeKit.BodyBuilder { TextBody = m.Text, HtmlBody = string.IsNullOrEmpty(m.Html) ? null : m.Html }.ToMessageBody();

        var security = Enum.TryParse<MailKit.Security.SecureSocketOptions>(o.SmtpSecurity, ignoreCase: true, out var s)
            ? s : MailKit.Security.SecureSocketOptions.Auto;
        using var client = new MailKit.Net.Smtp.SmtpClient();
        await client.ConnectAsync(o.SmtpHost!, o.SmtpPort, security, ct); // only registered when SmtpHost is set
        if (!string.IsNullOrEmpty(o.SmtpUsername))
            await client.AuthenticateAsync(o.SmtpUsername, o.SmtpPassword ?? "", ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(quit: true, ct);
    }
}

public static class EmailTemplates
{
    /// <summary>The branded email body every template uses around its content.</summary>
    public static string Layout(string innerHtml) =>
        $"<div style=\"font-family:system-ui,sans-serif;font-size:15px;line-height:1.5\">{innerHtml}</div>";

    public static EmailMessage Render(Notification n, string appName)
    {
        string P(string key) => n.Payload.GetValueOrDefault(key) ?? "";
        if (n.TemplateKey == Saas.Application.Platform.CampaignRules.TemplateKey) return RenderCampaign(n, appName);
        var (subject, text) = n.TemplateKey switch
        {
            "otp" => ($"Your {appName} login code: {P("code")}",
                $"Hi {P("name")},\n\nYour login code is {P("code")}. It expires in 10 minutes.\n\nIf you did not ask for it, ignore this email."),
            "account.exists" => ($"Someone tried to sign up to {appName} with your email",
                $"Hi {P("name")},\n\nSomeone just tried to sign up to {appName} with this email address. You already have an account, so nothing was created.\n\n" +
                $"If it was you: sign in with your usual password or an email code. To add {appName} to your account, sign in and add it from inside the app.\n\n" +
                "If it wasn't you, ignore this email. Your account stays as it is."),
            "email.change_code" => ($"Your {appName} code to change your email: {P("code")}",
                $"Hi {P("name")},\n\nEnter this code to make this your new email address: {P("code")}. It expires in 10 minutes.\n\n" +
                "If you did not ask to change your email, ignore this email. Your account stays as it is."),
            "email.changed" => ($"Your {appName} email address was changed",
                $"Hi {P("name")},\n\nYour account's email address was changed to {P("email")}. From now on, sign in with that address.\n\n" +
                "If this wasn't you, contact support straight away."),
            "password.reset" => ($"Reset your {appName} password",
                $"Hi {P("name")},\n\nSomeone (hopefully you) asked to reset your password. Choose a new one here within 10 minutes:\n\n{P("link")}\n\n" +
                "If you didn't ask, ignore this email: your password stays the same."),
            "password.changed" => ($"Your {appName} password was changed",
                $"Hi {P("name")},\n\nYour password was just changed and you were signed out on your other devices.\n\n" +
                "If this wasn't you, reset your password now from the sign-in page and contact support."),
            "admin.code" => ($"Admin panel sign-in code: {P("code")}",
                $"Hi {P("name")},\n\nYour admin panel sign-in code is {P("code")}. It expires in 10 minutes.\n\n" +
                "If you didn't just sign in, change your password now and tell another super admin."),
            "admin.totp_reset" => ("Your admin console authenticator app was reset",
                $"Hi {P("name")},\n\nA super admin removed the authenticator app from your admin console sign-in. Until you set one up again, " +
                $"you sign in with your password and a code we email you: {P("link")}\n\n" +
                "If you didn't ask for this, tell another super admin now and change your password."),
            "admin.added" => ($"You're now a {P("role")} admin on {appName}",
                $"Hi {P("name")},\n\nYou've been given the {P("role")} role in the admin panel. Sign in with your usual password and the code we email you: {P("link")}"),
            "platform.error_new" => (P("reopened") == "true" ? $"Error back on LinkSuite: {P("kind")}" : $"New error on LinkSuite: {P("kind")}",
                (P("reopened") == "true" ? "An error that was marked fixed just happened again, so it is open again." : "A new error just happened for the first time.") +
                $"\n\nWhere: {P("source")} {P("path")}\nWhat: {P("kind")}\n{P("message")}\n\n" +
                $"Repeats of it won't email you again. See all errors and mark this one fixed: {P("link")}"),
            "plan.transfer_claimed" => ($"Bank transfer to check: {P("business")}, {P("amount")}",
                $"{P("claimedBy")} at {P("business")} ({P("productName")}) says they've sent {P("amount")} by bank transfer for the {P("plan")} plan.\n\n" +
                $"Reference in the transfer note: {P("reference")}\n\n" +
                $"Check the company account for this transfer, then confirm or reject it in the admin console: {P("link")}"),
            "plan.transfer_confirmed" => ($"Your {P("plan")} plan is active",
                $"Hi {P("name")},\n\nWe received your bank transfer of {P("amount")} (reference {P("reference")}). " +
                $"{P("business")} is now on the {P("plan")} plan{(P("until").Length > 0 ? $" until {P("until")}" : "")}.\n\nSee your plan: {P("link")}"),
            "plan.refunded" => ($"We've refunded {P("amount")} of your {P("plan")} plan payment",
                $"Hi {P("name")},\n\nWe've refunded {P("amount")} of {P("business")}'s {P("plan")} plan payment of {P("paid")} (reference {P("reference")}).\n\n" +
                $"Reason: {P("reason")}\n\n" +
                (P("manual") == "true"
                    ? "The money was sent back by bank transfer to the account it came from. "
                    : "The money goes back to the card or account you paid with; banks usually take a few working days to show it. ") +
                (P("ended") == "true"
                    ? "Your plan has ended, so the business is now on the free plan and its limits."
                    : P("until").Length > 0 ? $"Your plan now runs until {P("until")}." : "Your plan hasn't changed.") +
                $"\n\nSee your plan: {P("link")}"),
            "plan.ending" => (P("days") == "1" ? $"Your {P("plan")} plan ends tomorrow" : $"Your {P("plan")} plan ends in {P("days")} days",
                $"Hi {P("name")},\n\n{P("business")}'s {P("plan")} plan on {P("productName")} ends on {P("date")}. Plans don't renew by themselves: " +
                (P("fallback").Length > 0
                    ? $"after that date the business falls back to its {P("fallback")} plan, given to it by LinkSuite, and that plan's limits."
                    : "after that date the business moves to the free plan and its limits.") +
                $"\n\nTo keep the {P("plan")} plan, extend it here: {P("link")}"),
            "store.domain_released" => ($"{P("domain")} was removed from your store",
                $"Hi {P("name")},\n\n{P("business")} added {P("domain")} as its own domain, but we couldn't verify it within {P("days")} days, " +
                "so we've removed it and it's free for its owner to use. Your store stays on its LinkSuite link.\n\n" +
                $"If the domain is yours, add it again and set both DNS records shown (the TXT record proves the domain is yours): {P("link")}"),
            "plan.transfer_rejected" => ("We couldn't confirm your bank transfer",
                $"Hi {P("name")},\n\nWe couldn't confirm your bank transfer of {P("amount")} for the {P("plan")} plan (reference {P("reference")}), " +
                $"so your plan hasn't changed.\n\nReason: {P("reason")}\n\n" +
                (P("contact").Length > 0
                    ? $"If you did send the money, email {P("contact")} with your transfer receipt and the reference above. "
                    : "If you did send the money, contact LinkSuite support with your transfer receipt and the reference above. ") +
                $"You can also try again from your billing page: {P("link")}"),
            "business.suspended" => ($"{P("business")} has been suspended on {appName}",
                $"We've suspended {P("business")}. Its public pages are hidden and its team can't sign in for now.\n\n" +
                $"Reason: {P("reason")}\n\nReply to this email to talk to support. Payments already made are safe."),
            "content.edited_by_support" => ($"LinkSuite support edited {P("what")}",
                $"Hi {P("name")},\n\n{P("admin")} from LinkSuite support edited {P("what")} for {P("business")} on {P("productName")}, " +
                $"as you asked.\n\nWhat changed: {P("changes")}\nReason: {P("reason")}\n\nPrices and payments were not touched. " +
                $"See it here: {P("link")}\n\nIf you didn't ask for this, reply to this email."),
            "business.reactivated" => ($"{P("business")} is active again on {appName}",
                $"{P("business")} is active again. Your public pages are back and your team can sign in.\n\nNote from support: {P("reason")}"),
            "welcome" => ($"Welcome to {appName}, {P("name")}",
                $"Hi {P("name")},\n\nYour account for {P("storeName")} is ready. Sign in any time to pick up where you left off.\n\n{appName}"),
            "order.new" => ($"New order #{P("number")} from {P("customer")} ({P("total")})",
                $"{P("message")}\n\nOpen the order: {P("link")}"),
            "order.low_stock" => (P("count") == "0" ? $"{P("item")} is sold out" : $"Only {P("count")} {P("item")} left",
                (P("count") == "0"
                    ? $"{P("item")} is sold out on {P("storeName")}. Customers can't order it until you add stock."
                    : $"{P("item")} is down to {P("count")} on {P("storeName")}. Add stock before it sells out.") +
                $"\n\nSee your low stock: {P("link")}"),
            "order.payment" => (P("title"), $"{P("body")}\n\nOpen the order: {P("link")}"),
            "sms.low_balance" => ($"{P("business")} is running low on SMS credit",
                $"Hi {P("name")},\n\n{P("business")} has {P("balance")} of SMS credit left, about {P("texts")} texts. When it runs out, texts stop " +
                $"and your customers get only the email or WhatsApp message.\n\nBuy more credit here: {P("link")}"),
            "invoice.sent" => ($"Invoice {P("number")} from {P("business")}",
                $"Hi {P("client")},\n\n{(P("message").Length > 0 ? P("message") + "\n\n" : "")}" +
                $"{P("business")} has sent you invoice {P("number")} for {P("total")}, due {P("due")}.\n\n" +
                $"View, download or pay it here: {P("link")}"),
            "invoice.reminder" => (P("overdue") == "yes"
                    ? $"Overdue: invoice {P("number")} from {P("business")}"
                    : $"Reminder: invoice {P("number")} from {P("business")} is due {P("due")}",
                $"Hi {P("client")},\n\nThis is a friendly reminder that invoice {P("number")} from {P("business")} " +
                $"has {P("balance")} outstanding{(P("overdue") == "yes" ? $", which was due on {P("due")}" : $", due on {P("due")}")}.\n\n" +
                $"View or pay it here: {P("link")}\n\nIf you have already paid, thank you and please ignore this message."),
            "quote.sent" => ($"Quote {P("number")} from {P("business")}",
                $"Hi {P("client")},\n\n{(P("message").Length > 0 ? P("message") + "\n\n" : "")}" +
                $"{P("business")} has sent you quote {P("number")} for {P("total")}, valid until {P("expires")}.\n\n" +
                $"View, accept or decline it here: {P("link")}"),
            "quote.response" => ($"Quote {P("number")} was {P("response")} by {P("client")}",
                $"{P("client")} {P("response")} quote {P("number")} ({P("total")})."),
            "receipt" => ($"Receipt {P("receipt")} from {P("business")}",
                $"Hi {P("client")},\n\nThank you. {P("business")} received {P("amount")} for invoice {P("number")}.\n" +
                $"Receipt number: {P("receipt")}. Balance remaining: {P("balance")}.\n\nView the invoice and download your receipt: {P("link")}"),
            "team.invite" => ($"{P("inviter")} invited you to {P("business")} on {appName}",
                $"Hi,\n\n{P("inviter")} has invited you to join {P("business")} as {P("role")}.\n\n" +
                $"Accept the invitation here (it expires in 7 days): {P("link")}"),
            "school.guardian_invite" => ($"{P("school")} has set up SchoolLink for {P("child")}",
                $"Hello {P("guardian")},\n\n{P("school")} has set up SchoolLink for {P("child")}. Use this link to create your parent account, " +
                $"or sign in if you already have one:\n\n{P("link")}\n\n" +
                "The link works once and expires in 14 days. If you weren't expecting this email, you can ignore it."),
            "school.absent" => ($"{P("child")} was marked absent at {P("school")}",
                $"Hello {P("guardian")},\n\n{P("child")} ({P("class")}) was marked absent at {P("school")} on {P("date")}.\n\n" +
                "If you were not expecting this, please contact the school."),
            "school.results_published" => ($"{P("child")}'s {P("term")} results are ready",
                $"Hello {P("guardian")},\n\n{P("school")} has published {P("child")}'s {P("term")} results. " +
                $"Sign in to the parent portal to read them: {P("link")}"),
            "school.receipt" => ($"Receipt {P("receipt")} from {P("school")}",
                $"Hello,\n\n{P("school")} received {P("amount")} for {P("child")}'s fees (invoice {P("invoice")}).\n" +
                $"Receipt number: {P("receipt")}. Balance remaining: {P("balance")}.\n\n" +
                $"Sign in to the parent portal to view or download the receipt: {P("link")}"),
            "school.fee_reminder" => (P("overdue") == "true" ? $"Fees overdue for {P("child")} at {P("school")}" : $"Fees due soon for {P("child")} at {P("school")}",
                $"Hello {P("guardian")},\n\n" +
                // Same words as the bell. Reminders queued before dueAmount existed fall back to the balance.
                $"This is a reminder about {P("child")}'s fees at {P("school")}. " +
                Saas.Application.School.FinanceService.FeeReminderText(P("dueAmount").Length > 0 ? P("dueAmount") : P("balance"), P("dueDate"),
                    P("overdue") == "true", P("invoice"), P("balance")) + "\n\n" +
                $"Sign in to the parent portal to see the invoice and pay: {P("link")}\n\n" +
                "If you have already paid, please ignore this reminder or contact the school office."),
            "school.library_overdue" => ($"{P("child")} has an overdue library book at {P("school")}",
                $"Hello {P("guardian")},\n\n{P("child")} still has these library books from {P("school")}, and they are overdue:\n\n{P("books")}\n\n" +
                $"Please help {P("child")} return them soon. You can see the loans in the parent portal: {P("link")}"),
            "school.exeat_decision" => ($"Exeat for {P("child")} {P("decision")} at {P("school")}",
                $"Hello {P("guardian")},\n\n{P("school")} has {P("decision")} the exeat request for {P("child")}: {P("when")}.\n\n" +
                (P("note").Length > 0 ? $"Note from the school: {P("note")}\n\n" : "") +
                $"See the request in the parent portal: {P("link")}"),
            "school.payment_unverified" => ($"Check an online fee payment at {P("school")}",
                $"Hello,\n\nA parent's online payment of {P("amount")} for {P("child")}'s invoice {P("invoice")} couldn't be checked with the school's " +
                $"current Paystack key, so it was not applied. This can happen after the Paystack key was changed or removed.\n\nPaystack reference: {P("reference")}\n\n" +
                "Look for this reference in your Paystack dashboard. If the parent was charged, record the amount as a manual payment."),
            "school.payment_mismatch" => ($"Check an online fee payment at {P("school")}",
                $"Hello,\n\nPaystack reported {P("received")} for {P("child")}'s invoice {P("invoice")}, but the parent started a payment of {P("expected")}. " +
                $"The payment was not applied to the invoice.\n\nPaystack reference: {P("reference")}\n\n" +
                "Check the transaction in your Paystack dashboard, then record the correct amount as a manual payment or refund the parent."),
            "school.announcement" => ($"{P("school")}: {P("title")}",
                $"Hello {P("guardian")},\n\n{P("school")} posted an announcement.\n\n{P("title")}\n\n{P("body")}\n\n" +
                $"Read it in the parent portal: {P("link")}"),
            "school.message" => ($"New message from {P("sender")} about {P("child")}",
                $"Hello {P("name")},\n\n{P("sender")} sent a message about {P("child")}:\n\n{P("message")}\n\n" +
                $"Read and reply here: {P("link")}"),
            "school.demo_request" => ($"SchoolLink demo request: {P("school")}",
                $"{P("contact")} asked for a SchoolLink demo.\n\nSchool: {P("school")}\nStudents: about {P("students")}\n" +
                $"Email: {P("email")}\nPhone: {P("phone")}\n\nReply to them within one working day to book a time."),
            "booking.confirmed" => ($"Booked: {P("service")} at {P("business")}, {P("when")}",
                $"Hi {P("customer")},\n\nYou're booked for {P("service")} with {P("staff")} at {P("business")} on {P("when")}.\n" +
                (P("address").Length > 0 ? $"Address: {P("address")}\n" : "") +
                $"\nReschedule, cancel or add it to your calendar: {P("link")}"),
            "booking.new" => ($"New booking: {P("customer")}, {P("service")}, {P("when")}",
                $"{P("customer")} ({P("phone")}) booked {P("service")} with {P("staff")} on {P("when")}."),
            "booking.payment_mismatch" => ($"Deposit needs checking: booking {P("code")}",
                $"Paystack reported {P("paid")} for the deposit on booking {P("code")} ({P("service")}), but {P("expected")} was asked for, " +
                $"so the booking was not confirmed. Check it in your Paystack dashboard, then refund the customer or record the payment yourself. Reference: {P("reference")}."),
            "booking.reminder" => ($"Reminder: {P("service")} at {P("business")}, {P("when")}",
                $"Hi {P("customer")},\n\nThis is a reminder of your {P("service")} appointment with {P("staff")} at {P("business")} on {P("when")}.\n" +
                (P("address").Length > 0 ? $"Address: {P("address")}\n" : "") +
                $"\nNeed to change it? {P("link")}"),
            "course.certificate" => ($"Your certificate for {P("course")}",
                $"Congratulations {P("name")}!\n\nYou finished {P("course")}. Your certificate is ready to view, download and share: {P("link")}"),
            "course.approved" => ($"{P("course")} is now in the marketplace",
                $"Good news: {P("course")} was approved and now appears in the {appName} marketplace."),
            "course.rejected" => ($"Changes needed before {P("course")} can join the marketplace",
                $"{P("course")} wasn't approved for the marketplace yet.\n\nWhat to change: {P("note")}\n\nMake the changes in your studio and send it for review again."),
            "payout.paid" => ($"Payout sent: {P("amount")}",
                $"We've sent {P("amount")} to your bank account. Transfer reference: {P("reference")}."),
            "payout.rejected" => ($"Payout request of {P("amount")} wasn't sent",
                $"Your payout request of {P("amount")} wasn't sent. {P("note")}\n\nThe amount is back in your available balance."),
            "payout.transfer_failed" => ($"Payout transfer {P("status")}: {P("business")}, {P("amount")}",
                $"The Paystack transfer of {P("amount")} to {P("business")} {P("status")}.\n\n{P("reason")}\n\nTransfer reference: {P("reference")}\n\n" +
                $"The amount is back in the business's available balance. Retry the transfer or reject the payout in the admin console: {P("link")}"),
            "payout.transfer_late_success" => ($"Payout transfer succeeded after it was marked failed: {P("business")}, {P("amount")}",
                $"Paystack reports the transfer of {P("amount")} to {P("business")} succeeded (reference {P("reference")}), after the payout was marked " +
                $"failed or rejected. {P("reason")}\n\nThe payout is now Paid and the amount is held from the business's balance again. Check whether " +
                $"the business was paid again in the meantime (a retry, a new payout or a bank transfer) and recover any double payment: {P("link")}"),
            "payout.clawback" => ($"Refund of a directly settled sale: recover {P("amount")} from {P("business")}",
                $"A refund of {P("sale")} (reference {P("reference")}) came out of the platform's balance, but Paystack had already settled the " +
                $"seller's share to {P("business")}.\n\n{P("amount")} has been taken back from the business's next payouts. If they have no further " +
                $"sales, recover it by hand: {P("link")}"),
            "plan.refund_plan_failed" => ($"Plan not changed after a refund: {P("business")}, {P("reference")}",
                $"The refund of {P("amount")} to {P("business")} (plan payment reference {P("reference")}, {P("provider")}) went through, but the " +
                $"plan change after it didn't save, so the business's plan is as it was and the owner wasn't emailed.\n\nThe refund was meant to " +
                $"{P("plan")}. Change the plan by hand and tell the owner: {P("link")}"),
            "refund.unconfirmed" => ($"Refund not confirmed: {P("kind")} {P("reference")}",
                $"The refund of {P("amount")} for a {P("kind")} at {P("business")} (reference {P("reference")}, {P("provider")}) isn't confirmed: " +
                $"{P("status")}.\n\nThe sale is already cancelled. Check the refund in the {P("provider")} dashboard and send it by hand if it didn't go through."),
            "payout.transfer_otp" => ($"Payout transfers are waiting for an OTP: {P("business")}, {P("amount")}",
                $"Paystack is holding the transfer of {P("amount")} to {P("business")} for an OTP (reference {P("reference")}).\n\n" +
                $"Automatic payouts need transfer OTP turned off in the Paystack dashboard (Settings, Preferences, Transfers). " +
                $"Finish or cancel this transfer in Paystack, then check the payout in the admin console: {P("link")}"),
            "listing.approved" => ($"{P("listing")} is live",
                $"Good news: {P("listing")} was approved and now appears in search.\n\nSee it in your studio: {P("link")}"),
            "listing.rejected" => ($"Changes needed before {P("listing")} can go live",
                $"{P("listing")} wasn't approved yet.\n\nWhat to change: {P("note")}\n\nEdit it and submit it again: {P("link")}"),
            "project.approved" => ($"{P("project")} is live",
                $"Good news: the project page for {P("project")} was approved and is now public.\n\nSee it in your studio: {P("link")}"),
            "project.rejected" => ($"Changes needed before {P("project")} can go live",
                $"The project page for {P("project")} wasn't approved yet.\n\nWhat to change: {P("note")}\n\nEdit it and submit it again: {P("link")}"),
            "listing.hidden" => ($"{P("listing")} is hidden while we check reports",
                $"Several people reported {P("listing")}, so it's hidden from search while a moderator checks it. " +
                $"If it's already rented or sold, mark it so in your studio.\n\n{P("link")}"),
            "enquiry.new" => ($"New enquiry about {P("listing")} from {P("name")}",
                $"{P("name")} ({P("phone")}{(P("email").Length > 0 ? ", " + P("email") : "")}) asked about {P("listing")}:\n\n{P("message")}\n\n" +
                $"Reply from your inbox: {P("link")}"),
            // Wave 4 (4d): partner leads. Only what the seeker agreed to share, sent because they ticked the box for these offers.
            "partner.lead" => ($"New {appName} lead: {P("name")} ({P("categories")})",
                $"Hello {P("partner")},\n\n{P("name")} asked {appName} to pass their details to our partners for {P("categories")} offers.\n\n" +
                $"Name: {P("name")}\n" + (P("phone").Length > 0 ? $"Phone: {P("phone")}\n" : "") + (P("email").Length > 0 ? $"Email: {P("email")}\n" : "") +
                (P("listing").Length > 0 ? $"Interested in: {P("listing")}{(P("listingUrl").Length > 0 ? $" ({P("listingUrl")})" : "")}\n" : "") +
                (P("area").Length > 0 ? $"Area: {P("area")}\n" : "") + (P("budget").Length > 0 ? $"Budget: {P("budget")}\n" : "") +
                "\nUse these details only to make them an offer in these categories. Don't share them with anyone else. If they withdraw " +
                "their consent we'll tell you, and you must then delete their details."),
            "partner.withdrawn" => ($"{P("name")} withdrew consent: delete their details",
                $"Hello {P("partner")},\n\n{P("name")} withdrew their consent to hear from {appName} partners. Please delete the details we " +
                $"sent you on {P("sent")} ({P("name")}{(P("phone").Length > 0 ? ", " + P("phone") : "")}{(P("email").Length > 0 ? ", " + P("email") : "")}) " +
                "and don't contact them again about it."),
            "inspection.requested" => ($"Viewing request: {P("listing")}, {P("when")}",
                $"{P("name")}{(P("phone").Length > 0 ? $" ({P("phone")})" : "")} wants to view {P("listing")} on {P("when")}.\n\n" +
                $"Confirm or suggest another time: {P("link")}"),
            "inspection.confirmed" => ($"Viewing confirmed: {P("listing")}, {P("when")}",
                $"Your viewing of {P("listing")} is confirmed for {P("when")}.\n\nNever pay any money before you have inspected the property and met the agent.\n\n{P("link")}"),
            "inspection.cancelled" => ($"Viewing cancelled: {P("listing")}, {P("when")}",
                $"The viewing of {P("listing")} on {P("when")} was cancelled.\n\n{P("link")}"),
            "listing.expiring" => ($"Is {P("listing")} still available?",
                $"{P("listing")} comes down from search on {P("expires")}.\n\nStill available? Renew it with one click: {P("renewLink")}\n\n" +
                $"Rented or sold? Mark it in your studio so seekers stop calling: {P("link")}"),
            "listing.expired" => ($"{P("listing")} has come down from search",
                $"{P("listing")} expired and no longer appears in search.\n\nStill available? Put it back up: {P("renewLink")}\n\n{P("link")}"),
            "inspection.reminder" => ($"Reminder: viewing {P("listing")}, {P("when")}",
                $"Your viewing of {P("listing")} is on {P("when")} with {P("agent")}{(P("phone").Length > 0 ? $" ({P("phone")})" : "")}.\n\n" +
                $"Never pay any money before you have inspected the property and met the agent.\n\n{P("link")}"),
            "search.digest" => ($"{P("count")} new for \"{P("search")}\"",
                $"New listings matching your saved search \"{P("search")}\":\n\n{P("listings")}\n\nChange or stop these emails: {P("link")}"),
            "stay.confirmed" => ($"You're booked: {P("listing")}, {P("dates")}",
                $"Your stay at {P("listing")} is confirmed for {P("dates")}. You paid {P("total")}.\n\n" +
                $"Address: {P("address")}{(P("checkIn").Length > 0 ? $"\nCheck-in from {P("checkIn")}" : "")}\n\n" +
                $"Free cancellation until 48 hours before check-in. Your trip: {P("link")}"),
            "stay.new" => ($"New booking: {P("listing")}, {P("dates")}",
                $"{P("guest")}{(P("phone").Length > 0 ? $" ({P("phone")})" : "")} booked {P("listing")} for {P("dates")}, {P("guests")} guests.\n\n" +
                $"You'll receive {P("net")} after check-in. {P("link")}"),
            "stay.refunded" => ($"Refund on its way: {P("listing")}",
                $"{P("reason")}, so we've refunded {P("amount")} for {P("listing")}, {P("dates")}. Refunds usually reach your account within 5 to 10 working days.\n\n{P("link")}"),
            "stay.payment_mismatch" => ($"Your payment for {P("listing")} didn't match",
                $"We received {P("paid")} for {P("listing")}, but the stay costs {P("expected")}, so it isn't booked yet. Our team will contact you to refund or settle the difference. Reference: {P("reference")}.\n\n{P("link")}"),
            "plan.payment_mismatch" => ($"Your payment for the {P("plan")} plan didn't match",
                $"Hi {P("name")},\n\nWe received {P("paid")} for {P("business")}'s {P("plan")} plan, but the plan costs {P("expected")}, so it hasn't started. " +
                $"Our team will contact you to refund or settle the difference. Reference: {P("reference")}.\n\nYour plan page: {P("link")}"),
            "course.payment_mismatch" => ($"Your payment for {P("course")} didn't match",
                $"We received {P("paid")} for {P("course")}, but the course costs {P("expected")}, so you aren't enrolled yet. Our team will contact you to refund or settle the difference. Reference: {P("reference")}.\n\n{P("link")}"),
            "boost.payment_mismatch" => ($"Your boost payment for {P("listing")} didn't match",
                $"We received {P("paid")} for a boost on {P("listing")}, but the boost costs {P("expected")}, so it isn't on yet. Our team will contact you to refund or settle the difference. Reference: {P("reference")}.\n\n{P("link")}"),
            // Wave 4 (4d): banner ads.
            "banner.approved" => ($"Your {P("banner")} is approved",
                $"Your {P("banner")} was approved. It runs {P("dates")}, labelled as an ad, and you can follow its impressions and clicks in your studio: {P("link")}"),
            "banner.rejected" => ($"Your {P("banner")} wasn't approved: {P("amount")} refunded",
                $"Your {P("banner")} for {P("dates")} wasn't approved.\n\nWhy: {P("note")}\n\nWe've refunded {P("amount")} to the card or account you paid with; " +
                $"refunds usually arrive within 5 to 10 working days. Reference: {P("reference")}.\n\nBook again with a new banner: {P("link")}"),
            "banner.refunded" => ($"Refund on its way: {P("banner")}",
                $"{P("reason")}, so we've refunded {P("amount")} for your {P("banner")} ({P("dates")}). Refunds usually arrive within 5 to 10 working days. " +
                $"Reference: {P("reference")}.\n\n{P("link")}"),
            "banner.payment_mismatch" => ($"Your banner payment didn't match",
                $"We received {P("paid")} for your {P("banner")} ({P("dates")}), but it costs {P("expected")}, so it isn't booked yet. Our team will contact you to refund or settle the difference. Reference: {P("reference")}.\n\n{P("link")}"),
            "payments.mismatch" => ($"Payment mismatch: {P("kind")} {P("reference")}",
                $"A {P("kind")} payment didn't match. Paid {P("paid")}, expected {P("expected")}, for {P("listing")}. Reference {P("reference")}. Check it in Paystack and refund or settle it."),
            "stay.cancelled" => ($"Stay cancelled: {P("listing")}, {P("dates")}",
                $"The stay at {P("listing")} for {P("dates")} was cancelled by {P("by")}. Refund to the guest: {P("refund")}.\n\n{P("link")}"),
            "search.alert" => ($"New match for \"{P("search")}\": {P("listing")}",
                $"A new listing matches your saved search \"{P("search")}\":\n\n{P("listing")}, {P("price")}\n\nSee it before it's gone: {P("link")}"),
            "verification.approved" => ($"You're verified on {appName}",
                $"Your documents were approved. Your listings now show the verified badge and go live without waiting for review.\n\n{P("link")}"),
            "verification.rejected" => ("We couldn't verify your agency yet",
                $"We couldn't approve your documents.\n\nWhat's missing: {P("note")}\n\nSend them again here: {P("link")}"),
            "invoice.paid" => ($"Payment received: {P("amount")} for invoice {P("number")}",
                $"{P("client")} paid {P("amount")} online for invoice {P("number")}. Balance remaining: {P("balance")}." +
                (P("overpaid").Length > 0
                    ? $"\n\nThis invoice is now overpaid by {P("overpaid")}: it was paid another way before this payment arrived. Refund the difference in Paystack or keep it as credit."
                    : "")),
            // CareLink (Task 14): the text is CareNotices' own sentence ("message"), which never carries clinical detail; patient emails
            // say only what is booked, ready or due and send the reader to the portal.
            "care.appointment_booked" or "care.appointment_changed" or "care.appointment_reminder" or "care.result_ready"
                or "care.summary_ready" or "care.bill_due" or "care.payment_received" => ($"{P("title")}: {P("clinic")}",
                $"Hello,\n\n{P("message")}\n\nSign in to your CareLink portal to see the details: {P("link")}\n\n" +
                $"This message comes from {P("clinic")} through CareLink."),
            // Task 15: the portal invite (the clinic, the patient's first name and the single-use link only).
            "care.patient_invite" => ($"{P("title")}: {P("clinic")}",
                $"Hello,\n\n{P("message")}\n\nAccept the invitation here. The link works once and lasts 14 days: {P("link")}\n\n" +
                $"This message comes from {P("clinic")} through CareLink."),
            "care.emergency_access" => ($"Emergency access at {P("clinic")}",
                $"Hello,\n\n{P("message")}\n\nSee who opened the record and why in the patient's access log: {P("link")}"),
            "care.payment_mismatch" or "care.payment_unverified" => ($"Check an online payment at {P("clinic")}",
                $"Hello,\n\n{P("message")}\n\nPaystack reference: {P("reference")}\n\nOpen the bill: {P("link")}"),
            _ => (appName, string.Join("\n", n.Payload.Select(kv => $"{kv.Key}: {kv.Value}"))),
        };
        var html = Layout(WebUtility.HtmlEncode(text).Replace("\n", "<br>"));
        return new EmailMessage(n.Recipient, subject, html, text, SenderName(n));
    }

    /// <summary>
    /// A campaign (announcement) email: the markdown body in the branded layout, and a footer with the one-click unsubscribe link, which
    /// also goes in the List-Unsubscribe header.
    /// </summary>
    private static EmailMessage RenderCampaign(Notification n, string appName)
    {
        string P(string key) => n.Payload.GetValueOrDefault(key) ?? "";
        var unsubscribe = P("unsubscribe");
        var footer = $"You're getting this because you use {appName}. Emails about your account, sign-in and payments still come.";
        var text = $"{P("body")}\n\n--\n{footer}\nUnsubscribe from announcements: {unsubscribe}";
        var html = Layout(Saas.Application.Platform.CampaignMarkdown.ToHtml(P("body")) +
            "<hr style=\"border:none;border-top:1px solid #e5e7eb;margin:24px 0 12px\">" +
            $"<p style=\"margin:0;font-size:12px;color:#6b7280\">{WebUtility.HtmlEncode(footer)} " +
            $"<a href=\"{WebUtility.HtmlEncode(unsubscribe)}\" style=\"color:#6b7280\">Unsubscribe from announcements</a></p>");
        return new EmailMessage(n.Recipient, P("subject"), html, text, ListUnsubscribe: unsubscribe.Length > 0 ? unsubscribe : null);
    }

    /// <summary>
    /// Emails a business sends to its own customers, clients, parents or patients go out under the business's name.
    /// Everything else (sign-in, account, alerts to the business itself, marketplace) uses the platform name (null).
    /// </summary>
    public static string? SenderName(Notification n)
    {
        var key = n.TemplateKey switch
        {
            "invoice.sent" or "invoice.reminder" or "quote.sent" or "receipt" or "booking.confirmed" or "booking.reminder"
                or "team.invite" => "business",
            "school.guardian_invite" or "school.absent" or "school.results_published" or "school.receipt" or "school.fee_reminder"
                or "school.announcement" or "school.message" or "school.library_overdue" or "school.exeat_decision" => "school",
            "care.appointment_booked" or "care.appointment_changed" or "care.appointment_reminder" or "care.result_ready"
                or "care.summary_ready" or "care.bill_due" or "care.payment_received" or "care.patient_invite" => "clinic",
            _ => null,
        };
        if (key is null || n.Payload.GetValueOrDefault(key) is not { } name) return null;
        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); // no line breaks in a header
        if (name.Length == 0) return null;
        return name.Length > 70 ? name[..70].TrimEnd() : name;
    }
}

/// <summary>
/// Sends pending outbox notifications. Rows are claimed with FOR UPDATE SKIP LOCKED so several API
/// instances can run this safely. Failed sends are retried up to 5 times.
/// </summary>
public sealed class NotificationDispatcher(IServiceScopeFactory scopes, ILogger<NotificationDispatcher> logger)
    : BackgroundService
{
    private const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            try
            {
                await Saas.Infrastructure.Jobs.JobRuns.TrackAsync(scopes, "email", async () => { while (await SendBatchAsync(stoppingToken) > 0) { } }, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Notification dispatch failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> SendBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var replyTo = new Dictionary<Guid, string?>();
        var tenantProducts = new Dictionary<Guid, string?>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = await db.Notifications
            .FromSql($"SELECT * FROM notifications WHERE status = 'Pending' ORDER BY created_at LIMIT 20 FOR UPDATE SKIP LOCKED")
            .ToListAsync(ct);
        var demoTenants = new Dictionary<Guid, bool>();
        foreach (var n in batch)
        {
            if (await SuppressionAsync(db, n, demoTenants, ct) is { } why)
            {
                n.Status = NotificationStatus.Suppressed;
                n.Error = why;
                continue;
            }
            try
            {
                if (n.Channel != NotificationChannel.Email) throw new NotSupportedException($"{n.Channel} is not set up yet.");
                var brand = await BrandAsync(db, n, tenantProducts, ct);
                var message = EmailTemplates.Render(n, brand);
                if (message.FromName is not null && n.TenantId is { } tenantId)
                {
                    if (!replyTo.TryGetValue(tenantId, out var address))
                        replyTo[tenantId] = address = await BusinessReplyToAsync(db, tenantId, ct);
                    message = message with { ReplyTo = address };
                }
                // Platform emails (sign-in, account, alerts to the business) go out under the product's own name, not one fixed name.
                message = message with { FromName = message.FromName ?? brand };
                await sender.SendAsync(message, ct);
                n.Status = NotificationStatus.Sent;
                n.SentAt = DateTimeOffset.UtcNow;
                n.Error = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                n.Attempts++;
                n.Error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                if (n.Attempts >= MaxAttempts || ex is NotSupportedException) n.Status = NotificationStatus.Failed;
                logger.LogWarning(ex, "Notification {Id} failed (attempt {Attempts})", n.Id, n.Attempts);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Only report work done when something was sent, so a run of failures does not spin.
        return batch.Count(n => n.Status == NotificationStatus.Sent);
    }

    /// <summary>
    /// Why this email is deliberately not sent, or null to send it: the one place demo businesses are kept quiet. An address that can't
    /// receive mail (a <c>.invalid</c> domain, as on most demo parents and patients) gets nothing; a demo business
    /// (<see cref="Tenant.IsDemo"/>) gets only sign-in and account codes (<see cref="Saas.Application.Platform.DemoRules.AuthTemplates"/>).
    /// </summary>
    internal static async Task<string?> SuppressionAsync(AppDbContext db, Notification n, Dictionary<Guid, bool> demoTenants, CancellationToken ct)
    {
        if (Saas.Application.Platform.DemoRules.IsUndeliverable(n.Recipient)) return "Not sent: the address can't receive mail.";
        if (n.TenantId is not { } tenantId || Saas.Application.Platform.DemoRules.AuthTemplates.Contains(n.TemplateKey)) return null;
        if (!demoTenants.TryGetValue(tenantId, out var demo))
            demoTenants[tenantId] = demo = await db.Tenants.IgnoreQueryFilters().AsNoTracking().AnyAsync(t => t.Id == tenantId && t.IsDemo, ct);
        return demo ? "Not sent: demo business." : null;
    }

    /// <summary>
    /// The product name an email speaks in: the product it was queued for (the <c>product</c> payload key, set by sign-in, sign-up and
    /// password emails), else its business's product, else <see cref="Products.PlatformBrand"/> (admin console, several products).
    /// </summary>
    internal static async Task<string> BrandAsync(AppDbContext db, Notification n, Dictionary<Guid, string?> tenantProducts, CancellationToken ct)
    {
        if (n.Payload.GetValueOrDefault("product") is { Length: > 0 } product) return Products.Brand(product);
        if (n.TenantId is not { } tenantId) return Products.PlatformBrand;
        if (!tenantProducts.TryGetValue(tenantId, out var tenantProduct))
            tenantProducts[tenantId] = tenantProduct = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.Id == tenantId).Select(t => t.Product).FirstOrDefaultAsync(ct);
        return Products.Brand(tenantProduct);
    }

    /// <summary>
    /// Where a customer's reply to a business's email should go: the contact email the business set (InvoiceLink settings or the
    /// BookLink business page), otherwise the owner's account email. Runs outside a request, so tenant filters are bypassed explicitly.
    /// </summary>
    internal static async Task<string?> BusinessReplyToAsync(AppDbContext db, Guid tenantId, CancellationToken ct)
    {
        var contacts = new[]
        {
            await db.BusinessSettings.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == tenantId).Select(b => b.Email).FirstOrDefaultAsync(ct),
            await db.BookingBusinesses.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == tenantId).Select(b => b.Email).FirstOrDefaultAsync(ct),
            await db.Memberships.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.TenantId == tenantId && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active)
                .OrderBy(m => m.CreatedAt).Select(m => m.User!.Email).FirstOrDefaultAsync(ct),
        };
        return contacts.Select(c => c?.Trim()).FirstOrDefault(c => c is not null && c.Contains('@') && MimeKit.MailboxAddress.TryParse(c, out _));
    }
}
