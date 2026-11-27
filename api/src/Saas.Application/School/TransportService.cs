using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.School;

namespace Saas.Application.School;

public sealed record SchoolBusDto(Guid Id, string Name, string? PlateNo, int Capacity, string? DriverName, string? DriverPhone);
public sealed record SaveBusRequest(string? Name, string? PlateNo, int Capacity, string? DriverName, string? DriverPhone);
public sealed record TransportStopDto(Guid Id, string Name, int Order, string? PickupTime, string? DropOffTime, int Students);
/// <summary>A stop to keep (with its id) or add (without). Times are "HH:mm".</summary>
public sealed record TransportStopInput(Guid? Id, string? Name, string? PickupTime, string? DropOffTime);
public sealed record SaveRouteRequest(string? Name, string? Description, long FeeMinor, Guid? BusId, IReadOnlyList<TransportStopInput>? Stops);
/// <summary><c>Assigned</c> counts the students on the route in <c>TermId</c>; <c>Capacity</c> is the bus's seats (null with no bus).</summary>
public sealed record TransportRouteDto(
    Guid Id, string Name, string? Description, long FeeMinor, Guid? BusId, string? BusName, int? Capacity, Guid TermId, int Assigned, IReadOnlyList<TransportStopDto> Stops);
public sealed record AssignTransportRequest(Guid? TermId, Guid RouteId, Guid StopId);
public sealed record TransportAssignmentDto(
    Guid StudentId, string StudentName, string AdmissionNo, string? ClassName, Guid TermId, Guid RouteId, string RouteName, Guid StopId, string StopName);
/// <summary>A child's route for the current term, as the parent portal shows it.</summary>
public sealed record ChildTransportDto(
    string TermName, string Route, string Stop, string? PickupTime, string? DropOffTime, string? Bus, string? PlateNo, string? DriverName, string? DriverPhone, long FeeMinor);

/// <summary>One day's manifest for one route: who to pick up at each stop.</summary>
public sealed record ManifestData(string SchoolName, string RouteName, string? BusLine, string? DriverLine, string DateLine, string TermName, IReadOnlyList<ManifestStop> Stops, bool ShowBranding);
public sealed record ManifestStop(string Name, string? PickupTime, IReadOnlyList<ManifestRider> Riders);
public sealed record ManifestRider(string Name, string ClassName, string? GuardianPhone);

/// <summary>
/// School transport: buses (with seats), routes with their stops and a fee per term, and each student's route and stop per term.
/// The route's fee goes on the student's invoice for that term under the SchoolLink-managed "Transport" item. A route with a bus
/// can't take more students in a term than the bus seats: assignments run under one per-school lock, so two at once can't overfill it.
/// Leadership runs it (the routes are on the admin policy); parents see their own child's route and stop.
/// </summary>
public sealed class TransportService(IAppDbContext db, ITenantContext tenant, ParentAccess parents, FeeService fees, IDbErrors dbErrors, ISchoolPdf pdf, TimeProvider clock)
{
    public const long MaxFeeMinor = 100_000_000_00; // ₦100,000,000
    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();
    private DateOnly Today => SchoolCalendar.Today(clock.GetUtcNow());

    // ---------- Buses ----------

    public async Task<IReadOnlyList<SchoolBusDto>> ListBusesAsync(CancellationToken ct) =>
        await db.SchoolBuses.AsNoTracking().OrderBy(b => b.Name).Select(b => new SchoolBusDto(b.Id, b.Name, b.PlateNo, b.Capacity, b.DriverName, b.DriverPhone)).ToListAsync(ct);

    public async Task<SchoolBusDto> CreateBusAsync(SaveBusRequest r, CancellationToken ct)
    {
        var bus = new SchoolBus { TenantId = TenantId, Name = "" };
        Apply(bus, r);
        db.SchoolBuses.Add(bus);
        await db.SaveChangesAsync(ct);
        return ToDto(bus);
    }

    public async Task<SchoolBusDto> UpdateBusAsync(Guid id, SaveBusRequest r, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var bus = await db.SchoolBuses.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Bus");
        Apply(bus, r);
        var termId = await CurrentTermIdAsync(ct);
        var busiest = await db.TransportRoutes.Where(x => x.BusId == id)
            .Select(x => db.TransportAssignments.Count(a => a.RouteId == x.Id && a.TermId == termId)).OrderByDescending(n => n).FirstOrDefaultAsync(ct);
        if (busiest > bus.Capacity)
            throw BadRequestException.Field("capacity", $"A route on this bus has {busiest} students this term. Move some first, or use more seats.");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(bus);
    }

