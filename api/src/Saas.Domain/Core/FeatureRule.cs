namespace Saas.Domain.Core;

/// <summary>
/// The admin console's switch for one feature of the feature catalogue (<c>Saas.Application.Platform.FeatureCatalogue</c>): who has it.
/// No row means <see cref="FeatureRuleMode.Default"/> with no overrides (the feature follows the plans, as before the console had
/// switches). Precedence when the API decides: a user override, then a business override, then <see cref="Mode"/>. Edited by super
/// admins (audited); read by the API through a short cache.
/// </summary>
public class FeatureRule
{
    /// <summary>The catalogue key, e.g. <c>school.library</c>; the primary key.</summary>
    public required string Key { get; set; }
    public FeatureRuleMode Mode { get; set; } = FeatureRuleMode.Default;
    /// <summary>The plans it is on for when <see cref="Mode"/> is <see cref="FeatureRuleMode.Plans"/> (any plan of the feature's product).</summary>
    public List<Guid> PlanIds { get; set; } = [];
    /// <summary>Businesses (tenant ids) that have it whatever the mode says.</summary>
    public List<Guid> BusinessesOn { get; set; } = [];
    /// <summary>Businesses that don't have it whatever the mode says.</summary>
    public List<Guid> BusinessesOff { get; set; } = [];
    /// <summary>Users (in any business they work in) that have it whatever their business or the mode says.</summary>
    public List<Guid> UsersOn { get; set; } = [];
    /// <summary>Users that don't have it whatever their business or the mode says.</summary>
    public List<Guid> UsersOff { get; set; } = [];
    /// <summary>Why the switch is set this way, for the next admin.</summary>
    public string? Note { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>
/// Default: follows the plans (the plan's on/off limit for the feature, or the plan's feature membership). Off/On: for everyone.
/// Plans: on only for businesses whose current plan is one of <see cref="FeatureRule.PlanIds"/>.
/// </summary>
public enum FeatureRuleMode { Default, Off, On, Plans }
