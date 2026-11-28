using Saas.Domain.Common;

namespace Saas.Domain.Core;

/// <summary>
/// Wave 4 multi-branch (SchoolLink and CareLink): one proprietor's businesses of one product grouped as branches. Every branch stays a
/// tenant of its own (its own students or patients, staff, fees and plan); the group only links them for the combined dashboard. The
/// group is managed from its head office, whose plan must include branches. Not a tenant row: it spans tenants.
/// </summary>
[Audited]
public class BranchGroup : Entity
{
    public required string Name { get; set; }
    /// <summary>The product every branch belongs to (school or care).</summary>
    public required string Product { get; set; }
    /// <summary>The proprietor who made the group. They must be an Owner of every branch they add.</summary>
    public Guid OwnerUserId { get; set; }
    /// <summary>The business the group was made from. Its plan's <c>branches</c> limit caps the group; it can't leave the group.</summary>
    public Guid HeadTenantId { get; set; }
}

/// <summary>One branch of a group. A business is a branch of at most one group (unique on <see cref="TenantId"/>).</summary>
[Audited]
public class BranchGroupMember : Entity
{
    public Guid GroupId { get; set; }
    public Guid TenantId { get; set; }
    public Guid AddedByUserId { get; set; }
}