    public async Task DeleteBusAsync(Guid id, CancellationToken ct)
    {
        var bus = await db.SchoolBuses.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Bus");
        db.SchoolBuses.Remove(bus); // its routes keep running without a bus
        await db.SaveChangesAsync(ct);
    }

    private static void Apply(SchoolBus bus, SaveBusRequest r)
    {
        bus.Name = Text.Clean(r.Name, 80, "name", "the bus name") ?? throw BadRequestException.Field("name", "Enter a name for the bus, such as Bus 1.");
        bus.PlateNo = Text.Clean(r.PlateNo, 20, "plateNo", "the plate number");
        if (r.Capacity < 1 || r.Capacity > 200) throw BadRequestException.Field("capacity", "Enter the seats, from 1 to 200.");
        bus.Capacity = r.Capacity;
        bus.DriverName = Text.Clean(r.DriverName, 120, "driverName", "the driver's name");
        bus.DriverPhone = Text.Clean(r.DriverPhone, 30, "driverPhone", "the driver's phone");
    }

    private static SchoolBusDto ToDto(SchoolBus b) => new(b.Id, b.Name, b.PlateNo, b.Capacity, b.DriverName, b.DriverPhone);

    // ---------- Routes and stops ----------

    public async Task<IReadOnlyList<TransportRouteDto>> ListRoutesAsync(Guid? termId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        var routes = await db.TransportRoutes.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var result = new List<TransportRouteDto>();
        foreach (var r in routes) result.Add(await RouteDtoAsync(r, term.Id, ct));
        return result;
    }

    public async Task<TransportRouteDto> CreateRouteAsync(SaveRouteRequest r, CancellationToken ct)
    {
        var route = new TransportRoute { TenantId = TenantId, Name = "" };
        await ApplyAsync(route, r, ct);
        await EnsureNameFreeAsync(route.Name, null, ct);
        db.TransportRoutes.Add(route);
        var order = 1;
        foreach (var s in CleanStops(r.Stops))
            db.TransportStops.Add(new TransportStop { TenantId = TenantId, RouteId = route.Id, Name = s.Name, Order = order++, PickupTime = s.Pickup, DropOffTime = s.DropOff });
        await SaveRouteAsync(ct);
        return await RouteDtoAsync(route, (await TermAsync(null, ct)).Id, ct);
    }

    /// <summary>Saves the route and its stops (the stops sent, in order; a stop left out is removed, refused while students use it).
    /// A new fee is put on this term's invoices of the students on the route.</summary>
    public async Task<TransportRouteDto> UpdateRouteAsync(Guid id, SaveRouteRequest r, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var route = await db.TransportRoutes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Route");
        var oldFee = route.FeeMinor;
        await ApplyAsync(route, r, ct);
        await EnsureNameFreeAsync(route.Name, id, ct);
        var termId = await CurrentTermIdAsync(ct);
        if (route.BusId is { } busId)
        {
            var seats = await db.SchoolBuses.Where(b => b.Id == busId).Select(b => b.Capacity).FirstAsync(ct);
            var assigned = await db.TransportAssignments.CountAsync(a => a.RouteId == id && a.TermId == termId, ct);
            if (assigned > seats) throw BadRequestException.Field("busId", $"This route has {assigned} students this term, more than that bus seats ({seats}).");
        }

        var stops = await db.TransportStops.Where(s => s.RouteId == id).ToListAsync(ct);
        var wanted = CleanStops(r.Stops);
        foreach (var gone in stops.Where(s => wanted.All(w => w.Id != s.Id)))
        {
            if (await db.TransportAssignments.AnyAsync(a => a.StopId == gone.Id, ct))
                throw new ConflictException($"Students are assigned to the stop {gone.Name}. Move them to another stop first.", "stop_in_use");
            db.TransportStops.Remove(gone);
        }
        var order = 1;
        foreach (var w in wanted)
        {
            var stop = w.Id is { } sid ? stops.FirstOrDefault(s => s.Id == sid) ?? throw BadRequestException.Field("stops", "One of the stops no longer exists. Reload and try again.") : null;
            if (stop is null)
            {
                stop = new TransportStop { TenantId = TenantId, RouteId = id, Name = w.Name };
                db.TransportStops.Add(stop);
            }
            stop.Name = w.Name;
            stop.Order = order++;
            stop.PickupTime = w.Pickup;
            stop.DropOffTime = w.DropOff;
        }
        await SaveRouteAsync(ct);
        if (route.FeeMinor != oldFee && termId is { } current)
            foreach (var studentId in await db.TransportAssignments.Where(a => a.RouteId == id && a.TermId == current).Select(a => a.StudentId).ToListAsync(ct))
                await fees.SyncExtrasAsync(studentId, current, ct);
        await tx.CommitAsync(ct);
        return await RouteDtoAsync(route, (await TermAsync(null, ct)).Id, ct);
    }

