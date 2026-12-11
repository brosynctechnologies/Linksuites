using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Property;
using Saas.Domain.Core;
using Saas.Domain.Payouts;
using Saas.Domain.Property;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// PropertyLink demo data: one verified agency ("Demo Haven Properties", Lagos and Abuja) with four agents, about forty listings to rent,
/// buy and short-let with ready photos, a developer's estate page, leads, viewings, short-let stays with the host's earnings, listing stats,
/// boosts, past banner ads and reviews, plus a house hunter (<c>guysky19+seeker01</c>) with saved listings and searches.
/// <para>
/// Rows are written as the application leaves them (a verified agency's listings went live at once; a paid stay has its earning; an
/// approved verification request set the badges), but nothing waits on anyone real: no listing, project, banner or verification is in a
/// moderation queue, no payment is unpaid (so the re-check never asks a provider), banners ran in past weeks only (never on live pages and
/// never holding a week), saved searches send no alerts, and photos carry no image hash (never matched against real agencies' photos).
/// Every demo person is named by a row of the agency (an enquiry at least), so removing another product's demo data keeps them.
/// </para>
/// </summary>
public sealed class PropertyDemoSeeder : IDemoSeeder
{
    public string Product => Products.Property;

    public const string Key = "property:main";
    public const string Name = "Demo Haven Properties";

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var started = DateTimeOffset.UtcNow;
        var tenant = await kit.CreateBusinessAsync(Key, Name, "demo-haven-properties", ct);
        report.TenantIds.Add(tenant.Id);
        report.Logins.Add(new DemoLogin(tenant.Name, "Agency owner (principal agent)", kit.Owner.Email!));
        var run = new Run(kit, tenant, report);
        await run.PicturesAsync(ct);
        await run.PeopleAsync(ct);
        await kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, (sp, db) => run.BuildAsync(sp, db, ct));
        await kit.Log.WriteLineAsync($"property: seeded in {(DateTimeOffset.UtcNow - started).TotalSeconds:0.0}s");
        return report;
    }

    // ---------- What the agency lists ----------

    private const int Owner = 0, Lettings = 1, Abuja = 2, Stays = 3;

    private sealed record Spec(string Title, ListingPurpose Purpose, string Type, string Area, long Naira, int Beds, int Baths, int? Sqm, bool Furnished,
        string[] Amenities, int Agent, ListingStatus Status = ListingStatus.Active, bool Tour = false, bool Unit = false);

    private static readonly string[] Basic = ["water-supply", "security", "parking"];
    private static readonly string[] Good = ["24-hour-power", "water-supply", "security", "parking", "fitted-kitchen"];
    private static readonly string[] Luxury = ["24-hour-power", "water-supply", "security", "parking", "pool", "gym", "fitted-kitchen", "air-conditioning", "boys-quarters"];
    private static readonly string[] Serviced = ["serviced", "24-hour-power", "water-supply", "security", "parking", "air-conditioning", "elevator", "gym"];
    private static readonly string[] ShortStay = ["serviced", "24-hour-power", "water-supply", "security", "air-conditioning", "wi-fi", "fitted-kitchen"];
    private static readonly string[] Commercial = ["24-hour-power", "security", "parking", "air-conditioning", "elevator"];

    private static readonly Spec[] Specs =
    [
        // Lagos, to rent (a year)
        new("3 bedroom flat with BQ in Lekki Phase 1", ListingPurpose.Rent, "apartment", "lekki-lagos", 6_500_000, 3, 3, 165, false, [.. Good, "boys-quarters"], Lettings, Tour: true),
        new("Serviced 2 bedroom apartment in Oniru", ListingPurpose.Rent, "apartment", "oniru-lagos", 9_000_000, 2, 2, 120, true, Serviced, Lettings),
        new("4 bedroom terrace duplex in Ikoyi", ListingPurpose.Rent, "terrace", "ikoyi-lagos", 22_000_000, 4, 5, 300, false, Luxury, Owner, Tour: true),
        new("Mini flat in Yaba", ListingPurpose.Rent, "apartment", "yaba-lagos", 1_400_000, 1, 1, 45, false, Basic, Lettings),
        new("Self-contain near UNILAG, Yaba", ListingPurpose.Rent, "self-contain", "yaba-lagos", 650_000, 1, 1, 25, false, ["water-supply", "security"], Lettings),
        new("2 bedroom flat in Ikeja GRA", ListingPurpose.Rent, "apartment", "ikeja-lagos", 3_800_000, 2, 2, 110, false, Good, Lettings),
        new("3 bedroom bungalow in Ajah", ListingPurpose.Rent, "bungalow", "ajah-lagos", 2_200_000, 3, 2, 150, false, Basic, Lettings),
        new("Office space on Adeola Odeku, Victoria Island", ListingPurpose.Rent, "office", "victoria-island-lagos", 18_000_000, 0, 2, 220, false, Commercial, Owner),
        new("2 bedroom flat in Gbagada Phase 2", ListingPurpose.Rent, "apartment", "gbagada-lagos", 2_500_000, 2, 2, 100, false, Good, Lettings, ListingStatus.Rented),
        new("Shop space on Allen Avenue, Ikeja", ListingPurpose.Rent, "shop", "ikeja-lagos", 3_000_000, 0, 1, 40, false, ["security", "parking"], Lettings),
        new("4 bedroom semi-detached duplex in Magodo", ListingPurpose.Rent, "duplex", "magodo-lagos", 7_500_000, 4, 4, 280, false, Good, Lettings, ListingStatus.Expired),
        new("Room and parlour in Surulere", ListingPurpose.Rent, "room-and-parlour", "surulere-lagos", 600_000, 1, 1, 30, false, ["water-supply"], Lettings),
        // Lagos, for sale
        new("4 bedroom semi-detached duplex in Lekki", ListingPurpose.Sale, "duplex", "lekki-lagos", 185_000_000, 4, 5, 320, false, Luxury, Owner, Tour: true),
        new("5 bedroom detached house on Banana Island", ListingPurpose.Sale, "detached-house", "banana-island-lagos", 2_500_000_000, 5, 6, 850, false, Luxury, Owner, Tour: true),
        new("3 bedroom apartment in Old Ikoyi", ListingPurpose.Sale, "apartment", "ikoyi-lagos", 420_000_000, 3, 4, 260, false, [.. Serviced, "pool"], Owner),
        new("4 bedroom terrace in Chevron", ListingPurpose.Sale, "terrace", "chevron-lagos", 120_000_000, 4, 4, 250, false, Good, Lettings),
        new("600 sqm plot with C of O in Sangotedo", ListingPurpose.Sale, "land", "sangotedo-lagos", 45_000_000, 0, 0, 600, false, ["security"], Lettings),
        new("3 bedroom terrace in Ajah", ListingPurpose.Sale, "terrace", "ajah-lagos", 85_000_000, 3, 4, 200, false, Good, Lettings, ListingStatus.Sold),
        new("2 bedroom flat in Ogudu GRA", ListingPurpose.Sale, "apartment", "ogudu-lagos", 65_000_000, 2, 3, 115, false, Good, Lettings),
        // Lagos, short-lets (a night)
        new("Cosy 1 bedroom short-let in Lekki Phase 1", ListingPurpose.ShortLet, "apartment", "lekki-lagos", 85_000, 1, 1, 60, true, ShortStay, Stays),
        new("2 bedroom waterfront short-let in Victoria Island", ListingPurpose.ShortLet, "apartment", "victoria-island-lagos", 150_000, 2, 2, 110, true, [.. ShortStay, "pool"], Stays, Tour: true),
        new("Luxury 3 bedroom penthouse short-let in Ikoyi", ListingPurpose.ShortLet, "apartment", "ikoyi-lagos", 280_000, 3, 3, 240, true, [.. ShortStay, "pool", "gym", "elevator"], Stays, Tour: true),
        new("Studio short-let in Oniru", ListingPurpose.ShortLet, "apartment", "oniru-lagos", 60_000, 1, 1, 40, true, ShortStay, Stays),
        // Abuja, to rent
        new("4 bedroom duplex with BQ in Maitama", ListingPurpose.Rent, "duplex", "maitama-abuja", 25_000_000, 4, 5, 350, false, Luxury, Abuja, Tour: true),
        new("3 bedroom flat in Wuse 2", ListingPurpose.Rent, "apartment", "wuse-2-abuja", 8_000_000, 3, 3, 160, false, Good, Abuja),
        new("3 bedroom terrace in Gwarinpa", ListingPurpose.Rent, "terrace", "gwarinpa-abuja", 4_000_000, 3, 3, 180, false, Good, Abuja),
        new("Serviced 2 bedroom flat in Jabi", ListingPurpose.Rent, "apartment", "jabi-abuja", 5_500_000, 2, 2, 120, true, Serviced, Abuja),
        new("Mini flat in Utako", ListingPurpose.Rent, "apartment", "utako-abuja", 1_800_000, 1, 1, 50, false, Basic, Abuja),
        new("Office floor in Garki Area 11", ListingPurpose.Rent, "office", "garki-abuja", 15_000_000, 0, 2, 300, false, Commercial, Abuja),
        new("3 bedroom bungalow in Lokogoma", ListingPurpose.Rent, "bungalow", "lokogoma-abuja", 2_500_000, 3, 3, 160, false, Basic, Abuja, ListingStatus.Rented),
        // Abuja, for sale
        new("5 bedroom detached duplex in Asokoro", ListingPurpose.Sale, "detached-house", "asokoro-abuja", 750_000_000, 5, 6, 700, false, Luxury, Abuja, Tour: true),
        new("4 bedroom terrace in Katampe Extension", ListingPurpose.Sale, "terrace", "katampe-abuja", 150_000_000, 4, 5, 280, false, Good, Abuja),
        new("4 bedroom semi-detached duplex in Gwarinpa", ListingPurpose.Sale, "duplex", "gwarinpa-abuja", 120_000_000, 4, 4, 300, false, Good, Abuja),
        new("1,000 sqm plot in Guzape", ListingPurpose.Sale, "land", "guzape-abuja", 180_000_000, 0, 0, 1000, false, ["security"], Abuja),
        new("500 sqm plot in Lokogoma", ListingPurpose.Sale, "land", "lokogoma-abuja", 25_000_000, 0, 0, 500, false, ["security"], Abuja),
        new("3 bedroom apartment in Life Camp", ListingPurpose.Sale, "apartment", "life-camp-abuja", 95_000_000, 3, 3, 170, false, Good, Abuja),
        // Abuja, short-lets
        new("1 bedroom short-let in Wuse 2", ListingPurpose.ShortLet, "apartment", "wuse-2-abuja", 70_000, 1, 1, 65, true, ShortStay, Abuja),
        new("2 bedroom short-let near Jabi Lake", ListingPurpose.ShortLet, "apartment", "jabi-abuja", 95_000, 2, 2, 100, true, ShortStay, Abuja),
        // Units of the agency's own estate, and a draft still being written
        new("4 bedroom terrace at Haven Court, Sangotedo", ListingPurpose.Sale, "terrace", "sangotedo-lagos", 95_000_000, 4, 4, 240, false, Good, Owner, Unit: true),
        new("3 bedroom terrace at Haven Court, Sangotedo", ListingPurpose.Sale, "terrace", "sangotedo-lagos", 75_000_000, 3, 3, 180, false, Good, Owner, Unit: true),
        new("2 bedroom flat in Maryland", ListingPurpose.Rent, "apartment", "maryland-lagos", 3_000_000, 2, 2, 100, false, Good, Lettings, ListingStatus.Draft),
    ];

    private static readonly Dictionary<string, string[]> Streets = new()
    {
        ["lekki-lagos"] = ["Admiralty Way, Lekki Phase 1", "Fola Osibo Road, Lekki Phase 1", "Bisola Durosinmi-Etti Drive, Lekki Phase 1"],
        ["oniru-lagos"] = ["Ligali Ayorinde Street, Oniru", "Muri Okunola Street, Oniru"],
        ["ikoyi-lagos"] = ["Bourdillon Road, Ikoyi", "Glover Road, Old Ikoyi", "Thompson Avenue, Ikoyi"],
        ["victoria-island-lagos"] = ["Adeola Odeku Street, Victoria Island", "Ozumba Mbadiwe Avenue, Victoria Island"],
        ["yaba-lagos"] = ["Herbert Macaulay Way, Yaba", "Akoka Road, Yaba"],
        ["ikeja-lagos"] = ["Isaac John Street, Ikeja GRA", "Allen Avenue, Ikeja"],
        ["ajah-lagos"] = ["Addo Road, Ajah", "Badore Road, Ajah"],
        ["gbagada-lagos"] = ["Diya Street, Gbagada Phase 2"],
        ["magodo-lagos"] = ["CMD Road, Magodo Phase 2"],
        ["surulere-lagos"] = ["Bode Thomas Street, Surulere", "Adeniran Ogunsanya Street, Surulere"],
        ["banana-island-lagos"] = ["Ocean Parade, Banana Island"],
        ["chevron-lagos"] = ["Chevron Drive, Lekki"],
        ["sangotedo-lagos"] = ["Monastery Road, Sangotedo", "Haven Court, off Lekki-Epe Expressway, Sangotedo"],
        ["ogudu-lagos"] = ["Ogudu GRA Road, Ogudu"],
        ["maryland-lagos"] = ["Mende Street, Maryland"],
        ["maitama-abuja"] = ["Aguiyi Ironsi Street, Maitama", "Gana Street, Maitama"],
        ["wuse-2-abuja"] = ["Aminu Kano Crescent, Wuse 2", "Adetokunbo Ademola Crescent, Wuse 2"],
        ["gwarinpa-abuja"] = ["3rd Avenue, Gwarinpa", "6th Avenue, Gwarinpa"],
        ["jabi-abuja"] = ["Obafemi Awolowo Way, Jabi"],
        ["utako-abuja"] = ["Ekukinam Street, Utako"],
        ["garki-abuja"] = ["Ahmadu Bello Way, Garki Area 11"],
        ["lokogoma-abuja"] = ["Lokogoma District Road, Lokogoma"],
        ["asokoro-abuja"] = ["Yakubu Gowon Crescent, Asokoro"],
        ["katampe-abuja"] = ["Katampe Extension, Katampe"],
        ["guzape-abuja"] = ["Guzape Hills, Guzape"],
        ["life-camp-abuja"] = ["Gwarinpa Expressway, Life Camp"],
    };

    // ---------- The pictures (a small fixed set, reused) ----------

    private static readonly (string Label, string Sub)[] Photos =
    [
        ("Living room", "Bright, open-plan"), ("Kitchen", "Fitted kitchen"), ("Master bedroom", "En-suite"), ("Bedroom", "Built-in wardrobes"),
        ("Bathroom", "Walk-in shower"), ("Exterior", "Front view"), ("Balcony", "City view"), ("Dining area", "Seats six"),
        ("Swimming pool", "Shared amenity"), ("Estate gate", "24-hour security"), ("Open plot", "Dry, fenced land"), ("Office floor", "Open workspace"),
    ];

    private const int LivingRoom = 0, Kitchen = 1, MasterBedroom = 2, Bedroom = 3, Bathroom = 4, Exterior = 5, Balcony = 6, Dining = 7, Pool = 8,
        EstateGate = 9, OpenPlot = 10, OfficeFloor = 11;

    /// <summary>The Matterport tour the tour listings link to (an embeddable 3D tour link the listing page plays).</summary>
    private const string TourLink = "https://my.matterport.com/show/?m=SxQL3iGyoDo";

    private static readonly string[] EnquiryMessages =
    [
        "Hello, is this still available? I'd like to arrange a viewing this week.",
        "Good afternoon. Please what is the total package for the first year, including agency and legal fees?",
        "Is the price negotiable? I'm relocating from Port Harcourt next month.",
        "Can I pay in two instalments? Kindly call me after 5pm.",
        "Is there steady power and water? I work from home.",
        "Please is the landlord okay with a small family with two children?",
        "I saw this on the site. Can I come and inspect on Saturday morning?",
    ];

    private static readonly string[] SaleMessages =
    [
        "Does the property have a C of O or governor's consent? I'm a serious buyer.",
        "Please share the survey plan and the title documents before we inspect.",
        "Is there room to negotiate for an outright payment?",
    ];

    private static readonly string[] StayMessages =
    [
        "Is it available for a weekend in two weeks? We're two adults.",
        "Do you allow early check-in? Our flight lands at 9am.",
        "Is there a generator backup and is the Wi-Fi fast enough for video calls?",
    ];

    private static readonly string[] ProjectMessages =
    [
        "Please send the payment plan details for the 4 bedroom terrace.",
        "When will phase 2 be ready for allocation?",
        "Can I book a site inspection for this Saturday?",
        "Is the 24-month plan still open, and what is the initial deposit?",
    ];

    private static readonly (int Rating, string Comment)[] ReviewTexts =
    [
        (5, "Very responsive and honest about the property. The viewing was on time and nothing was hidden."),
        (5, "Smooth process from enquiry to keys. The apartment was exactly as in the photos."),
        (4, "Good communication. Took a day to confirm the viewing but everything was as described."),
        (5, "Lovely short-let, clean and quiet. Check-in was easy and the host answered quickly."),
        (4, "Nice place and good location. Power was steady throughout our stay."),
        (3, "The flat was fine but the agent rescheduled once. Otherwise okay."),
        (5, "Professional and patient. Showed us three options before we settled."),
        (4, "Helpful with the documents and very clear about the fees."),
    ];

    /// <summary>One run of the seeder: the files, the people, then every row of the agency in one save.</summary>
    private sealed class Run(DemoKit kit, Tenant tenant, DemoSeedReport report)
    {
        private Guid T => tenant.Id;
        private DateTimeOffset Now => kit.Now;
        private DateOnly Today => kit.Today;
        private Random Rng => kit.Rng;

        private readonly string[] photoUrls = new string[Photos.Length];
        private string logoUrl = "";
        private string bannerUrl = "";
        private const string DocumentKey = "private/demo/property/id-document.png";

        private readonly List<(string Name, string Email, string Phone, AppUser User)> agentsPeople = [];
        private AppUser seeker = null!;
        private string seekerPhone = "";
        private readonly List<(AppUser User, string Phone)> seekers = [];

        public async Task PicturesAsync(CancellationToken ct)
        {
            using var scope = kit.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
            async Task<string> Save(string key, byte[] bytes, string type)
            {
                using var stream = new MemoryStream(bytes);
                return await storage.SaveAsync(key, stream, type, ct);
            }
            for (var i = 0; i < Photos.Length; i++)
                photoUrls[i] = await Save($"demo/property/photo-{i + 1:00}.jpg", DemoImages.Picture(1200, 800, DemoImages.Colour(i), Photos[i].Label, Photos[i].Sub), "image/jpeg");
            logoUrl = await Save("demo/property/logo.png", DemoImages.Picture(400, 400, "#0f766e", "Haven", "Properties", png: true), "image/png");
            bannerUrl = await Save("demo/property/banner-search-top.png",
                DemoImages.Picture(1200, 200, "#1d4ed8", "Haven Properties", "Homes to rent, buy and short-let in Lagos and Abuja", png: true), "image/png");
            await Save(DocumentKey, DemoImages.Picture(800, 500, "#334155", "Identity document", "Demo copy", png: true), "image/png");
            report.Count("property demo files", Photos.Length + 3);
        }

        public async Task PeopleAsync(CancellationToken ct)
        {
            (string Tag, string Name, bool Plus)[] agents =
            [
                ("property.agent1", "Tolulope Adeyemi", true), ("property.agent2", "Ibrahim Danjuma", false), ("property.agent3", "Chiamaka Okeke", false),
            ];
            foreach (var a in agents)
            {
                var email = a.Plus ? kit.PlusEmail(a.Tag) : DemoKit.BulkEmail(a.Tag);
                agentsPeople.Add((a.Name, email, DemoNames.Phone(Rng), await kit.EnsureUserAsync(email, a.Name, ct)));
            }
            report.Logins.Add(new DemoLogin(tenant.Name, "Agent (Lagos lettings)", agentsPeople[0].Email));

            seeker = await kit.EnsureUserAsync(kit.PlusEmail("seeker01"), "Kemi Adebayo", ct);
            seekerPhone = DemoNames.Phone(Rng);
            report.Logins.Add(new DemoLogin(tenant.Name, "House hunter and short-let guest (seeker)", seeker.Email!));
            for (var i = 0; i < 24; i++)
            {
                var first = i % 2 == 0 ? kit.Pick(DemoNames.Female) : kit.Pick(DemoNames.Male);
                var name = $"{first} {kit.Pick(DemoNames.Surnames)}";
                seekers.Add((await kit.EnsureUserAsync(DemoKit.BulkEmail($"property.seeker{i + 2:00}"), name, ct), DemoNames.Phone(Rng)));
            }
            report.Count("property seekers", seekers.Count + 1);
        }

        private static DateOnly LagosDay(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(DemoKit.Lagos).DateTime);

        public async Task BuildAsync(IServiceProvider sp, AppDbContext db, CancellationToken ct)
        {
            var web = sp.GetRequiredService<AppUrls>().Web(Products.Property);
            var plan = await db.Plans.Where(p => p.Product == Products.Property && p.Pricing == PlanPricing.Fixed).OrderByDescending(p => p.SortOrder).ThenByDescending(p => p.PriceMinor).FirstAsync(ct);
            var expiryDays = plan.Limit(LimitKeys.ListingExpiryDays) is > 0 and var d ? (int)d : 30;
            var areaSlugs = Specs.Select(s => s.Area).Distinct().ToList();
            var areas = await db.Locations.Where(l => areaSlugs.Contains(l.Slug)).ToDictionaryAsync(l => l.Slug, ct);
            var missing = areaSlugs.Where(s => !areas.ContainsKey(s)).ToList();
            if (missing.Count > 0) throw new InvalidOperationException($"Property demo: areas missing from the reference data: {string.Join(", ", missing)}");
            var types = await db.PropertyTypes.ToDictionaryAsync(t => t.Slug, t => t.Id, ct);
            var amenities = await db.Amenities.ToDictionaryAsync(a => a.Slug, a => a.Id, ct);

            // ---- Agency, owner's profile, team, verification ----
            var verifiedAt = Now.AddDays(-150);
            var agency = await db.AgencyProfiles.FirstAsync(ct);
            agency.Kind = AgencyKind.Agency;
            agency.LogoUrl = logoUrl;
            agency.Phone = "+2348091234560";
            agency.Email = DemoKit.BulkEmail("hello.havenproperties");
            agency.Address = "Plot 5, Admiralty Way, Lekki Phase 1, Lagos";
            agency.Bio = "Haven Properties lets, sells and manages homes across Lagos and Abuja: family homes in Lekki and Gwarinpa, serviced flats " +
                         "in Oniru and Jabi, short-lets on the Island and our own Haven Court estate in Sangotedo. Every listing is inspected by our team.";
            agency.VerifiedAt = verifiedAt;
            var ownerAgent = await db.AgentProfiles.FirstAsync(a => a.UserId == kit.Owner.Id, ct);
            ownerAgent.Bio = "Principal agent. Twelve years selling and letting homes in Ikoyi, Lekki and Banana Island.";
            ownerAgent.Phone = "+2348091234561";
            ownerAgent.WhatsApp = "+2348091234561";
            ownerAgent.LicenceNo = "LASRERA/AG/2019/0412";
            ownerAgent.VerifiedAt = verifiedAt;
            db.VerificationRequests.Add(new VerificationRequest
            {
                TenantId = T, Kind = AgencyKind.Agency, SubmittedBy = kit.Owner.Id, LicenceNo = ownerAgent.LicenceNo, Status = VerificationStatus.Approved,
                ReviewedAt = verifiedAt, CreatedAt = verifiedAt.AddDays(-2),
                Documents = [new VerificationDocument { Label = "ID document", Key = DocumentKey, ContentType = "image/png", FileName = "id-document.png" }],
            });

            (string Bio, string? Licence)[] bios =
            [
                ("Lettings lead for Lekki, Yaba and Ikeja. Viewings on weekdays and Saturday mornings.", "LASRERA/AG/2021/1187"),
                ("Covers Maitama, Wuse, Jabi and Gwarinpa. Previously with a developer in Katampe.", null),
                ("Runs our short-lets on the Island: check-ins, cleaning and guest questions.", null),
            ];
            var agents = new List<AgentProfile> { ownerAgent };
            for (var i = 0; i < agentsPeople.Count; i++)
            {
                var p = agentsPeople[i];
                db.Memberships.Add(new Membership { TenantId = T, UserId = p.User.Id, Role = MemberRole.Staff, CreatedAt = Now.AddDays(-200 + i * 20) });
                var agent = new AgentProfile
                {
                    TenantId = T, UserId = p.User.Id, DisplayName = p.Name, Slug = await AgentSlugAsync(db, p.Name, ct), Bio = bios[i].Bio, Phone = p.Phone,
                    WhatsApp = p.Phone, LicenceNo = bios[i].Licence, CreatedAt = Now.AddDays(-200 + i * 20),
                };
                agents.Add(agent);
                db.AgentProfiles.Add(agent);
            }

            // ---- Viewing windows ----
            var slots = new List<InspectionSlot>();
            foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
                slots.Add(Slot(agents[Lettings], day, 10, 16, 30));
            slots.Add(Slot(agents[Lettings], DayOfWeek.Saturday, 10, 14, 60));
            slots.Add(Slot(agents[Abuja], DayOfWeek.Tuesday, 11, 15, 30));
            slots.Add(Slot(agents[Abuja], DayOfWeek.Thursday, 11, 15, 30));
            slots.Add(Slot(agents[Owner], DayOfWeek.Wednesday, 12, 16, 60));
            db.InspectionSlots.AddRange(slots);

            // ---- The estate (developer project) ----
            var sangotedo = areas["sangotedo-lagos"];
            var project = new DevelopmentProject
            {
                TenantId = T, AgentProfileId = ownerAgent.Id, Name = "Haven Court Estate", Slug = "haven-court-estate",
                Description = "A gated estate of 48 terraces and semi-detached duplexes off the Lekki-Epe Expressway in Sangotedo, ten minutes from " +
                              "Novare Mall. Paved roads, central water treatment, a solar-backed power supply for the street lights and a children's play area.",
                LocationId = sangotedo.Id, Address = "Haven Court, off Lekki-Epe Expressway, Sangotedo, Lagos",
                Point = ListingStudioService.PointAt(sangotedo.Centre!.Y + 0.004, sangotedo.Centre.X - 0.003), Stage = ProjectStage.UnderConstruction,
                Phases =
                [
                    new ProjectPhase { Name = "Phase 1", Status = PhaseStatus.Completed, Completion = "Q2 2026", Description = "24 terraces, all allocated and handed over." },
                    new ProjectPhase { Name = "Phase 2", Status = PhaseStatus.UnderConstruction, Completion = "Q3 2027", Description = "16 terraces at roofing stage." },
                    new ProjectPhase { Name = "Phase 3", Status = PhaseStatus.Planned, Completion = "2028", Description = "8 semi-detached duplexes facing the park." },
                ],
                HouseTypes =
                [
                    new ProjectHouseType { Name = "3 bedroom terrace", Bedrooms = 3, SizeSqm = 180, PriceMinor = 75_000_000_00, UnitsAvailable = 6 },
                    new ProjectHouseType { Name = "4 bedroom terrace", Bedrooms = 4, SizeSqm = 240, PriceMinor = 95_000_000_00, UnitsAvailable = 4 },
                    new ProjectHouseType { Name = "4 bedroom semi-detached duplex", Bedrooms = 4, SizeSqm = 300, PriceMinor = 130_000_000_00, UnitsAvailable = 8 },
                ],
                PaymentPlans =
                [
                    new ProjectPaymentPlan { Name = "Outright payment", DepositPercent = 100, Months = 0, Note = "5% discount on the list price." },
                    new ProjectPaymentPlan { Name = "12-month plan", DepositPercent = 30, Months = 12 },
                    new ProjectPaymentPlan { Name = "24-month plan", DepositPercent = 40, Months = 24, Note = "Prices are 10% higher on the 24-month plan." },
                ],
                Status = ProjectStatus.Active, PublishedAt = Now.AddDays(-120), CreatedAt = Now.AddDays(-125),
            };
            db.DevelopmentProjects.Add(project);
            (int Photo, string Caption)[] gallery = [(Exterior, "Phase 1 terraces at handover"), (EstateGate, "The estate gate and gatehouse"), (OpenPlot, "Phase 3 site, cleared and fenced")];
            for (var i = 0; i < gallery.Length; i++)
            {
                var m = new ProjectMedia
                {
                    TenantId = T, ProjectId = project.Id, OriginalKey = "", FileName = $"site-{i + 1}.jpg", Caption = gallery[i].Caption,
                    ThumbUrl = photoUrls[gallery[i].Photo], CardUrl = photoUrls[gallery[i].Photo], FullUrl = photoUrls[gallery[i].Photo],
                    Width = 1200, Height = 800, Position = i, Status = MediaStatus.Ready, CreatedAt = project.CreatedAt.AddDays(1),
                };
                m.OriginalKey = $"property/{T}/projects/{project.Id}/{m.Id:N}-original.jpg";
                db.ProjectMedia.Add(m);
            }

            // ---- Listings, photos, costs, amenities ----
            var listings = new List<(Spec Spec, Listing Listing)>();
            var usedSlugs = new HashSet<string>();
            var mediaCount = 0;
            for (var i = 0; i < Specs.Length; i++)
            {
                var s = Specs[i];
                var area = areas[s.Area];
                var street = kit.Pick(Streets[s.Area]);
                var slug = Slugs.From(s.Title);
                for (var n = 2; !usedSlugs.Add(slug); n++) slug = $"{Slugs.From(s.Title)}-{n}";
                var listing = new Listing
                {
                    TenantId = T, AgentProfileId = agents[s.Agent].Id, Title = s.Title, Slug = slug, Description = Describe(s, area.Name), Purpose = s.Purpose,
                    PropertyTypeId = types[s.Type], LocationId = area.Id, Address = s.Type == "land" ? street : $"{kit.Between(2, 48)} {street}",
                    Point = ListingStudioService.PointAt(area.Centre!.Y + (Rng.NextDouble() - 0.5) * 0.012, area.Centre.X + (Rng.NextDouble() - 0.5) * 0.012),
                    PriceMinor = s.Naira * 100, PricePeriod = s.Purpose switch { ListingPurpose.Rent => PricePeriod.Year, ListingPurpose.Sale => PricePeriod.Total, _ => PricePeriod.Night },
                    Bedrooms = s.Beds, Bathrooms = s.Baths, Toilets = s.Beds == 0 ? s.Baths : s.Baths + 1, SizeSqm = s.Sqm, Furnished = s.Furnished,
                    ProjectId = s.Unit ? project.Id : null, Status = s.Status,
                };
                if (s.Tour)
                {
                    var tour = TourLinks.Parse(TourLink);
                    (listing.TourUrl, listing.TourProvider, listing.TourId) = (tour.CanonicalUrl ?? TourLink, tour.Provider, tour.Id);
                }
                if (s.Purpose == ListingPurpose.ShortLet)
                {
                    listing.CleaningFeeMinor = (s.Beds >= 3 ? 25_000 : s.Beds == 2 ? 15_000 : 10_000) * 100L;
                    listing.MinNights = s.Beds >= 3 ? 2 : 1;
                    listing.MaxGuests = Math.Max(2, s.Beds * 2);
                    listing.CheckInTime = "14:00";
                    listing.CheckOutTime = "12:00";
                    listing.HouseRules = "No parties or events. No smoking indoors. Quiet hours from 10pm. Visitors must be registered at the gate.";
                }
                Publish(listing, s, expiryDays);
                var position = 0;
                foreach (var c in Costs(s))
                    listing.Costs.Add(new ListingCost { TenantId = T, ListingId = listing.Id, Kind = c.Kind, Label = c.Label, AmountMinor = c.Naira * 100, Position = position++, CreatedAt = listing.CreatedAt });
                foreach (var a in s.Amenities.Distinct())
                    listing.Amenities.Add(new ListingAmenity { TenantId = T, ListingId = listing.Id, AmenityId = amenities[a], CreatedAt = listing.CreatedAt });
                var pics = PhotosFor(s, i);
                for (var p = 0; p < pics.Length; p++)
                {
                    var m = new ListingMedia
                    {
                        TenantId = T, ListingId = listing.Id, OriginalKey = "", FileName = $"IMG_{2040 + i * 7 + p}.jpg", ThumbUrl = photoUrls[pics[p]],
                        CardUrl = photoUrls[pics[p]], FullUrl = photoUrls[pics[p]], Width = 1200, Height = 800, Position = p, Status = MediaStatus.Ready,
                        CreatedAt = listing.CreatedAt,
                    };
                    m.OriginalKey = $"property/{T}/{listing.Id}/{m.Id:N}-original.jpg"; // never stored: the processor deletes originals
                    db.ListingMedia.Add(m);
                    mediaCount++;
                }
                listings.Add((s, listing));
                db.Listings.Add(listing);
            }
            Listing L(string title) => listings.First(x => x.Spec.Title == title).Listing;
            var published = listings.Where(x => x.Listing.FirstPublishedAt is not null).ToList();

            // ---- Enquiries (every demo seeker makes at least one, so their accounts are named by the agency) ----
            var enquiries = new List<Enquiry>();
            var k = 0;
            foreach (var (s, listing) in published)
            {
                var (from, to) = StatWindow(listing);
                var n = listing.Status == ListingStatus.Active ? kit.Between(1, 2) : 1;
                for (var j = 0; j < n; j++)
                {
                    var day = from.AddDays(kit.Between(0, to.DayNumber - from.DayNumber));
                    var at = DemoKit.At(day, kit.Between(8, 21), kit.Pick([0, 10, 25, 40, 55]));
                    if (at > Now) at = Now.AddMinutes(-kit.Between(30, 300));
                    (AppUser User, string Phone)? who = k < seekers.Count || !kit.Chance(0.25) ? seekers[k % seekers.Count] : null; // some enquire without signing in
                    k++;
                    var message = s.Purpose switch
                    {
                        ListingPurpose.Sale => kit.Pick(SaleMessages),
                        ListingPurpose.ShortLet => kit.Pick(StayMessages),
                        _ => kit.Pick(EnquiryMessages),
                    };
                    enquiries.Add(Enquiry(listing.Id, null, listing.AgentProfileId, who?.User, who?.User.FullName ?? RandomName(), who?.Phone ?? DemoNames.Phone(Rng), message, at));
                }
            }
            enquiries.Add(Enquiry(L("3 bedroom flat with BQ in Lekki Phase 1").Id, null, agents[Lettings].Id, seeker, seeker.FullName, seekerPhone,
                "Hi, I'm interested in this flat. Is the BQ self-contained, and can I view it on Saturday?", Now.AddDays(-12)));
            enquiries.Add(Enquiry(L("4 bedroom duplex with BQ in Maitama").Id, null, agents[Abuja].Id, seeker, seeker.FullName, seekerPhone,
                "Good morning. My company is moving me to Abuja. Is the landlord open to a two-year lease?", Now.AddDays(-20)));
            for (var j = 0; j < ProjectMessages.Length; j++)
            {
                var who = seekers[(j * 5 + 3) % seekers.Count];
                enquiries.Add(Enquiry(null, project.Id, ownerAgent.Id, who.User, who.User.FullName, who.Phone, ProjectMessages[j], Now.AddDays(-kit.Between(1, 40)).AddHours(-kit.Between(0, 8))));
            }
            foreach (var e in enquiries)
            {
                var age = Now - e.CreatedAt;
                e.Status = age < TimeSpan.FromDays(3) ? EnquiryStatus.New
                    : age < TimeSpan.FromDays(14) ? (kit.Chance(0.4) ? EnquiryStatus.New : EnquiryStatus.Replied)
                    : (kit.Chance(0.6) ? EnquiryStatus.Closed : EnquiryStatus.Replied);
            }
            // At least one of each state, whatever the dates fell on.
            enquiries[0].Status = EnquiryStatus.New;
            enquiries[1].Status = EnquiryStatus.Replied;
            enquiries[2].Status = EnquiryStatus.Closed;
            db.Enquiries.AddRange(enquiries);

            // ---- Daily stats (views and clicks; enquiries counted from the enquiries above) ----
            var stats = new List<ListingStatDay>();
            var enquiryDays = enquiries.Where(e => e.ListingId is not null).GroupBy(e => (e.ListingId!.Value, LagosDay(e.CreatedAt))).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (s, listing) in published)
            {
                var (from, to) = StatWindow(listing);
                var popular = s.Purpose == ListingPurpose.ShortLet || s.Naira >= 100_000_000 || s.Tour ? 2 : 1;
                var views = 0;
                for (var day = from; day <= to; day = day.AddDays(1))
                {
                    var v = kit.Between(3, 18) * popular;
                    views += v;
                    stats.Add(new ListingStatDay
                    {
                        TenantId = T, ListingId = listing.Id, Day = day, Views = v, WhatsAppClicks = kit.Between(0, v / 6), CallClicks = kit.Between(0, v / 10),
                        Enquiries = enquiryDays.GetValueOrDefault((listing.Id, day)), CreatedAt = DemoKit.At(day, 8),
                    });
                }
                listing.ViewsCount = views;
            }

            // ---- Viewings: past (done, no-show, cancelled) and upcoming (requested, confirmed) at the agents' window times ----
            var inspections = new List<Inspection>();
            var lettings = published.Where(x => x.Listing.AgentProfileId == agents[Lettings].Id && x.Listing.Status == ListingStatus.Active).Select(x => x.Listing).ToList();
            var abujaHomes = published.Where(x => x.Listing.AgentProfileId == agents[Abuja].Id && x.Spec.Purpose != ListingPurpose.ShortLet && x.Listing.Status == ListingStatus.Active)
                .Select(x => x.Listing).ToList();
            var viewers = 0;
            (AppUser User, string Phone) Viewer() => seekers[(viewers++ * 7 + 1) % seekers.Count];
            InspectionStatus[] past = [InspectionStatus.Done, InspectionStatus.Done, InspectionStatus.Done, InspectionStatus.NoShow, InspectionStatus.Done, InspectionStatus.Cancelled];
            var pastDay = Today.AddDays(-2);
            for (var j = 0; j < 14; j++)
            {
                while (pastDay.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) pastDay = pastDay.AddDays(-1);
                var (agent, homes) = j % 3 == 2 ? (agents[Abuja], abujaHomes) : (agents[Lettings], lettings);
                if (agent == agents[Abuja] && pastDay.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday)) { pastDay = pastDay.AddDays(-1); j--; continue; }
                var who = Viewer();
                inspections.Add(Inspection(kit.Pick(homes), agent, who.User, who.Phone, DemoKit.At(pastDay, kit.Between(11, 14), kit.Pick([0, 30])), past[j % past.Length], true));
                pastDay = pastDay.AddDays(-kit.Between(1, 3));
            }
            var taken = new HashSet<(Guid, DateTimeOffset)>();
            var upcomingDay = Today.AddDays(1);
            for (var j = 0; j < 9; j++)
            {
                while (upcomingDay.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) upcomingDay = upcomingDay.AddDays(1);
                var abuja = j % 3 == 2;
                if (abuja && upcomingDay.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday)) { upcomingDay = upcomingDay.AddDays(1); j--; continue; }
                var (agent, homes) = abuja ? (agents[Abuja], abujaHomes) : (agents[Lettings], lettings);
                var at = DemoKit.At(upcomingDay, kit.Between(11, 14), kit.Pick([0, 30]));
                if (!taken.Add((agent.Id, at))) { upcomingDay = upcomingDay.AddDays(1); j--; continue; }
                var who = Viewer();
                inspections.Add(Inspection(kit.Pick(homes), agent, who.User, who.Phone, at, j % 2 == 0 ? InspectionStatus.Confirmed : InspectionStatus.Requested, false));
                if (j % 2 == 1) upcomingDay = upcomingDay.AddDays(1);
            }
            // The seeker's own: a done viewing in Maitama and a confirmed one in Lekki (a free window time).
            var maitama = L("4 bedroom duplex with BQ in Maitama");
            var lastTuesday = Today.AddDays(-14);
            while (lastTuesday.DayOfWeek != DayOfWeek.Tuesday) lastTuesday = lastTuesday.AddDays(-1);
            inspections.Add(Inspection(maitama, agents[Abuja], seeker, seekerPhone, DemoKit.At(lastTuesday, 12), InspectionStatus.Done, true));
            var lekki = L("3 bedroom flat with BQ in Lekki Phase 1");
            var nextDay = Today.AddDays(3);
            while (nextDay.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) nextDay = nextDay.AddDays(1);
            var seekerAt = DemoKit.At(nextDay, 15, 30);
            while (!taken.Add((agents[Lettings].Id, seekerAt))) seekerAt = seekerAt.AddMinutes(-30);
            inspections.Add(Inspection(lekki, agents[Lettings], seeker, seekerPhone, seekerAt, InspectionStatus.Confirmed, false, "I'll come with my husband."));
            db.Inspections.AddRange(inspections);

            // ---- Short-let stays (paid on the record only), the host's earnings, closed dates ----
            var stays = new List<Stay>();
            var earnings = new List<Earning>();
            var shortLets = listings.Where(x => x.Spec.Purpose == ListingPurpose.ShortLet).Select(x => x.Listing).ToList();
            var guestIndex = 0;
            (AppUser User, string Phone) Guest() => seekers[(guestIndex++ * 5 + 2) % seekers.Count];
            var vi = L("2 bedroom waterfront short-let in Victoria Island");
            var lekkiStay = L("Cosy 1 bedroom short-let in Lekki Phase 1");
            foreach (var listing in shortLets)
            {
                var cursor = Today.AddDays(-kit.Between(80, 90));
                var cancelledOne = listing == lekkiStay;
                while (cursor < Today.AddDays(45))
                {
                    cursor = cursor.AddDays(kit.Between(2, 9));
                    var nights = Math.Max(listing.MinNights, kit.Between(2, 5));
                    var checkOut = cursor.AddDays(nights);
                    if (checkOut > Today.AddDays(50)) break;
                    var mine = listing == lekkiStay && cursor >= Today.AddDays(-45) && cursor <= Today.AddDays(-30) && !stays.Any(x => x.GuestUserId == seeker.Id)
                               || listing == vi && cursor >= Today.AddDays(15) && !stays.Any(x => x.GuestUserId == seeker.Id && x.CheckIn > Today);
                    var guest = mine ? (seeker, seekerPhone) : Guest();
                    var stay = Stay(listing, guest.Item1, guest.Item2, cursor, checkOut, Math.Min(listing.MaxGuests, kit.Between(1, 3)));
                    if (cancelledOne && cursor > Today.AddDays(-30) && cursor < Today && !mine)
                    {
                        // Cancelled by the guest more than 48 hours before arrival: refunded in full (on the record only).
                        stay.Status = StayStatus.Cancelled;
                        stay.CancelledAt = DemoKit.At(cursor.AddDays(-4), 10);
                        stay.CancelledBy = StayCanceller.Guest;
                        stay.RefundMinor = stay.TotalMinor;
                        stay.RefundAttempts = 1;
                        cancelledOne = false;
                    }
                    stays.Add(stay);
                    earnings.Add(EarningFor(stay, listing));
                    cursor = checkOut;
                }
            }
            db.Stays.AddRange(stays);
            db.Earnings.AddRange(earnings);
            var lastStay = stays.Where(x => x.ListingId == vi.Id).Max(x => x.CheckOut);
            db.StayBlocks.Add(new StayBlock { TenantId = T, ListingId = vi.Id, Start = lastStay.AddDays(3), End = lastStay.AddDays(6), Note = "Repainting and deep clean", CreatedAt = Now.AddDays(-6) });
            var penthouse = L("Luxury 3 bedroom penthouse short-let in Ikoyi");
            var lastPent = stays.Where(x => x.ListingId == penthouse.Id).Max(x => x.CheckOut);
            db.StayBlocks.Add(new StayBlock { TenantId = T, ListingId = penthouse.Id, Start = lastPent.AddDays(1), End = lastPent.AddDays(4), Note = "Owner using the flat", CreatedAt = Now.AddDays(-3) });

            // ---- Boosts: one running (featured), the rest finished ----
            var boosts = new List<Boost>
            {
                BoostFor(L("4 bedroom semi-detached duplex in Lekki"), "featured-30", Now.AddDays(-10)),
                BoostFor(L("4 bedroom terrace duplex in Ikoyi"), "featured-7", Now.AddDays(-60)),
                BoostFor(maitama, "top-7", Now.AddDays(-45)),
                BoostFor(lekkiStay, "featured-7", Now.AddDays(-25)),
            };
            db.Boosts.AddRange(boosts);

            // ---- Banner ads: two bookings that ran in past weeks, approved and paid (on the record only) ----
            var image = new BannerImage
            {
                TenantId = T, SlotCode = "search-top", OriginalKey = "", FileName = "haven-banner.png", Url = bannerUrl, Width = 1200, Height = 200,
                Status = MediaStatus.Ready, CreatedAt = Now.AddDays(-50),
            };
            image.OriginalKey = $"banners/{T}/{image.Id:N}-original.png";
            db.BannerImages.Add(image);
            var thisMonday = BannerRules.Monday(Today);
            var banners = new[] { Banner(image, thisMonday.AddDays(-35), 2, web), Banner(image, thisMonday.AddDays(-14), 1, web) };
            db.BannerBookings.AddRange(banners);
            var bannerStats = new List<BannerStatDay>();
            foreach (var b in banners)
                for (var day = b.StartsOn; day < b.EndsOn; day = day.AddDays(1))
                {
                    var shown = kit.Between(350, 900);
                    bannerStats.Add(new BannerStatDay { TenantId = T, BookingId = b.Id, Day = day, Impressions = shown, Clicks = kit.Between(3, shown / 40), CreatedAt = DemoKit.At(day, 9) });
                }
            db.BannerStats.AddRange(bannerStats);

            // ---- Reviews from people who really dealt with the agent (a completed stay, a done viewing, an old enquiry) ----
            var reviews = new List<AgentReview>();
            void Review(AgentProfile agent, AppUser user, ReviewBasis basis, DateTimeOffset after)
            {
                if (reviews.Any(r => r.AgentProfileId == agent.Id && r.UserId == user.Id)) return;
                var (rating, comment) = ReviewTexts[reviews.Count % ReviewTexts.Length];
                var at = after.AddDays(kit.Between(1, 4));
                if (at > Now) at = Now.AddHours(-kit.Between(2, 30));
                reviews.Add(new AgentReview
                {
                    TenantId = T, AgentProfileId = agent.Id, UserId = user.Id, UserName = user.FullName, Rating = rating, Comment = comment, Basis = basis,
                    CreatedAt = at,
                });
            }
            foreach (var st in stays.Where(x => x.Status == StayStatus.Completed).Take(4))
                Review(agents.First(a => a.Id == shortLets.First(l => l.Id == st.ListingId).AgentProfileId), Users(st.GuestUserId), ReviewBasis.Stay, DemoKit.At(st.CheckOut, 13));
            foreach (var i in inspections.Where(x => x.Status == InspectionStatus.Done).Take(4))
                Review(agents.First(a => a.Id == i.AgentProfileId), Users(i.SeekerUserId), ReviewBasis.Inspection, i.ScheduledAt);
            foreach (var e in enquiries.Where(x => x.UserId is not null && x.CreatedAt < Now.AddDays(-10) && x.AgentProfileId == ownerAgent.Id).Take(2))
                Review(ownerAgent, Users(e.UserId!.Value), ReviewBasis.Enquiry, e.CreatedAt.AddDays(1));
            db.AgentReviews.AddRange(reviews);
            foreach (var a in agents)
            {
                var mine = reviews.Where(r => r.AgentProfileId == a.Id).Select(r => r.Rating).ToList();
                a.RatingCount = mine.Count;
                a.RatingAverage = mine.Count == 0 ? 0 : Math.Round(mine.Average(), 1);
            }

            // ---- The seeker's own records (not the agency's: removal deletes them with the account) ----
            var saved = new[]
            {
                lekki, L("Serviced 2 bedroom apartment in Oniru"), L("4 bedroom semi-detached duplex in Lekki"), lekkiStay, maitama, L("3 bedroom flat in Wuse 2"),
            };
            for (var i = 0; i < saved.Length; i++)
                db.SavedListings.Add(new SavedListing { UserId = seeker.Id, ListingId = saved[i].Id, CreatedAt = Now.AddDays(-30 + i * 4) });
            db.SavedSearches.AddRange(
                new SavedSearch { UserId = seeker.Id, Name = "3 beds to rent in Lekki", Filter = new ListingFilter(ListingPurpose.Rent, "lekki-lagos", MaxPrice: 8_000_000_00, MinBeds: 3), Frequency = AlertFrequency.Off, LastSentAt = Now.AddDays(-25), CreatedAt = Now.AddDays(-25) },
                new SavedSearch { UserId = seeker.Id, Name = "Short-lets in Victoria Island", Filter = new ListingFilter(ListingPurpose.ShortLet, "victoria-island-lagos", Amenities: ["wi-fi"]), Frequency = AlertFrequency.Off, LastSentAt = Now.AddDays(-18), CreatedAt = Now.AddDays(-18) },
                new SavedSearch { UserId = seeker.Id, Name = "Homes to buy in Abuja", Filter = new ListingFilter(ListingPurpose.Sale, "abuja", MaxPrice: 150_000_000_00, MinBeds: 3, VerifiedOnly: true), Frequency = AlertFrequency.Off, LastSentAt = Now.AddDays(-9), CreatedAt = Now.AddDays(-9) });

            await db.SaveChangesAsync(ct);
            await DemoKit.BulkInsertAsync(db, stats, ct);

            report.Count("property agents", agents.Count);
            report.Count("property listings", listings.Count);
            report.Count("property photos", mediaCount);
            report.Count("property enquiries", enquiries.Count);
            report.Count("property viewings", inspections.Count);
            report.Count("property stays", stays.Count);
            report.Count("property stat days", stats.Count);
            report.Count("property boosts", boosts.Count);
            report.Count("property banner bookings", banners.Length);
            report.Count("property reviews", reviews.Count);
            report.Count("property projects", 1);
        }

        private AppUser Users(Guid id) => id == seeker.Id ? seeker : seekers.First(s => s.User.Id == id).User;

        private string RandomName() => $"{(kit.Chance(0.5) ? kit.Pick(DemoNames.Female) : kit.Pick(DemoNames.Male))} {kit.Pick(DemoNames.Surnames)}";

        private InspectionSlot Slot(AgentProfile agent, DayOfWeek day, int from, int to, int minutes) =>
            new() { TenantId = T, AgentProfileId = agent.Id, Weekday = day, Start = new TimeOnly(from, 0), End = new TimeOnly(to, 0), SlotMinutes = minutes, CreatedAt = Now.AddDays(-140) };

        /// <summary>Dates as the publishing rules leave them: a verified agency's listing went live at once, for the plan's term.</summary>
        private void Publish(Listing l, Spec s, int expiryDays)
        {
            if (s.Status == ListingStatus.Draft)
            {
                l.CreatedAt = Now.AddDays(-2).AddHours(-3);
                return;
            }
            // Live for over a month (so the last 30 days of stats and leads all fall in it, and no saved-search alert is due for it).
            var firstDaysAgo = s.Unit ? 118 : kit.Between(35, 160);
            var first = Now.AddDays(-firstDaysAgo).AddMinutes(-kit.Between(0, 600));
            l.FirstPublishedAt = first;
            switch (s.Status)
            {
                case ListingStatus.Expired:
                    l.PublishedAt = Now.AddDays(-expiryDays - 6);
                    l.LastConfirmedAt = l.PublishedAt;
                    l.ExpiresAt = l.PublishedAt.Value.AddDays(expiryDays);
                    l.ExpiryWarnedAt = l.ExpiresAt.Value - PropertyRules.ExpiryWarning;
                    if (l.FirstPublishedAt > l.PublishedAt) l.FirstPublishedAt = l.PublishedAt;
                    break;
                default:
                    // The current term started at most (term - 10) days ago (a renewal restarts it), so live listings aren't about to expire.
                    var termDays = Math.Min(firstDaysAgo, kit.Between(3, Math.Max(4, expiryDays - 10)));
                    l.PublishedAt = Now.AddDays(-termDays).AddMinutes(-kit.Between(0, 300));
                    if (l.PublishedAt < first) l.PublishedAt = first;
                    l.LastConfirmedAt = l.PublishedAt;
                    l.ExpiresAt = l.PublishedAt.Value.AddDays(expiryDays);
                    break;
            }
            l.CreatedAt = l.FirstPublishedAt.Value.AddHours(-kit.Between(1, 30));
            l.UpdatedAt = l.PublishedAt;
        }

        /// <summary>The Lagos days a listing was live in the last 30 days (stats and enquiries fall in it).</summary>
        private (DateOnly From, DateOnly To) StatWindow(Listing l)
        {
            var from = LagosDay(l.FirstPublishedAt!.Value);
            if (from < Today.AddDays(-29)) from = Today.AddDays(-29);
            var to = l.Status == ListingStatus.Expired ? LagosDay(l.ExpiresAt!.Value) : Today;
            if (to < from) to = from;
            return (from, to);
        }

        private static IEnumerable<(CostKind Kind, string Label, long Naira)> Costs(Spec s)
        {
            switch (s.Purpose)
            {
                case ListingPurpose.Rent:
                    yield return (CostKind.AgencyFee, "Agency fee (10%)", s.Naira / 10);
                    yield return (CostKind.LegalFee, "Legal fee (10%)", s.Naira / 10);
                    yield return (CostKind.Caution, "Caution deposit", Math.Max(100_000, s.Naira / 12 / 10_000 * 10_000));
                    if (s.Amenities.Contains("serviced") || s.Naira >= 5_000_000)
                        yield return (CostKind.ServiceCharge, "Service charge (yearly)", Math.Max(250_000, s.Naira * 15 / 100 / 50_000 * 50_000));
                    break;
                case ListingPurpose.Sale:
                    yield return (CostKind.AgencyFee, "Agency fee (5%)", s.Naira / 20);
                    yield return (CostKind.LegalFee, "Legal fee (5%)", s.Naira / 20);
                    break;
                default:
                    yield return (CostKind.Caution, "Refundable caution deposit", s.Naira >= 150_000 ? 200_000 : 100_000);
                    break;
            }
        }

        private int[] PhotosFor(Spec s, int index) => s.Type switch
        {
            "land" => [OpenPlot, EstateGate, Exterior],
            "office" or "shop" => [OfficeFloor, Exterior, EstateGate],
            _ => [Exterior, LivingRoom, Kitchen, index % 2 == 0 ? MasterBedroom : Bedroom, s.Amenities.Contains("pool") ? Pool : Extras[index % Extras.Length]],
        };

        private static readonly int[] Extras = [Bathroom, Balcony, Dining];

        private static string Describe(Spec s, string area)
        {
            var kind = s.Type switch
            {
                "land" => $"A {s.Sqm:N0} sqm plot in {area} with a registered survey and clean title. The land is dry, fenced and ready to build on.",
                "office" => $"A {s.Sqm:N0} sqm open office floor in {area} with a lift, a backup generator and dedicated parking for staff and visitors.",
                "shop" => $"A {s.Sqm:N0} sqm ground-floor shop on a busy stretch of {area}, good for a pharmacy, a boutique or a phone shop.",
                _ => $"A {(s.Furnished ? "fully furnished " : "")}{s.Beds} bedroom home in {area}, {s.Baths} bathrooms" +
                     (s.Sqm is { } sqm ? $", about {sqm:N0} sqm" : "") + ". " +
                     (s.Purpose == ListingPurpose.ShortLet
                         ? "Fast Wi-Fi, a smart TV, a fully equipped kitchen and fresh linen; cleaned between every stay. Steady power with inverter backup."
                         : "Spacious rooms with plenty of natural light, a fitted kitchen and good wardrobes. Quiet, secure street with regular water supply."),
            };
            var amenities = s.Amenities.Length == 0 ? "" : " Amenities: " + string.Join(", ", s.Amenities.Select(a => a.Replace('-', ' '))) + ".";
            return kind + amenities + " Viewing by appointment with the listing agent.";
        }

        private Enquiry Enquiry(Guid? listingId, Guid? projectId, Guid agentId, AppUser? user, string name, string phone, string message, DateTimeOffset at) => new()
        {
            TenantId = T, ListingId = listingId, ProjectId = projectId, AgentProfileId = agentId, UserId = user?.Id, Name = name, Phone = phone,
            Email = user?.Email, Message = message, CreatedAt = at,
        };

        private Inspection Inspection(Listing listing, AgentProfile agent, AppUser who, string phone, DateTimeOffset at, InspectionStatus status, bool past,
            string? notes = null)
        {
            var requested = at.AddDays(-kit.Between(2, 6));
            if (requested > Now) requested = Now.AddHours(-kit.Between(1, 20));
            return new()
            {
                TenantId = T, ListingId = listing.Id, AgentProfileId = agent.Id, SeekerUserId = who.Id, SeekerName = who.FullName, SeekerPhone = phone,
                ScheduledAt = at, Status = status, Notes = notes ?? (kit.Chance(0.3) ? "Please call when you're at the gate." : null), ReminderSent = past,
                CreatedAt = requested,
            };
        }

        private Stay Stay(Listing listing, AppUser guest, string phone, DateOnly checkIn, DateOnly checkOut, int guests)
        {
            var q = PropertyRules.Quote(listing.PriceMinor, listing.CleaningFeeMinor, checkIn, checkOut);
            var booked = DemoKit.At(checkIn.AddDays(-kit.Between(4, 20)), kit.Between(8, 22), kit.Between(0, 59));
            if (booked > Now) booked = Now.AddHours(-kit.Between(2, 72));
            var stay = new Stay
            {
                TenantId = T, ListingId = listing.Id, GuestUserId = guest.Id, GuestName = guest.FullName, GuestPhone = phone, CheckIn = checkIn, CheckOut = checkOut,
                Guests = guests, Nights = q.Nights, NightlyMinor = listing.PriceMinor, CleaningMinor = q.CleaningMinor, TotalMinor = q.TotalMinor,
                CommissionMinor = PropertyRules.Commission(q.TotalMinor), Currency = listing.Currency, HoldExpiresAt = booked + PropertyRules.StayHold,
                Reference = "", Provider = "paystack", PaidAt = booked.AddMinutes(4), CreatedAt = booked,
                Status = checkOut <= Today ? StayStatus.Completed : StayStatus.Confirmed,
            };
            stay.Reference = $"stay_{stay.Id:N}";
            return stay;
        }

        /// <summary>The host's earning, as confirming the stay writes it (reversed when the stay was refunded in full).</summary>
        private Earning EarningFor(Stay stay, Listing listing)
        {
            var midnight = stay.CheckIn.ToDateTime(TimeOnly.MinValue);
            return new Earning
            {
                TenantId = T, Source = EarningSource.Stay, SourceId = stay.Id, Description = $"{listing.Title}, {stay.CheckIn:d MMM} to {stay.CheckOut:d MMM yyyy}",
                UserId = stay.GuestUserId, GrossMinor = stay.TotalMinor, FeePercent = PropertyRules.CommissionPercent, FeeMinor = stay.CommissionMinor,
                NetMinor = stay.TotalMinor - stay.CommissionMinor,
                AvailableAt = (new DateTimeOffset(midnight, InspectionService.Zone.GetUtcOffset(midnight)) + PropertyRules.HostPayoutDelay).ToUniversalTime(),
                Reversed = stay.Status == StayStatus.Cancelled && stay.RefundMinor >= stay.TotalMinor, CreatedAt = stay.PaidAt!.Value,
            };
        }

        /// <summary>A paid boost as confirming it leaves it; the listing's featured (or top) date is the boost's end.</summary>
        private Boost BoostFor(Listing listing, string code, DateTimeOffset paidAt)
        {
            var option = BoostService.Options.First(o => o.Code == code);
            var ends = paidAt.AddDays(option.Days);
            var boost = new Boost
            {
                TenantId = T, ListingId = listing.Id, Code = option.Code, Kind = option.Kind, Days = option.Days, AmountMinor = option.PriceMinor,
                Currency = option.Currency, Reference = "", Provider = "paystack", BuyerUserId = kit.Owner.Id, PaidAt = paidAt, EndsAt = ends,
                Status = ends > Now ? BoostStatus.Active : BoostStatus.Expired, CreatedAt = paidAt.AddMinutes(-3),
            };
            boost.Reference = $"bst_{boost.Id:N}";
            if (option.Kind == BoostKind.Top) { if (listing.TopUntil is null || listing.TopUntil < ends) listing.TopUntil = ends; }
            else if (listing.FeaturedUntil is null || listing.FeaturedUntil < ends) listing.FeaturedUntil = ends;
            return boost;
        }

        private BannerBooking Banner(BannerImage image, DateOnly startsOn, int weeks, string web)
        {
            var slot = BannerRules.Slot("search-top")!;
            var booked = DemoKit.At(startsOn.AddDays(-10), 11);
            var booking = new BannerBooking
            {
                TenantId = T, SlotCode = slot.Code, StartsOn = startsOn, Weeks = weeks, EndsOn = startsOn.AddDays(7 * weeks), ImageId = image.Id,
                ImageUrl = image.Url!, LinkUrl = $"{web}/agencies/{tenant.Slug}", AltText = "Haven Properties: homes to rent, buy and short-let in Lagos and Abuja",
                AmountMinor = slot.WeeklyPriceMinor * weeks, Currency = slot.Currency, Reference = "", Provider = "paystack", BuyerUserId = kit.Owner.Id,
                Status = BannerStatus.Approved, HoldExpiresAt = booked + BannerRules.Hold, PaidAt = booked.AddMinutes(5), ReviewedAt = booked.AddDays(1),
                CreatedAt = booked,
            };
            booking.Reference = $"ban_{booking.Id:N}";
            return booking;
        }

        private static async Task<string> AgentSlugAsync(AppDbContext db, string name, CancellationToken ct)
        {
            var baseSlug = Slugs.From(name);
            var slug = baseSlug;
            for (var i = 2; await db.AgentProfiles.IgnoreQueryFilters().AnyAsync(a => a.Slug == slug, ct) || db.AgentProfiles.Local.Any(a => a.Slug == slug); i++)
                slug = $"{baseSlug}-{i}";
            return slug;
        }
    }
}
