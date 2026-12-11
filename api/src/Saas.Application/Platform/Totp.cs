using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Saas.Application.Platform;

/// <summary>
/// Authenticator-app codes (RFC 6238: HMAC-SHA-1, 6 digits, 30-second steps), for the admin console's second sign-in step. These are the
/// defaults every authenticator app (Google, Microsoft, 1Password...) uses when a setup link names them.
/// </summary>
public static class Totp
{
    public const int Digits = 6;
    public const int StepSeconds = 30;
    /// <summary>160 bits, the HMAC-SHA-1 block-sized secret RFC 4226 recommends.</summary>
    public const int SecretBytes = 20;
    /// <summary>Steps either side of now that still count (a phone clock a little off, or a code typed as it turned over).</summary>
    public const int Window = 1;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static long Step(DateTimeOffset at) => at.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>The 6-digit code for <paramref name="step"/> (RFC 4226 HOTP with the step as the counter).</summary>
    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> mac = stackalloc byte[20];
        HMACSHA1.HashData(secret, counter, mac);
        var offset = mac[^1] & 0x0F;
        var binary = BinaryPrimitives.ReadInt32BigEndian(mac.Slice(offset, 4)) & 0x7FFF_FFFF;
        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>
    /// The step <paramref name="code"/> belongs to, within <see cref="Window"/> steps of <paramref name="now"/>, or null. Every step in the window
    /// is checked (fixed-time compares), so the answer takes the same time whichever step matched. The caller must refuse a step at or
    /// before the last one used, so a code works once.
    /// </summary>
    public static long? Match(byte[] secret, string code, DateTimeOffset now)
    {
        if (code.Length != Digits || !code.All(char.IsAsciiDigit)) return null;
        var typed = Encoding.ASCII.GetBytes(code);
        var current = Step(now);
        long? matched = null;
        for (var step = current - Window; step <= current + Window; step++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), typed)) matched = step;
        return matched;
    }

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    /// <summary>RFC 4648 base32 without padding (what authenticator apps take as the typed-in key).</summary>
    public static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    /// <summary>Base32 back to bytes; spaces, dashes, padding and case are ignored. Throws <see cref="FormatException"/> on other characters.</summary>
    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            if (c is ' ' or '-' or '=') continue;
            var value = Alphabet.IndexOf(char.ToUpperInvariant(c));
            if (value < 0) throw new FormatException("Not a base32 key.");
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. bytes];
    }

    /// <summary>The <c>otpauth://</c> link an authenticator app reads from the QR code (Key Uri Format).</summary>
    public static string SetupUri(string issuer, string account, string secretBase32)
    {
        var i = Uri.EscapeDataString(issuer);
        return $"otpauth://totp/{i}:{Uri.EscapeDataString(account)}?secret={secretBase32}&issuer={i}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }
}

/// <summary>The time authenticator codes are checked against (tests give it a fixed clock; everything else uses the server's).</summary>
public sealed class TotpClock(TimeProvider time)
{
    public DateTimeOffset Now => time.GetUtcNow();
}