    public async Task DeleteRouteAsync(Guid id, CancellationToken ct)
    {
        var route = await db.TransportRoutes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Route");
        if (await db.TransportAssignments.AnyAsync(a => a.RouteId == id, ct))
            throw new ConflictException("Students have been assigned to this route, so it can't be deleted.", "route_in_use");
        db.TransportRoutes.Remove(route);
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyAsync(TransportRoute route, SaveRouteRequest r, CancellationToken ct)
    {
        route.Name = Text.Clean(r.Name, 80, "name", "the route name") ?? throw BadRequestException.Field("name", "Enter a name for the route.");
        route.Description = Text.Clean(r.Description, 300, "description", "the description");
        if (r.FeeMinor < 0 || r.FeeMinor > MaxFeeMinor) throw BadRequestException.Field("feeMinor", "Enter the fee per term in kobo, 0 for none.");
        route.FeeMinor = r.FeeMinor;
        if (r.BusId is { } busId && !await db.SchoolBuses.AnyAsync(b => b.Id == busId, ct)) throw BadRequestException.Field("busId", "Choose a bus of this school.");
        route.BusId = r.BusId;
    }

    private sealed record CleanStop(Guid? Id, string Name, TimeOnly? Pickup, TimeOnly? DropOff);

    private static List<CleanStop> CleanStops(IReadOnlyList<TransportStopInput>? stops)
    {
        var list = stops ?? [];
        if (list.Count == 0) throw BadRequestException.Field("stops", "Add at least one stop.");
        if (list.Count > 60) throw BadRequestException.Field("stops", "Use at most 60 stops on a route.");
        if (list.Where(s => s.Id is not null).GroupBy(s => s.Id).Any(g => g.Count() > 1)) throw BadRequestException.Field("stops", "Each stop can appear once.");
        return list.Select(s => new CleanStop(s.Id,
            Text.Clean(s.Name, 80, "stops", "a stop name") ?? throw BadRequestException.Field("stops", "Give every stop a name."),
            Time(s.PickupTime), Time(s.DropOffTime))).ToList();
    }

    private static TimeOnly? Time(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return TimeOnly.TryParseExact(text.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : throw BadRequestException.Field("stops", "Write stop times as 07:15.");
    }

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        if (await db.TransportRoutes.AnyAsync(r => r.Id != except && r.Name.ToLower() == name.ToLower(), ct))
            throw new ConflictException("Another route has that name.", "duplicate_route");
    }

    private async Task SaveRouteAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException("Another route has that name.", "duplicate_route"); }
    }

    private async Task<TransportRouteDto> RouteDtoAsync(TransportRoute r, Guid termId, CancellationToken ct)
    {
        var bus = r.BusId is { } busId ? await db.SchoolBuses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct) : null;
        var stops = await db.TransportStops.AsNoTracking().Where(s => s.RouteId == r.Id).OrderBy(s => s.Order)
            .Select(s => new TransportStopDto(s.Id, s.Name, s.Order, s.PickupTime == null ? null : s.PickupTime.Value.ToString("HH:mm"),
                s.DropOffTime == null ? null : s.DropOffTime.Value.ToString("HH:mm"),
                db.TransportAssignments.Count(a => a.StopId == s.Id && a.TermId == termId))).ToListAsync(ct);
        return new TransportRouteDto(r.Id, r.Name, r.Description, r.FeeMinor, r.BusId, bus?.Name, bus?.Capacity, termId, stops.Sum(s => s.Students), stops);
    }

    // ---------- Assignments ----------

    public async Task<IReadOnlyList<TransportAssignmentDto>> ListAssignmentsAsync(Guid? termId, Guid? routeId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        var rows = from a in db.TransportAssignments.AsNoTracking()
                   where a.TermId == term.Id && (routeId == null || a.RouteId == routeId)
                   join s in db.Students on a.StudentId equals s.Id
                   join r in db.TransportRoutes on a.RouteId equals r.Id
                   join st in db.TransportStops on a.StopId equals st.Id
                   orderby r.Name, st.Order, s.LastName, s.FirstName
                   select new
                   {
                       a, s.FirstName, s.MiddleName, s.LastName, s.AdmissionNo, Route = r.Name, Stop = st.Name,
                       ClassName = db.Enrolments.Where(e => e.StudentId == s.Id && e.SessionId == term.SessionId)
                           .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => c.Name).FirstOrDefault(),
                   };
        return (await rows.ToListAsync(ct)).Select(x => new TransportAssignmentDto(x.a.StudentId, ParentAccess.FullName(x.FirstName, x.MiddleName, x.LastName),
            x.AdmissionNo, x.ClassName, x.a.TermId, x.a.RouteId, x.Route, x.a.StopId, x.Stop)).ToList();
    }

    /// <summary>
    /// Puts the student on a route and stop for the term (the current one by default), or moves them. Refused when the route's bus is
    /// full for the term. Runs under the per-school transport lock, so two assignments at once can't overfill a bus; the route fee is then
    /// put on the student's invoice for the term in the same transaction.
    /// </summary>
    public async Task<TransportAssignmentDto> AssignAsync(Guid studentId, AssignTransportRequest r, CancellationToken ct)
    {
        var term = await TermAsync(r.TermId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        if (!await db.Students.AnyAsync(s => s.Id == studentId && s.Status == StudentStatus.Active, ct)) throw new NotFoundException("Student");
        if (!await db.Enrolments.AnyAsync(e => e.StudentId == studentId && e.SessionId == term.SessionId, ct))
            throw BadRequestException.Field("termId", "This student has no class in that term's session.");
        var route = await db.TransportRoutes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.RouteId, ct) ?? throw BadRequestException.Field("routeId", "Choose a route of this school.");
        if (!await db.TransportStops.AnyAsync(s => s.Id == r.StopId && s.RouteId == route.Id, ct)) throw BadRequestException.Field("stopId", "Choose a stop on that route.");

        var existing = await db.TransportAssignments.FirstOrDefaultAsync(a => a.StudentId == studentId && a.TermId == term.Id, ct);
        if (route.BusId is { } busId && existing?.RouteId != route.Id)
        {
            var seats = await db.SchoolBuses.Where(b => b.Id == busId).Select(b => b.Capacity).FirstAsync(ct);
            var taken = await db.TransportAssignments.CountAsync(a => a.RouteId == route.Id && a.TermId == term.Id, ct);
            if (taken >= seats) throw new ConflictException($"{route.Name} is full for this term: its bus seats {seats}.", "route_full");
        }
        if (existing is null)
            db.TransportAssignments.Add(existing = new TransportAssignment { TenantId = TenantId, StudentId = studentId, TermId = term.Id, RouteId = route.Id, StopId = r.StopId });
        else
        {
            existing.RouteId = route.Id;
            existing.StopId = r.StopId;
        }
        await db.SaveChangesAsync(ct);
        await fees.SyncExtrasAsync(studentId, term.Id, ct);
        await tx.CommitAsync(ct);
        return (await ListAssignmentsAsync(term.Id, route.Id, ct)).First(a => a.StudentId == studentId);
    }

    /// <summary>Takes the student off transport for the term; the transport charge leaves the term's invoice.</summary>
    public async Task UnassignAsync(Guid studentId, Guid? termId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var existing = await db.TransportAssignments.FirstOrDefaultAsync(a => a.StudentId == studentId && a.TermId == term.Id, ct)
            ?? throw new NotFoundException("Transport assignment");
        db.TransportAssignments.Remove(existing);
        await db.SaveChangesAsync(ct);
        await fees.SyncExtrasAsync(studentId, term.Id, ct);
        await tx.CommitAsync(ct);
    }

    // ---------- Manifest ----------

    /// <summary>The day's manifest for a route (today by default): each stop in order with its students, class and guardian phone.</summary>
    public async Task<byte[]> ManifestPdfAsync(Guid routeId, DateOnly? date, CancellationToken ct)
    {
        var day = date ?? Today;
        var route = await db.TransportRoutes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == routeId, ct) ?? throw new NotFoundException("Route");
        var term = await db.Terms.AsNoTracking().Where(t => t.StartDate <= day && t.EndDate >= day).FirstOrDefaultAsync(ct) ?? await TermAsync(null, ct);
        var bus = route.BusId is { } busId ? await db.SchoolBuses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct) : null;
        var stops = await db.TransportStops.AsNoTracking().Where(s => s.RouteId == routeId).OrderBy(s => s.Order).ToListAsync(ct);
        var riders = await (from a in db.TransportAssignments.AsNoTracking()
                            where a.RouteId == routeId && a.TermId == term.Id
                            join s in db.Students on a.StudentId equals s.Id
                            where s.Status == StudentStatus.Active
                            orderby s.LastName, s.FirstName
                            select new
                            {
                                a.StopId, s.FirstName, s.MiddleName, s.LastName,
                                ClassName = db.Enrolments.Where(e => e.StudentId == s.Id && e.SessionId == term.SessionId)
                                    .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => c.Name).FirstOrDefault(),
                                Phone = db.StudentGuardians.Where(l => l.StudentId == s.Id).OrderByDescending(l => l.IsPrimary).ThenBy(l => l.CreatedAt)
                                    .Join(db.Guardians, l => l.GuardianId, g => g.Id, (l, g) => g.Phone).FirstOrDefault(),
                            }).ToListAsync(ct);
        var profile = await db.SchoolProfiles.AsNoTracking().FirstOrDefaultAsync(ct);
        var data = new ManifestData(
            profile?.Name ?? "School", route.Name,
            bus is null ? null : $"{bus.Name}{(bus.PlateNo is null ? "" : $" ({bus.PlateNo})")}, {bus.Capacity} seats",
            bus?.DriverName is null && bus?.DriverPhone is null ? null : $"Driver: {string.Join(", ", new[] { bus!.DriverName, bus.DriverPhone }.Where(x => x is not null))}",
            day.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture), term.Name,
            stops.Select(s => new ManifestStop(s.Name, s.PickupTime?.ToString("HH:mm"),
                riders.Where(x => x.StopId == s.Id).Select(x => new ManifestRider(ParentAccess.FullName(x.FirstName, x.MiddleName, x.LastName), x.ClassName ?? "", x.Phone)).ToList())).ToList(),
            ShowBranding: true);
        return await pdf.ManifestAsync(data, ct);
    }

    // ---------- Parents ----------

    /// <summary>The child's route and stop for the current term, or null when the child doesn't use school transport.</summary>
    public async Task<ChildTransportDto?> ForChildAsync(Guid studentId, CancellationToken ct)
    {
        await parents.RequireChildAsync(studentId, ct);
        var term = await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.IsCurrent, ct);
        if (term is null) return null;
        var row = await (from a in db.TransportAssignments.AsNoTracking()
                         where a.StudentId == studentId && a.TermId == term.Id
                         join r in db.TransportRoutes on a.RouteId equals r.Id
                         join s in db.TransportStops on a.StopId equals s.Id
                         select new { Route = r, Stop = s }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var bus = row.Route.BusId is { } busId ? await db.SchoolBuses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct) : null;
        return new ChildTransportDto(term.Name, row.Route.Name, row.Stop.Name, row.Stop.PickupTime?.ToString("HH:mm"), row.Stop.DropOffTime?.ToString("HH:mm"),
            bus?.Name, bus?.PlateNo, bus?.DriverName, bus?.DriverPhone, row.Route.FeeMinor);
    }

    // ---------- Shared ----------

    internal static long LockKey(Guid tenantId) => BitConverter.ToInt64(tenantId.ToByteArray(), 0) ^ 0x5452414E53;

    private async Task<Guid?> CurrentTermIdAsync(CancellationToken ct) =>
        await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);

    private async Task<Term> TermAsync(Guid? termId, CancellationToken ct) => termId is { } id
        ? await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Term")
        : await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.IsCurrent, ct) ?? throw BadRequestException.Field("termId", "Set a current term first.");
}

/// <summary>Shared trimming for the operations screens: inner whitespace collapsed, blank as null, a length limit.</summary>
internal static class Text
{
    public static string? Clean(string? value, int max, string field, string label)
    {
        var text = string.Join(' ', (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return null;
        if (text.Length > max) throw BadRequestException.Field(field, $"Use {max} characters or fewer for {label}.");
        return text;
    }
}
