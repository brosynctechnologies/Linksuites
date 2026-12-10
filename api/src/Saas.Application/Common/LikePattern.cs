namespace Saas.Application.Common;

/// <summary>
/// LIKE patterns from search text typed by users: %, _ and the escape character match themselves, so "%" doesn't list everything and
/// "a_b" doesn't match "axb". Use with <c>EF.Functions.Like(column, pattern, LikePattern.Escape)</c>.
/// </summary>
public static class LikePattern
{
    public const string Escape = "\\";

    /// <summary>The text with its LIKE wildcards escaped (no % added).</summary>
    public static string Literal(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>"%text%" with the text's own wildcards escaped: rows containing the text.</summary>
    public static string Contains(string text) => $"%{Literal(text)}%";
}
