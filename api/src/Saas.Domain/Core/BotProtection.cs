namespace Saas.Domain.Core;

/// <summary>
/// The admin console's "Bot protection" (Cloudflare Turnstile): one settings row. The secret key is entered by a super admin, stored
/// encrypted with the platform's data-protection key and never returned by any API.
/// </summary>
public class PlatformBotProtectionSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public bool Enabled { get; set; }
    /// <summary>The widget's public site key (rendered in the web apps).</summary>
    public string? SiteKey { get; set; }
    /// <summary>The widget's secret key, encrypted with <c>ISecretProtector</c>.</summary>
    public string? SecretKeyProtected { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
