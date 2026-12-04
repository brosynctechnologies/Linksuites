using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Bookings;
using Saas.Application.Common;
using Saas.Domain.Bookings;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// BookLink demo data: a Lekki beauty lounge (hair, barbing, nails, spa and make-up) with five stylists (two with plus-address logins),
/// opening hours, working schedules with breaks and days off, time off, about 17 services with naira prices, buffers and deposits, and about
/// 200 bookings from four weeks ago to two weeks ahead: completed and paid, no-shows, cancellations, moves, deposits and balances recorded
/// at the desk, reminders and reviews. Rows look as the app writes them (<see cref="BookingCore"/>'s notes, history and reminder rules); the
/// exclusion constraint is respected (no two holding bookings of one staff member overlap, none during their time off). Paystack is not
/// connected (a demo business takes no real money), so deposits are recorded as bank transfers taken by the desk and online bookings carry no
/// deposit hold. Only the kit's fixed-seed random source picks data; secrets (manage and calendar-feed tokens) come from
/// <see cref="BookingCore.NewToken"/>.
/// </summary>
public sealed class BookingDemoSeeder : IDemoSeeder
{
    public string Product => Products.Bookings;

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var tenant = await kit.CreateBusinessAsync("bookings:main", "Demo Glow Haven Beauty Lounge", "demo-glow-haven", ct);
        report.TenantIds.Add(tenant.Id);
        report.Logins.Add(new DemoLogin(tenant.Name, "Owner", kit.Owner.Email!));
        await new SalonSeed(kit, tenant, report).RunAsync(ct);
        return report;
    }

    // ---------- What the lounge offers ----------

    private sealed record StaffSpec(string? Tag, string Name, string Title, string Bio, (int Day, int From, int To)[] Hours);

    /// <summary>Weekday 0 = Sunday; times are HHMM. Gaps between two periods on one day are breaks; a missing day is a day off.</summary>
    private static readonly StaffSpec[] Team =
    [
        new("book.staff1", "Chiamaka Okafor", "Senior hair stylist", "Braids, silk presses and wig installs. Eight years behind the chair, four of them in Lekki.",
            [(2, 900, 1300), (2, 1400, 1900), (3, 900, 1300), (3, 1400, 1900), (4, 900, 1300), (4, 1400, 1900), (5, 900, 1300), (5, 1400, 1900), (6, 800, 1300), (6, 1400, 2000)]),
        new("book.staff2", "Tobi Adeleke", "Barber and grooming", "Clean fades, beard sculpting and hot towel shaves. Kids welcome.",
            [(1, 1000, 1400), (1, 1500, 1900), (2, 1000, 1400), (2, 1500, 1900), (3, 1000, 1400), (3, 1500, 1900), (4, 1000, 1400), (4, 1500, 1900), (5, 1000, 1400), (5, 1500, 1900), (6, 800, 1400), (6, 1500, 2000)]),
        new(null, "Aisha Bello", "Nail technician", "Gel, acrylics and spa pedicures. Very gentle with cuticles.",
            [(1, 900, 1300), (1, 1330, 1800), (2, 900, 1300), (2, 1330, 1800), (3, 900, 1300), (3, 1330, 1800), (4, 900, 1300), (4, 1330, 1800), (5, 900, 1300), (5, 1330, 1800), (6, 900, 1700)]),
        new(null, "Efe Osagie", "Massage therapist", "Deep tissue, hot stone and facials. Licensed spa therapist.",
            [(1, 1100, 1700), (3, 1100, 1900), (4, 1100, 1900), (5, 1100, 1900), (6, 1000, 1900)]),
        new(null, "Ngozi Eze", "Make-up artist", "Soft glam, bridal and lash extensions. Home service for brides on request.",
            [(1, 1000, 1600), (2, 1000, 1600), (4, 900, 1800), (5, 900, 1800), (6, 800, 1800)]),
    ];

    private const int Chiamaka = 0, Tobi = 1, Aisha = 2, Efe = 3, Ngozi = 4;

    private sealed record ServiceSpec(string Name, string Description, int Minutes, int Before, int After, long Naira, DepositType Deposit, long DepositValue,
        int[] Staff, double Weight = 1, bool Active = true);

    private static readonly ServiceSpec[] Menu =
    [
        new("Knotless braids (mid-back)", "Hair: medium knotless braids to mid-back. Braiding hair included.", 240, 0, 15, 35_000, DepositType.Percent, 30, [Chiamaka], 0.8),
        new("Silk press and trim", "Hair: wash, blow-dry, silk press and a light trim.", 90, 0, 15, 15_000, DepositType.None, 0, [Chiamaka], 1.2),
        new("Frontal wig install", "Hair: customise, bleach knots and install your frontal wig.", 120, 0, 15, 25_000, DepositType.Fixed, 10_000, [Chiamaka]),
        new("Wash, treatment and set", "Hair: deep conditioning treatment and set.", 60, 0, 10, 8_000, DepositType.None, 0, [Chiamaka], 1.2),
        new("Haircut and beard shape-up", "Barbing: haircut of your choice with a beard line-up.", 45, 0, 0, 6_000, DepositType.None, 0, [Tobi], 2.0),
        new("Kids' haircut", "Barbing: for children under 12.", 30, 0, 0, 3_500, DepositType.None, 0, [Tobi], 1.0),
        new("Hot towel shave", "Barbing: traditional hot towel shave and aftershave balm.", 30, 0, 0, 4_000, DepositType.None, 0, [Tobi], 0.8),
        new("Gel manicure", "Nails: shape, cuticle care and gel polish.", 60, 0, 0, 10_000, DepositType.None, 0, [Aisha], 1.6),
        new("Acrylic full set", "Nails: full set of acrylic extensions with a design of your choice.", 90, 0, 10, 18_000, DepositType.Fixed, 5_000, [Aisha], 1.2),
        new("Spa pedicure", "Nails: soak, scrub, massage and polish.", 60, 0, 10, 12_000, DepositType.None, 0, [Aisha], 1.2),
        new("Deep tissue massage (60 min)", "Spa: firm-pressure full body massage.", 60, 0, 15, 25_000, DepositType.Percent, 50, [Efe], 1.4),
        new("Hot stone massage (90 min)", "Spa: warm basalt stones and a relaxing full body massage.", 90, 0, 15, 38_000, DepositType.Percent, 50, [Efe], 0.8),
        new("Signature facial", "Spa: cleanse, exfoliation, extraction and a hydrating mask.", 60, 0, 10, 20_000, DepositType.None, 0, [Efe, Ngozi], 1.0),
        new("Soft glam make-up", "Make-up: soft glam for parties and shoots. Lashes included.", 75, 0, 15, 30_000, DepositType.Fixed, 10_000, [Ngozi], 1.2),
        new("Bridal make-up (home service)", "Make-up: bridal glam at your venue in Lagos Island or Lekki. Trial not included.", 150, 30, 30, 150_000, DepositType.Percent, 50, [Ngozi], 0.4),
        new("Classic lash extensions", "Lashes: a natural classic set, one extension per lash.", 90, 0, 10, 15_000, DepositType.None, 0, [Ngozi, Aisha], 0.9),
        new("Henna art", "Retired for now: back for the festive season.", 60, 0, 0, 10_000, DepositType.None, 0, [Aisha], 0, Active: false),
    ];

    private static readonly string[] Reviews =
    [
        "Chiamaka is a magician. My braids are so neat and light!", "Best fade I've had in Lekki. Tobi takes his time.", "Lovely, calm place and very clean.",
        "My nails lasted three weeks without chipping.", "The massage was exactly what I needed after a long week.", "On time and very professional.",
        "Make-up was flawless all day, even in the heat.", "Good service but I waited 15 minutes before they started.", "Great value for money.",
        "My daughter loved her session. We'll be back.", "Friendly staff and the reminder on WhatsApp helped.", "Facial left my skin glowing.",
        "Parking was a bit tight but the service was worth it.", "Booked online in two minutes, no stress at all.",
    ];

    private static readonly string[] BookingNotes =
    [
        "Bringing my own braiding hair.", "Birthday shoot at 4pm, please don't run late.", "Please call when you're ready for me.", "First time here.",
        "Prefers no scented oils.", "Wedding on Saturday, trial look last week.", "Sensitive scalp: mild products only.", "Coming with my sister.",
    ];

    private static readonly string[] CustomerNotes =
    [
        "Regular every two weeks. Prefers Chiamaka.", "Allergic to latex gloves.", "Likes a low fade, number 1 on the sides.", "Sensitive skin: patch test first.",
        "VIP: refer-a-friend customer.", "Pays by transfer, sends the receipt on WhatsApp.", "Usually 10 minutes late.", "Pregnant: no hot stone massage.",
    ];

    private static readonly string[] BusinessCancelNotes = ["Customer called to cancel", "Customer travelling", "Rebooked for another week", "Stylist unwell"];

    private sealed class SalonSeed(DemoKit kit, Tenant tenant, DemoSeedReport report)
    {
        private Random Rng => kit.Rng;
        private DateTimeOffset Now => kit.Now;
        private DateOnly Today => kit.Today;
        private const int PastDays = 28, AheadDays = 14, MaxCustomers = 130;

        private readonly List<StaffMember> staff = [];
        private readonly List<Guid?> staffUser = [];
        private readonly List<Membership> memberships = [];
        private readonly List<BookableService> services = [];
        private readonly List<TimeOff> timeOff = [];
        private readonly List<BookingCustomer> customers = [];
        private readonly HashSet<string> phones = [];
        private readonly List<Booking> bookings = [];
        private readonly List<BookingPayment> payments = [];
        private readonly List<BookingStatusHistory> history = [];
        private readonly List<BookingReminder> reminders = [];
        private readonly HashSet<string> codes = [];

        public async Task RunAsync(CancellationToken ct)
        {
            var timings = new List<string>();
            async Task Step(string name, Func<Task> run)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await run();
                timings.Add($"{name} {watch.Elapsed.TotalSeconds:0.0}s");
            }
            var images = new Dictionary<string, string>();
            await Step("pictures", async () => images = await PicturesAsync(ct));
            await Step("staff", () => StaffAccountsAsync(ct));
            await kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, async (sp, db) =>
            {
                await Step("setup", () => SetUpAsync(db, images, ct));
                await Step("bookings", () => { Bookings(); return Task.CompletedTask; });
                await Step("save", () => SaveAsync(db, ct));
            });
            await kit.Log.WriteLineAsync($"  {tenant.Name}: {string.Join(", ", timings)}");

            report.Count("booking staff", staff.Count);
            report.Count("booking services", services.Count);
            report.Count("booking customers", customers.Count);
            report.Count("bookings", bookings.Count);
            report.Count("booking payments", payments.Count);
            report.Count("booking reviews", bookings.Count(b => b.Rating != null));
            report.Count("booking reminders", reminders.Count);
            report.Count("booking time off", timeOff.Count);
        }

        // ---------- Pictures (a fixed small set, overwritten on reseed) ----------

        private async Task<Dictionary<string, string>> PicturesAsync(CancellationToken ct)
        {
            using var scope = kit.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
            var urls = new Dictionary<string, string>();
            async Task Save(string name, byte[] bytes, string mime)
            {
                using var stream = new MemoryStream(bytes);
                urls[name] = await storage.SaveAsync($"demo/bookings/{name}", stream, mime, ct);
            }
            await Save("logo.png", DemoImages.Picture(256, 256, "#9d174d", "GH", "Glow Haven", png: true), "image/png");
            await Save("cover.jpg", DemoImages.Picture(1200, 400, "#be123c", "Glow Haven Beauty Lounge", "Hair · Barbing · Nails · Spa · Make-up"), "image/jpeg");
            for (var i = 0; i < Team.Length; i++)
            {
                var initials = string.Concat(Team[i].Name.Split(' ').Select(w => w[0]));
                await Save($"staff-{i + 1}.jpg", DemoImages.Picture(240, 240, DemoImages.Colour(i * 2 + 1), initials, Team[i].Title), "image/jpeg");
            }
            return urls;
        }

        // ---------- Staff logins ----------

        private async Task StaffAccountsAsync(CancellationToken ct)
        {
            foreach (var spec in Team)
            {
                if (spec.Tag is null) { staffUser.Add(null); continue; }
                var email = kit.PlusEmail(spec.Tag);
                var user = await kit.EnsureUserAsync(email, spec.Name, ct);
                staffUser.Add(user.Id);
                memberships.Add(new Membership { TenantId = tenant.Id, UserId = user.Id, Role = MemberRole.Staff, CreatedAt = Now.AddDays(-PastDays - 30) });
                report.Logins.Add(new DemoLogin(tenant.Name, $"Staff ({spec.Title}, {spec.Name})", email));
            }
        }

        // ---------- Profile, hours, staff, services, time off, SMS reminders ----------

        private async Task SetUpAsync(AppDbContext db, Dictionary<string, string> images, CancellationToken ct)
        {
            var since = Now.AddDays(-PastDays - 30);
            var b = await db.BookingBusinesses.FirstAsync(ct);
            b.Category = BusinessCategory.Salon;
            b.Description = "A calm, women-led beauty lounge in Lekki Phase 1: knotless braids, silk presses, sharp fades, gel nails, massages and soft glam. " +
                            "Book online in two minutes or walk in.";
            b.Address = "Plot 7, Admiralty Way, Lekki Phase 1, Lagos";
            b.Phone = "0803 412 7788";
            b.WhatsappNumber = "2348034127788";
            b.BrandColor = "#B8336A";
            b.LogoUrl = images["logo.png"];
            b.CoverUrl = images["cover.jpg"];
            b.Policies = "Please arrive 10 minutes early. Deposits secure braids, wig installs, acrylics, massages and make-up, and are kept if you cancel " +
                         "less than 24 hours before or don't show up. You can cancel or move your booking online up to 24 hours before. Late by more than " +
                         "15 minutes? We may need to shorten your service.";
            b.CancellationHours = 24;
            b.SlotIntervalMinutes = 15;
            b.MinNoticeMinutes = 120;
            b.MaxDaysAhead = 60;
            b.CreatedAt = since;

            foreach (var h in await db.BusinessHours.ToListAsync(ct))
            {
                (h.Open, h.Close, h.Closed) = h.Weekday switch
                {
                    0 => (new TimeOnly(9, 0), new TimeOnly(18, 0), true),
                    6 => (new TimeOnly(8, 0), new TimeOnly(20, 0), false),
                    _ => (new TimeOnly(9, 0), new TimeOnly(19, 0), false),
                };
                h.CreatedAt = since;
            }

            // The owner's own staff profile (made at sign-up) stays, as a manager who isn't booked online.
            var owner = await db.StaffMembers.FirstAsync(ct);
            owner.IsBookable = false;
            owner.Position = Team.Length;
            owner.Bio = "Owner and manager.";
            owner.CreatedAt = since;

            for (var i = 0; i < Team.Length; i++)
            {
                var spec = Team[i];
                staff.Add(new StaffMember
                {
                    TenantId = tenant.Id, DisplayName = spec.Name, Bio = spec.Bio, Email = staffUser[i] is null ? null : kit.PlusEmail(spec.Tag!),
                    PhotoUrl = images[$"staff-{i + 1}.jpg"], Color = StaffColors.Palette[(i + 1) % StaffColors.Palette.Length], IsBookable = true, Position = i,
                    UserId = staffUser[i], FeedToken = BookingCore.NewToken(), CreatedAt = since,
                    Schedule = spec.Hours.Select(h => new ScheduleInterval { Weekday = h.Day, Start = Time(h.From), End = Time(h.To) }).ToList(),
                });
            }

            for (var i = 0; i < Menu.Length; i++)
            {
                var m = Menu[i];
                services.Add(new BookableService
                {
                    TenantId = tenant.Id, Name = m.Name, Description = m.Description, DurationMinutes = m.Minutes, BufferBeforeMinutes = m.Before,
                    BufferAfterMinutes = m.After, PriceMinor = m.Naira * 100, DepositType = m.Deposit,
                    DepositValue = m.Deposit == DepositType.Fixed ? m.DepositValue * 100 : m.DepositValue, IsActive = m.Active, Position = i,
                    StaffIds = m.Staff.Select(s => staff[s].Id).ToList(), CreatedAt = since,
                });
            }

            // Leave next week, a sick day and a half-day course, a personal morning.
            TimeOff Off(int who, DateOnly from, int fromHhmm, DateOnly to, int toHhmm, string reason) => new()
            {
                TenantId = tenant.Id, StaffId = staff[who].Id, StartsAt = At(from, fromHhmm), EndsAt = At(to, toHhmm), Reason = reason,
                CreatedAt = At(from.AddDays(-10), 1000) < Now ? At(from.AddDays(-10), 1000) : Now.AddDays(-2),
            };
            timeOff.Add(Off(Chiamaka, Today.AddDays(5), 0, Today.AddDays(8), 0, "Annual leave"));
            timeOff.Add(Off(Efe, Today.AddDays(-10), 0, Today.AddDays(-9), 0, "Sick leave"));
            timeOff.Add(Off(Aisha, Today.AddDays(2), 1300, Today.AddDays(2), 1800, "Training: gel extensions course"));
            timeOff.Add(Off(Tobi, Today.AddDays(-3), 1000, Today.AddDays(-3), 1200, "Personal appointment"));
            timeOff.Add(Off(Ngozi, Today.AddDays(-17), 800, Today.AddDays(-17), 1800, "Off-site bridal job (not through BookLink)"));

            db.SmsAccounts.Add(new SmsAccount { TenantId = tenant.Id, AppointmentReminders = true, CreatedAt = since });
        }

        // ---------- Bookings ----------

        private void Bookings()
        {
            var placed = new List<(int Staff, BookableService Service, DateTimeOffset Start)>();
            for (var day = Today.AddDays(-PastDays); day <= Today.AddDays(AheadDays); day = day.AddDays(1))
            {
                if (day.DayOfWeek == DayOfWeek.Sunday) continue;
                for (var s = 0; s < staff.Count; s++)
                {
                    var periods = staff[s].Schedule.Where(i => i.Weekday == (int)day.DayOfWeek).ToList();
                    if (periods.Count == 0) continue;
                    var count = day.DayOfWeek == DayOfWeek.Saturday ? kit.Between(1, 3) : kit.Between(0, 2) + (kit.Chance(0.35) ? 1 : 0);
                    if (day > Today && kit.Chance(0.3)) count = Math.Max(0, count - 1);
                    var spans = new List<(DateTimeOffset From, DateTimeOffset To)>(timeOff.Where(t => t.StaffId == staff[s].Id).Select(t => (t.StartsAt, t.EndsAt)));
                    for (var n = 0; n < count; n++)
                    {
                        for (var attempt = 0; attempt < 6; attempt++)
                        {
                            var service = PickService(s);
                            var period = kit.Pick(periods);
                            var (open, close) = (At(day, period.Start), At(day, period.End));
                            var candidates = new List<DateTimeOffset>();
                            for (var t = open.AddMinutes(service.BufferBeforeMinutes); t.AddMinutes(service.DurationMinutes + service.BufferAfterMinutes) <= close; t = t.AddMinutes(15))
                            {
                                var (from, to) = (t.AddMinutes(-service.BufferBeforeMinutes), t.AddMinutes(service.DurationMinutes + service.BufferAfterMinutes));
                                if (!spans.Any(x => x.From < to && x.To > from)) candidates.Add(t);
                            }
                            if (candidates.Count == 0) continue;
                            var start = kit.Pick(candidates);
                            spans.Add((start.AddMinutes(-service.BufferBeforeMinutes), start.AddMinutes(service.DurationMinutes + service.BufferAfterMinutes)));
                            placed.Add((s, service, start));
                            break;
                        }
                    }
                }
            }
            foreach (var (s, service, start) in placed.OrderBy(p => p.Start)) Book(s, service, start);
            foreach (var c in customers)
            {
                var mine = bookings.Where(b => b.CustomerId == c.Id).ToList();
                c.CreatedAt = mine.Min(b => b.CreatedAt);
                c.NoShowCount = mine.Count(b => b.Status == BookingStatus.NoShow);
            }
            for (var i = 0; i < CustomerNotes.Length; i++) customers[(i * 7 + 3) % customers.Count].Notes = CustomerNotes[i];
        }

        private BookableService PickService(int s)
        {
            var mine = services.Select((svc, i) => (svc, Menu[i].Weight)).Where(x => x.svc.IsActive && x.svc.StaffIds.Contains(staff[s].Id)).ToList();
            var roll = Rng.NextDouble() * mine.Sum(x => x.Weight);
            foreach (var (svc, weight) in mine)
            {
                if (roll < weight) return svc;
                roll -= weight;
            }
            return mine[^1].svc;
        }

        private void Book(int s, BookableService service, DateTimeOffset start)
        {
            var end = start.AddMinutes(service.DurationMinutes);
            var started = start <= Now;
            var source = started && kit.Chance(0.2) ? BookingSource.WalkIn : kit.Chance(0.65) ? BookingSource.Online : BookingSource.Phone;
            var customer = Customer(source);
            var actor = staffUser[s] ?? kit.Owner.Id;
            Guid? desk = kit.Chance(0.6) ? kit.Owner.Id : staffUser[Chiamaka];

            DateTimeOffset created;
            if (source == BookingSource.WalkIn) created = start.AddMinutes(-kit.Between(5, 40));
            else
            {
                created = start.AddHours(-kit.Between(3, 14 * 24)).AddMinutes(-kit.Between(0, 59));
                if (created > Now.AddMinutes(-15)) created = Now.AddMinutes(-kit.Between(15, 60 * 24 * 5));
            }

            var status = source == BookingSource.WalkIn ? (end <= Now ? BookingStatus.Completed : BookingStatus.Confirmed)
                : end <= Now ? (Rng.NextDouble() switch { < 0.07 => BookingStatus.NoShow, < 0.16 => BookingStatus.Cancelled, _ => BookingStatus.Completed })
                : started ? BookingStatus.Confirmed
                : kit.Chance(0.1) ? BookingStatus.Cancelled : BookingStatus.Confirmed;

            var booking = new Booking
            {
                TenantId = tenant.Id, Code = Code(), ManageToken = BookingCore.NewToken(), CustomerId = customer.Id, StaffId = staff[s].Id,
                ServiceId = service.Id, ServiceName = service.Name, DurationMinutes = service.DurationMinutes, StartsAt = start, EndsAt = end,
                BlockedFrom = start.AddMinutes(-service.BufferBeforeMinutes), BlockedTo = end.AddMinutes(service.BufferAfterMinutes),
                Status = status, PriceMinor = service.PriceMinor, DepositMinor = 0, Source = source, CreatedAt = created,
                Notes = source != BookingSource.WalkIn && kit.Chance(0.12) ? kit.Pick(BookingNotes) : null,
            };
            bookings.Add(booking);
            var last = created;
            void Log(BookingStatus st, string? note, DateTimeOffset at, Guid? by)
            {
                if (at < last) at = last;
                if (at > Now) at = Now;
                history.Add(new BookingStatusHistory { TenantId = tenant.Id, BookingId = booking.Id, Status = st, Note = note, ChangedBy = by, CreatedAt = at });
                last = at;
            }
            Log(BookingStatus.Confirmed, "Booked", created, source == BookingSource.Online ? null : desk);

            // Some bookings were moved once (by the desk or by the customer from their link).
            var until = start < Now ? start : Now;
            if (status != BookingStatus.Cancelled && source != BookingSource.WalkIn && until - created > TimeSpan.FromHours(3) && kit.Chance(0.1))
            {
                var movedAt = created + (until - created) * Rng.NextDouble() * 0.8;
                var byCustomer = source == BookingSource.Online && kit.Chance(0.5);
                Log(BookingStatus.Confirmed, byCustomer ? "Moved by the customer" : "Moved", movedAt, byCustomer ? null : desk);
            }

            // A deposit by bank transfer for services that take one, recorded by the desk.
            long paid = 0;
            if (service.DepositMinor > 0 && source != BookingSource.WalkIn && kit.Chance(0.75))
            {
                var at = created.AddMinutes(kit.Between(5, 240));
                var latest = (start < Now ? start : Now).AddMinutes(-1);
                if (at > latest) at = latest;
                if (at > created)
                {
                    Pay(booking, service.DepositMinor, BookingPaymentType.Deposit, BookingPaymentMethod.Transfer, Transfer(), at);
                    paid = service.DepositMinor;
                }
            }

            DateTimeOffset? cancelledAt = null;
            switch (status)
            {
                case BookingStatus.Completed:
                {
                    var doneAt = end.AddMinutes(kit.Between(0, 20));
                    Log(BookingStatus.Completed, null, doneAt, actor);
                    var due = service.PriceMinor - paid;
                    var roll = Rng.NextDouble();
                    var amount = roll < 0.9 ? due : roll < 0.95 ? due / 2 : 0;
                    if (amount > 0)
                    {
                        var method = Rng.NextDouble() switch { < 0.25 => BookingPaymentMethod.Cash, < 0.7 => BookingPaymentMethod.Transfer, _ => BookingPaymentMethod.Card };
                        var reference = method switch { BookingPaymentMethod.Transfer => Transfer(), BookingPaymentMethod.Card => $"POS {kit.Between(100000, 999999)}", _ => null };
                        Pay(booking, amount, BookingPaymentType.Balance, method, reference, Min(doneAt.AddMinutes(kit.Between(0, 10)), Now));
                    }
                    if ((source == BookingSource.Online || customer.Email is not null) && kit.Chance(0.4))
                    {
                        var reviewedAt = doneAt.AddHours(kit.Between(2, 48));
                        if (reviewedAt < Now)
                        {
                            booking.Rating = Rng.NextDouble() switch { < 0.6 => 5, < 0.88 => 4, < 0.97 => 3, _ => 2 };
                            booking.ReviewComment = kit.Chance(0.7) ? kit.Pick(Reviews) : null;
                            booking.ReviewedAt = reviewedAt;
                        }
                    }
                    break;
                }
                case BookingStatus.NoShow:
                    Log(BookingStatus.NoShow, null, start.AddMinutes(kit.Between(20, 45)), actor);
                    break;
                case BookingStatus.Cancelled:
                {
                    var byCustomer = source == BookingSource.Online && start.AddHours(-24) > created.AddHours(1) && kit.Chance(0.6);
                    var latest = Min(byCustomer ? start.AddHours(-24) : start.AddHours(-1), Now);
                    var at = latest > created ? created + (latest - created) * (0.2 + Rng.NextDouble() * 0.8) : created.AddMinutes(1);
                    Log(BookingStatus.Cancelled, byCustomer ? "Cancelled by the customer" : kit.Pick(BusinessCancelNotes), at, byCustomer ? null : desk);
                    cancelledAt = last;
                    break;
                }
            }
            booking.UpdatedAt = last > created ? last : null;

            // Reminders, as the app schedules them for customers with an email (24 and 2 hours before), and what the job did with them.
            if (customer.Email is not null)
            {
                foreach (var before in new[] { TimeSpan.FromHours(24), TimeSpan.FromHours(2) })
                {
                    var sendAt = start - before;
                    if (sendAt <= created) continue;
                    var reminder = new BookingReminder { TenantId = tenant.Id, BookingId = booking.Id, Channel = ReminderChannel.Email, SendAt = sendAt, CreatedAt = created };
                    if (cancelledAt is { } c && c < sendAt) reminder.Status = ReminderStatus.Cancelled;
                    else if (sendAt > Now) reminder.Status = ReminderStatus.Scheduled;
                    else { reminder.Status = ReminderStatus.Sent; reminder.SentAt = Min(sendAt.AddMinutes(kit.Between(0, 2)), Now); }
                    reminders.Add(reminder);
                }
            }
        }

        private void Pay(Booking booking, long amount, BookingPaymentType type, BookingPaymentMethod method, string? reference, DateTimeOffset at)
        {
            payments.Add(new BookingPayment { TenantId = tenant.Id, BookingId = booking.Id, AmountMinor = amount, Type = type, Method = method, Reference = reference, CreatedAt = at });
            booking.PaidMinor += type == BookingPaymentType.Refund ? -amount : amount;
        }

        private BookingCustomer Customer(BookingSource source)
        {
            var fresh = customers.Count < 25 || (customers.Count < MaxCustomers && kit.Chance(source == BookingSource.WalkIn ? 0.7 : 0.45));
            if (!fresh) return kit.Chance(0.5) ? customers[Rng.Next(Math.Min(30, customers.Count))] : kit.Pick(customers);
            var female = kit.Chance(0.72);
            var name = $"{kit.Pick(female ? DemoNames.Female : DemoNames.Male)} {kit.Pick(DemoNames.Surnames)}";
            string phone;
            do phone = PhoneNumbers.Normalize(DemoNames.Phone(Rng), "NG")!; while (!phones.Add(phone));
            var n = customers.Count + 1;
            var customer = new BookingCustomer
            {
                TenantId = tenant.Id, Name = name, Phone = phone, Email = kit.Chance(0.6) ? DemoKit.BulkEmail($"book.customer{n:D3}") : null,
            };
            customers.Add(customer);
            return customer;
        }

        private string Code()
        {
            const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
            string code;
            do code = new string(Enumerable.Range(0, 6).Select(_ => alphabet[Rng.Next(alphabet.Length)]).ToArray()); while (!codes.Add(code));
            return code;
        }

        private string Transfer() => $"TRF{kit.Between(10000000, 99999999)}";

        private async Task SaveAsync(AppDbContext db, CancellationToken ct)
        {
            db.StaffMembers.AddRange(staff);
            db.BookableServices.AddRange(services);
            db.TimeOffs.AddRange(timeOff);
            db.Memberships.AddRange(memberships);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await DemoKit.BulkInsertAsync(db, customers, ct);
            await DemoKit.BulkInsertAsync(db, bookings, ct);
            await DemoKit.BulkInsertAsync(db, payments, ct);
            await DemoKit.BulkInsertAsync(db, history, ct);
            await DemoKit.BulkInsertAsync(db, reminders, ct);
            await tx.CommitAsync(ct);
        }

        private static TimeOnly Time(int hhmm) => new(hhmm / 100, hhmm % 100);
        private static DateTimeOffset At(DateOnly day, int hhmm) => DemoKit.At(day, hhmm / 100, hhmm % 100);
        private static DateTimeOffset At(DateOnly day, TimeOnly t) => DemoKit.At(day, t.Hour, t.Minute);
        private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    }
}
