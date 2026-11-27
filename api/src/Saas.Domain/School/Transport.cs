using Saas.Domain.Common;

namespace Saas.Domain.School;

/// <summary>A school bus: its name or plate, how many students it seats, and its driver.</summary>
[Audited]
public class SchoolBus : TenantEntity
{
    public required string Name { get; set; }
    public string? PlateNo { get; set; }
    public int Capacity { get; set; }
    public string? DriverName { get; set; }
    public string? DriverPhone { get; set; }
}

/// <summary>
/// A bus route. <see cref="FeeMinor"/> (kobo, per term, 0 for none) goes on the invoice of every student assigned to it for that term.
/// With a bus, the route can't take more students in a term than the bus seats.
/// </summary>
[Audited]
public class TransportRoute : TenantEntity
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    public long FeeMinor { get; set; }
    public Guid? BusId { get; set; }
}

/// <summary>A pick-up point on a route, in the order the bus reaches it, with the morning pick-up time.</summary>
[Audited]
public class TransportStop : TenantEntity
{
    public Guid RouteId { get; set; }
    public required string Name { get; set; }
    public int Order { get; set; }
    public TimeOnly? PickupTime { get; set; }
    public TimeOnly? DropOffTime { get; set; }
}

/// <summary>A student's route and stop for a term. One per student per term.</summary>
[Audited]
public class TransportAssignment : TenantEntity
{
    public Guid StudentId { get; set; }
    public Guid TermId { get; set; }
    public Guid RouteId { get; set; }
    public Guid StopId { get; set; }
}
