namespace Saas.Domain.Core;

/// <summary>
/// A platform feature flag (Wave 4 admin console): turns a feature on without a deploy, for nobody, every business, a percentage of
/// businesses (a stable hash of the flag key and business id) or named businesses. Edited by super admins; read by the API through
/// the cached flags service and by the apps through <c>GET /api/me/flags</c>.
/// </summary>
public class FeatureFlag
{
    /// <summary>Lowercase letters, digits, dots and dashes; the primary key.</summary>
    public required string Key { get; set; }
    public string Description { get; set; } = "";
    public FeatureFlagState State { get; set; } = FeatureFlagState.Off;
    /// <summary>0-100; used when <see cref="State"/> is <see cref="FeatureFlagState.Percentage"/>.</summary>
    public int Percentage { get; set; }
    /// <summary>The businesses (tenant ids) it is on for when <see cref="State"/> is <see cref="FeatureFlagState.Named"/>.</summary>
    public List<Guid> BusinessIds { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

public enum FeatureFlagState { Off, All, Percentage, Named }
