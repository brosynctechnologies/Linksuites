using Saas.Domain.Common;

namespace Saas.Domain.School;

/// <summary>A boarding house. <see cref="FeeMinor"/> (kobo, per term, 0 for none) goes on the invoice of each student with a bed in it that term.</summary>
[Audited]
public class Hostel : TenantEntity
{
    public required string Name { get; set; }
    /// <summary>Optional: who the house is for ("Girls", "Boys"); shown only, not enforced.</summary>
    public string? Gender { get; set; }
    public long FeeMinor { get; set; }
}

[Audited]
public class HostelRoom : TenantEntity
{
    public Guid HostelId { get; set; }
    public required string Name { get; set; }
}

[Audited]
public class HostelBed : TenantEntity
{
    public Guid RoomId { get; set; }
    public required string Label { get; set; }
}

/// <summary>
/// A student's bed for a term. Unique per bed and term and per student and term, so two allocations at once can't put two students in
/// one bed or one student in two beds.
/// </summary>
[Audited]
public class BedAllocation : TenantEntity
{
    public Guid BedId { get; set; }
    public Guid StudentId { get; set; }
    public Guid TermId { get; set; }
}

public enum ExeatStatus { Pending, Approved, Declined, Cancelled }

/// <summary>A boarder's request to leave school between two times, from a parent or a member of staff, decided by a house master.</summary>
[Audited]
public class ExeatRequest : TenantEntity
{
    public Guid StudentId { get; set; }
    public DateTimeOffset LeaveAt { get; set; }
    public DateTimeOffset ReturnAt { get; set; }
    public required string Reason { get; set; }
    public ExeatStatus Status { get; set; }
    public Guid RequestedByUserId { get; set; }
    public bool ByParent { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
}
