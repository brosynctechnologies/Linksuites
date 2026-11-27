using Saas.Application.Sms;
using Saas.Domain.Core;

namespace Saas.UnitTests;

public class SmsRulesTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(160, 1)]
    [InlineData(161, 2)]
    [InlineData(306, 2)]
    [InlineData(307, 3)]
    [InlineData(459, 3)]
    [InlineData(460, 4)]
    public void Gsm_text_is_160_for_one_page_then_153_a_page(int length, int pages)
    {
        var count = SmsRules.Count(new string('a', length));
        Assert.Equal(SmsEncoding.Gsm7, count.Encoding);
        Assert.Equal(pages, count.Pages);
    }

    [Fact]
    public void Gsm_extension_characters_take_two_units()
    {
        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, 160, 1), SmsRules.Count(new string('{', 80)));
        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, 162, 2), SmsRules.Count(new string('{', 81)));
        Assert.Equal(SmsEncoding.Gsm7, SmsRules.Count("Price ~ [10] | €5 ^ \\ }").Encoding);
        Assert.Equal(SmsEncoding.Gsm7, SmsRules.Count("Café Ñandu @ £5 è ü ß Δ").Encoding);
    }

    [Theory]
    [InlineData(70, 1)]
    [InlineData(71, 2)]
    [InlineData(134, 2)]
    [InlineData(135, 3)]
    public void Unicode_text_is_70_for_one_page_then_67_a_page(int length, int pages)
    {
        var text = "₦" + new string('a', length - 1);
        var count = SmsRules.Count(text);
        Assert.Equal(SmsEncoding.Ucs2, count.Encoding);
        Assert.Equal(length, count.Units);
        Assert.Equal(pages, count.Pages);
    }

    [Fact]
    public void An_emoji_counts_as_two_unicode_units()
    {
        var count = SmsRules.Count("Hi 😀");
        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 5, 1), count);
    }

    [Fact]
    public void Normalise_swaps_typographic_marks_for_plain_ones_so_the_text_stays_gsm()
    {
        var text = SmsRules.Normalize("It’s “Ada’s” turn – 10:00…\n  see\tyou ");
        Assert.Equal("It's \"Ada's\" turn - 10:00... see you", text);
        Assert.Equal(SmsEncoding.Gsm7, SmsRules.Count(text).Encoding);
    }

    [Fact]
    public void Fit_keeps_the_optional_tail_only_when_it_fits_one_page()
    {
        var main = new string('a', 100);
        Assert.Equal(main + " " + "short link", SmsRules.Fit(main, "short link"));
        Assert.Equal(main, SmsRules.Fit(main, new string('b', 60)));
        Assert.Equal(main, SmsRules.Fit(main, null));
        // A main part longer than the cap is cut to the cap.
        Assert.Equal(SmsRules.MaxPages, SmsRules.Count(SmsRules.Fit(new string('a', 2000), null)).Pages);
    }

    [Theory]
    [InlineData(20, 59, false)]
    [InlineData(21, 0, true)]
    [InlineData(23, 30, true)]
    [InlineData(0, 0, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    [InlineData(12, 0, false)]
    public void Quiet_hours_are_21_to_7_lagos(int hour, int minute, bool quiet)
    {
        var lagos = new DateTimeOffset(2026, 11, 21, hour, minute, 0, TimeSpan.FromHours(1));
        Assert.Equal(quiet, SmsRules.IsQuiet(lagos.ToUniversalTime()));
    }

    [Fact]
    public void Quiet_hours_end_at_the_next_7am_lagos()
    {
        var late = new DateTimeOffset(2026, 11, 21, 22, 15, 0, TimeSpan.FromHours(1));
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 7, 0, 0, TimeSpan.FromHours(1)), SmsRules.QuietEnds(late.ToUniversalTime()));
        var early = new DateTimeOffset(2026, 11, 22, 3, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 7, 0, 0, TimeSpan.FromHours(1)), SmsRules.QuietEnds(early.ToUniversalTime()));
        var day = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(day, SmsRules.QuietEnds(day.ToUniversalTime()));
    }

    [Fact]
    public void Each_product_offers_its_own_kinds_of_text()
    {
        Assert.Equal([SmsType.OrderUpdate], SmsRules.TypesFor("whatsapp-orders"));
        Assert.Equal([SmsType.AppointmentReminder], SmsRules.TypesFor("bookings"));
        Assert.Equal([SmsType.AppointmentReminder], SmsRules.TypesFor("care"));
        Assert.Equal([SmsType.AbsenceAlert], SmsRules.TypesFor("school"));
        Assert.Empty(SmsRules.TypesFor("invoices"));
    }

    [Fact]
    public void Cost_is_pages_times_the_page_price()
    {
        Assert.Equal(1_000, SmsRules.Cost(new string('a', 161), 500));
        Assert.Equal(500, SmsRules.Cost("hi", 500));
    }
}
