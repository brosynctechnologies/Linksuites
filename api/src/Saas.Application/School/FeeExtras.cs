using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.School;

namespace Saas.Application.School;

/// <summary>A charge on one student's invoice that doesn't come from the fee structure: a transport route, a hostel, a library fine.</summary>
public sealed record ExtraCharge(FeeItemKind Kind, string Description, long AmountMinor);

/// <summary>
/// The per-student charges SchoolLink adds to a term's invoice on top of the fee structure. <see cref="FeeService"/> puts them on the
/// invoice when it generates or refreshes invoices, and again whenever one of them changes (<see cref="FeeService.SyncExtrasAsync"/>).
/// Each kind is charged under one SchoolLink-managed fee item, so the reports by fee item group them.
/// </summary>
public sealed class FeeExtras(IAppDbContext db)
{
    /// <summary>Every extra charge for the term, per student (all students when <paramref name="studentIds"/> is null).</summary>
    public async Task<ILookup<Guid, ExtraCharge>> ForTermAsync(Guid termId, IReadOnlyCollection<Guid>? studentIds, CancellationToken ct)
    {
        var fines = db.LibraryLoans.AsNoTracking().Where(l => l.FineTermId == termId && l.FineMinor > 0 && l.StudentId != null);
        if (studentIds is not null) fines = fines.Where(l => studentIds.Contains(l.StudentId!.Value));
        var fineRows = await (from l in fines
                              join c in db.LibraryCopies on l.CopyId equals c.Id
                              join b in db.LibraryBooks on c.BookId equals b.Id
                              orderby l.LoanedOn, l.Id
                              select new { StudentId = l.StudentId!.Value, b.Title, Amount = l.FineMinor!.Value }).ToListAsync(ct);

        var assignments = db.TransportAssignments.AsNoTracking().Where(a => a.TermId == termId);
        if (studentIds is not null) assignments = assignments.Where(a => studentIds.Contains(a.StudentId));
        var routeRows = await (from a in assignments
                               join r in db.TransportRoutes on a.RouteId equals r.Id
                               where r.FeeMinor > 0
                               select new { a.StudentId, r.Name, r.FeeMinor }).ToListAsync(ct);

        var beds = db.BedAllocations.AsNoTracking().Where(a => a.TermId == termId);
        if (studentIds is not null) beds = beds.Where(a => studentIds.Contains(a.StudentId));
        var hostelRows = await (from a in beds
                                join b in db.HostelBeds on a.BedId equals b.Id
                                join r in db.HostelRooms on b.RoomId equals r.Id
                                join h in db.Hostels on r.HostelId equals h.Id
                                where h.FeeMinor > 0
                                select new { a.StudentId, h.Name, h.FeeMinor }).ToListAsync(ct);

        var all = new List<(Guid StudentId, ExtraCharge Charge)>();
        all.AddRange(hostelRows.Select(h => (h.StudentId, new ExtraCharge(FeeItemKind.Hostel, Describe("Hostel", h.Name), h.FeeMinor))));
        all.AddRange(routeRows.Select(r => (r.StudentId, new ExtraCharge(FeeItemKind.Transport, Describe("Transport", r.Name), r.FeeMinor))));
        all.AddRange(fineRows.Select(f => (f.StudentId, new ExtraCharge(FeeItemKind.LibraryFine, Describe("Library fine", f.Title), f.Amount))));
        return all.ToLookup(x => x.StudentId, x => x.Charge);
    }

    /// <summary>"Label: detail", cut to the invoice line's 200 characters.</summary>
    internal static string Describe(string label, string detail)
    {
        var text = $"{label}: {detail}";
        return text.Length > 200 ? text[..200] : text;
    }

    /// <summary>The name a SchoolLink-managed fee item gets when it is first needed.</summary>
    internal static string ItemName(FeeItemKind kind) => kind switch
    {
        FeeItemKind.Transport => "Transport (routes)",
        FeeItemKind.Hostel => "Hostel (boarding)",
        FeeItemKind.LibraryFine => "Library fines",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
