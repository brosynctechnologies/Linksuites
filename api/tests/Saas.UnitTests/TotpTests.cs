using System.Text;
using Saas.Application.Platform;

namespace Saas.UnitTests;

/// <summary>Authenticator-app codes for the admin console: RFC 6238 (SHA-1, 6 digits, 30-second steps).</summary>
public sealed class TotpTests
{
    /// <summary>The RFC 6238 appendix B secret for SHA-1: the ASCII bytes of "12345678901234567890".</summary>
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    /// <summary>RFC 6238 appendix B, SHA-1 rows; the RFC prints 8 digits, an authenticator app shows the last 6.</summary>
    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Codes_match_the_rfc_6238_test_vectors(long unixSeconds, string expected)
    {
        var step = Totp.Step(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));
        Assert.Equal(expected, Totp.Code(RfcSecret, step));
    }

    [Fact]
    public void Steps_are_thirty_seconds() =>
        Assert.Equal((0L, 0L, 1L, 37037037L), (Totp.Step(DateTimeOffset.FromUnixTimeSeconds(0)), Totp.Step(DateTimeOffset.FromUnixTimeSeconds(29)),
            Totp.Step(DateTimeOffset.FromUnixTimeSeconds(30)), Totp.Step(DateTimeOffset.FromUnixTimeSeconds(1111111111))));

    [Fact]
    public void A_code_is_accepted_one_step_either_side_and_no_further()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111111);
        var step = Totp.Step(now);
        Assert.Equal(step, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step), now));
        Assert.Equal(step - 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 1), now));
        Assert.Equal(step + 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 1), now));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 2), now));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 2), now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    [InlineData(" 28 70 ")]
    public void Malformed_codes_never_match(string code) => Assert.Null(Totp.Match(RfcSecret, code, DateTimeOffset.FromUnixTimeSeconds(59)));

    [Fact]
    public void Base32_round_trips_and_matches_the_rfc_4648_alphabet()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ToBase32(RfcSecret));
        Assert.Equal(RfcSecret, Totp.FromBase32("gezd gnbv gy3t qojq gezd gnbv gy3t qojq"));
        var secret = Totp.NewSecret();
        Assert.Equal(Totp.SecretBytes, secret.Length);
        Assert.Equal(secret, Totp.FromBase32(Totp.ToBase32(secret)));
    }

    [Fact]
    public void The_setup_link_names_the_issuer_and_account()
    {
        var uri = Totp.SetupUri("LinkSuite Admin", "ada+ops@example.com", "GEZDGNBVGY3TQOJQ");
        Assert.Equal("otpauth://totp/LinkSuite%20Admin:ada%2Bops%40example.com?secret=GEZDGNBVGY3TQOJQ&issuer=LinkSuite%20Admin&algorithm=SHA1&digits=6&period=30", uri);
    }
}
