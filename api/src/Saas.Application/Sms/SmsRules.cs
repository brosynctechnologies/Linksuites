using System.Text;
using Saas.Application.Billing;
using Saas.Domain.Core;

namespace Saas.Application.Sms;

public enum SmsEncoding { Gsm7, Ucs2 }

/// <summary>How a text is sent: its encoding, its length in that encoding's units, and how many pages (billed parts) it takes.</summary>
public sealed record SmsCount(SmsEncoding Encoding, int Units, int Pages);

/// <summary>
/// Pure SMS rules: page counting (GSM-7 vs UCS-2), the plain-text clean-up that keeps texts in GSM-7, the quiet hours, and which kinds of
/// text each product offers.
/// </summary>
public static class SmsRules
{
    /// <summary>No text is longer than this many pages; longer ones are cut.</summary>
    public const int MaxPages = 3;

    /// <summary>Non-urgent texts wait from 21:00 to 07:00 Lagos time (UTC+1 all year).</summary>
    public static readonly TimeSpan LagosOffset = TimeSpan.FromHours(1);
    public const int QuietFromHour = 21;
    public const int QuietUntilHour = 7;

    // The GSM 03.38 basic character set (one septet each) and its extension table (an escape plus one septet: two units).
    private const string Basic = "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
    private const string Extension = "^{}\\[~]|€\f";
    private static readonly HashSet<char> BasicSet = [.. Basic];
    private static readonly HashSet<char> ExtensionSet = [.. Extension];

    public static SmsCount Count(string text)
    {
        var septets = 0;
        foreach (var c in text)
        {
            if (BasicSet.Contains(c)) septets++;
            else if (ExtensionSet.Contains(c)) septets += 2;
            else
            {
                // UTF-16 code units: a character outside the basic plane (an emoji) is two.
                var units = text.Length;
                return new SmsCount(SmsEncoding.Ucs2, units, units <= 70 ? 1 : (units + 66) / 67);
            }
        }
        return new SmsCount(SmsEncoding.Gsm7, septets, septets <= 160 ? 1 : (septets + 152) / 153);
    }

    public static long Cost(string text, long pricePerPageMinor) => Count(text).Pages * pricePerPageMinor;

    /// <summary>
    /// Plain marks for typographic ones (curly quotes, dashes, the ellipsis, non-breaking spaces), and all whitespace collapsed to single
    /// spaces, so a business or person's name typed on a phone doesn't turn a one-page text into a three-page Unicode one.
    /// </summary>
    public static string Normalize(string text)
    {
        var b = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            var mapped = c switch
            {
                '‘' or '’' or '‚' or '′' or '`' => "'",
                '“' or '”' or '„' or '″' => "\"",
                '–' or '—' or '−' => "-",
                '…' => "...",
                _ => null,
            };
            if (mapped is null && char.IsWhiteSpace(c))
            {
                space = b.Length > 0;
                continue;
            }
            if (space) b.Append(' ');
            space = false;
            if (mapped is not null) b.Append(mapped);
            else b.Append(c);
        }
        return b.ToString();
    }

    /// <summary>
    /// <paramref name="main"/> with <paramref name="tail"/> (a link, say) after it when both fit one page; else <paramref name="main"/> alone,
    /// cut to <see cref="MaxPages"/> pages.
    /// </summary>
    public static string Fit(string main, string? tail)
    {
        main = Normalize(main);
        if (!string.IsNullOrWhiteSpace(tail))
        {
            var both = $"{main} {Normalize(tail)}";
            if (Count(both).Pages == 1) return both;
        }
        if (Count(main).Pages <= MaxPages) return main;
        var cut = main;
        while (cut.Length > 0 && Count(cut + "...").Pages > MaxPages) cut = cut[..^Math.Max(1, (cut.Length - 1) / 20)];
        return cut.TrimEnd() + "...";
    }

    public static bool IsQuiet(DateTimeOffset now)
    {
        var hour = now.ToOffset(LagosOffset).Hour;
        return hour >= QuietFromHour || hour < QuietUntilHour;
    }

    /// <summary>When a non-urgent text queued at <paramref name="now"/> may go: now, or the next 07:00 Lagos.</summary>
    public static DateTimeOffset QuietEnds(DateTimeOffset now)
    {
        if (!IsQuiet(now)) return now.ToUniversalTime();
        var local = now.ToOffset(LagosOffset);
        var day = local.Hour >= QuietFromHour ? local.Date.AddDays(1) : local.Date;
        return new DateTimeOffset(day.AddHours(QuietUntilHour), LagosOffset).ToUniversalTime();
    }

    /// <summary>The kinds of text a business on <paramref name="product"/> can switch on.</summary>
    public static IReadOnlyList<SmsType> TypesFor(string? product) => product switch
    {
        Products.WhatsAppOrders => [SmsType.OrderUpdate],
        Products.Bookings or Products.Care => [SmsType.AppointmentReminder],
        Products.School => [SmsType.AbsenceAlert],
        _ => [],
    };

    /// <summary>The SMS settings page in the product's web app (where the owner buys credit and the payment returns to).</summary>
    public static string SettingsPath(string? product) => product == Products.WhatsAppOrders ? "/dashboard/settings/sms" : "/app/settings/sms";

    public static string Label(SmsType type) => type switch
    {
        SmsType.AppointmentReminder => "Appointment reminders",
        SmsType.AbsenceAlert => "Absence alerts to parents",
        SmsType.OrderUpdate => "Order status updates to customers",
        SmsType.PhoneCode => "Phone confirmation codes",
        _ => "Sign-in codes",
    };

    public static bool IsOn(SmsAccount account, SmsType type) => type switch
    {
        SmsType.AppointmentReminder => account.AppointmentReminders,
        SmsType.AbsenceAlert => account.AbsenceAlerts,
        SmsType.OrderUpdate => account.OrderUpdates,
        _ => false,
    };
}
