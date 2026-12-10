using Microsoft.AspNetCore.Identity;
using Saas.Domain.Core;

namespace Saas.Infrastructure.Auth;

/// <summary>
/// Security pass: refuses a new password that is too easy to guess. Checked wherever Identity checks a new password (sign-up, reset, change,
/// invites, student logins); existing passwords keep working. Refused: a password on the embedded list of common passwords (and stems), the
/// same with digits or symbols added before or after ("password123!", "2024football"), with simple symbol-for-letter swaps ("p@ssw0rd"), a run
/// along the keyboard or the digits, one or two characters repeated, or the account's own email address or its name part.
/// </summary>
public sealed class CommonPasswordValidator : IPasswordValidator<AppUser>
{
    public const string TooCommon = "This password is too common. Choose one that's harder to guess, such as three unrelated words.";
    public const string Code = "PasswordTooCommon";

    private static readonly Lazy<HashSet<string>> Common = new(Load);
    private static readonly char[] Padding = "0123456789!@#$%^&*()_-+=.,?~`'\" ".ToCharArray();
    private static readonly string[] Runs = ["`1234567890-=", "qwertyuiop[]", "asdfghjkl;'", "zxcvbnm,./", "abcdefghijklmnopqrstuvwxyz", "01234567890"];

    public Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password) =>
        Task.FromResult(IsCommon(password, user.Email)
            ? IdentityResult.Failed(new IdentityError { Code = Code, Description = TooCommon })
            : IdentityResult.Success);

    public static bool IsCommon(string? password, string? email = null)
    {
        var p = (password ?? "").Trim().ToLowerInvariant();
        if (p.Length == 0) return false;
        if (p.Distinct().Count() <= 2 || IsRun(p) || Common.Value.Contains(p)) return true;
        // The password without what was added around it, with and without symbol-for-letter swaps.
        var trimmed = p.Trim(Padding);
        foreach (var core in new[] { trimmed, Unleet(p), Unleet(trimmed), Unleet(p).Trim(Padding) })
            if (core.Length >= 3 && (Common.Value.Contains(core) || IsRun(core) || core.Distinct().Count() <= 2)) return true;
        if (email?.Trim().ToLowerInvariant() is { Length: > 0 } e)
        {
            var local = e.Split('@')[0];
            var core = p.Trim(Padding);
            if (p == e || core == e || (local.Length >= 4 && core == local.Trim(Padding))) return true;
        }
        return false;
    }

    /// <summary>A stretch of a keyboard row or the alphabet or digits, forwards or backwards.</summary>
    private static bool IsRun(string p)
    {
        if (p.Length < 4) return false;
        var reversed = new string(p.Reverse().ToArray());
        return Runs.Any(r => r.Contains(p, StringComparison.Ordinal) || r.Contains(reversed, StringComparison.Ordinal));
    }

    private static string Unleet(string p) => new(p.Select(c => c switch
    {
        '@' or '4' => 'a',
        '0' => 'o',
        '1' or '!' => 'i',
        '3' => 'e',
        '$' or '5' => 's',
        '7' => 't',
        _ => c,
    }).ToArray());

    private static HashSet<string> Load()
    {
        using var stream = typeof(CommonPasswordValidator).Assembly.GetManifestResourceStream("CommonPasswords.txt")
            ?? throw new InvalidOperationException("The common password list is not embedded.");
        using var reader = new StreamReader(stream);
        var set = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var word = line.Trim().ToLowerInvariant();
            if (word.Length > 0 && !word.StartsWith('#')) set.Add(word);
        }
        return set;
    }
}
