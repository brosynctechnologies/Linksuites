using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Invoices;
using Saas.Domain.Core;
using Saas.Domain.Invoices;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// InvoiceLink demo data: a Lagos design and IT services studio with a full letterhead (logo, signature and stamp stored where uploads
/// put them), about 60 clients (a few abroad, billed in USD, GBP or EUR at a fixed rate per document, as the app saves one), six months
/// of invoices in every state with their payments and reminders, quotes (converted, accepted, declined, expired), recurring schedules,
/// and expenses with private receipt images. Amounts come from <see cref="InvoiceMath"/> exactly as the services compute them, numbers
/// follow the services' formats and the business's counters are moved past them. Public links get fresh random tokens (they are secrets);
/// everything else uses only the kit's fixed-seed random source, so every run makes the same studio.
/// </summary>
public sealed class InvoiceDemoSeeder : IDemoSeeder
{
    public string Product => Products.Invoices;

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var tenant = await kit.CreateBusinessAsync("invoices:main", "Demo Brightwave Digital Studio", "demo-brightwave-digital", ct);
        report.TenantIds.Add(tenant.Id);
        report.Logins.Add(new DemoLogin(tenant.Name, "Managing director (owner)", kit.Owner.Email!));
        await new StudioSeed(kit, tenant, report).RunAsync(ct);
        return report;
    }

    // ---------- What the studio sells ----------

    internal sealed record Service(string Name, string Description, long PriceMinor, string Unit, bool Taxed, int MinQty = 1, int MaxQty = 1);

    private static readonly Service[] Services =
    [
        new("Logo design", "Three concepts, two rounds of revisions, final files in all formats", 25_000_000, "project", true),
        new("Brand identity package", "Logo, colour palette, typography, stationery and brand guide", 85_000_000, "project", true),
        new("Website design and build (5 pages)", "Responsive website on our CMS, contact form, basic SEO", 120_000_000, "project", true),
        new("E-commerce website", "Online store with Paystack checkout, product catalogue and order emails", 350_000_000, "project", true),
        new("Website maintenance (monthly)", "Updates, backups, uptime monitoring and small content changes", 7_500_000, "month", true),
        new("Domain and hosting (annual)", ".com.ng domain, business hosting and SSL for one year", 6_500_000, "year", true),
        new("Mobile app UI design", "User flows, wireframes and high-fidelity screens for iOS and Android", 180_000_000, "project", true),
        new("IT support retainer (monthly)", "On-site and remote support for up to 15 users", 25_000_000, "month", true),
        new("Laptop setup and configuration", "OS, office apps, antivirus and backup set up per laptop", 2_500_000, "laptop", true, 2, 12),
        new("Office network installation", "Structured cabling, router, two access points and configuration", 45_000_000, "site", true),
        new("Social media design pack (12 posts)", "Twelve branded post designs with captions", 9_000_000, "pack", true),
        new("Senior developer (day rate)", "Senior full-stack developer, per day", 15_000_000, "day", true, 2, 10),
        new("IT consulting (per hour)", "Technology advice and planning sessions", 3_500_000, "hour", true, 2, 12),
        new("Google Workspace setup (per user)", "Account, email migration and training per user", 1_500_000, "user", true, 5, 25),
        new("Business cards design and print (box of 100)", "Design plus 100 cards on 350gsm matte", 1_200_000, "box", true, 2, 10),
        new("CCTV installation (4 cameras)", "Four HD cameras, recorder, mobile viewing set up", 65_000_000, "site", true),
        new("Staff IT training (half day)", "Cyber-safety and productivity training session", 20_000_000, "session", true),
    ];

    private const int Logo = 0, Brand = 1, Website = 2, Shop = 3, Maintenance = 4, Hosting = 5, AppUi = 6, Retainer = 7, Laptops = 8,
        Network = 9, Social = 10, DevDays = 11, Consulting = 12, Workspace = 13, Cards = 14, Cctv = 15, Training = 16;

    /// <summary>Clients: a company, its contact and its area; foreign ones carry their country and currency.</summary>
    internal sealed record ClientSpec(string Name, string? Contact, string Area, string Currency = "NGN", string? Country = null, string? Phone = null);

    private static readonly ClientSpec[] Companies =
    [
        new("Adeyemi & Partners Legal Practitioners", "Funke Adeyemi (Head of chambers)", "Bode Thomas Street, Surulere"),
        new("Okonkwo Haulage and Logistics Ltd", "Chinedu Okonkwo (MD)", "Apapa-Oshodi Expressway, Isolo"),
        new("Sapphire Bloom Events", "Temitope Balogun (Creative lead)", "Admiralty Way, Lekki"),
        new("Greenleaf Agro Foods Ltd", "Musa Garba (Operations)", "Agege Motor Road, Mushin"),
        new("Eko Harbour Properties Ltd", "Yetunde Akinola (Marketing)", "Akin Adesola Street, Victoria Island"),
        new("Olumo Rock Engineering Ltd", "Segun Ojo (Admin manager)", "Ogudu Road, Ojota"),
        new("Bluewater Fisheries Nigeria Ltd", "Effiong Bassey (Finance)", "Badagry Expressway, Festac"),
        new("Ivory Lane Pharmacy", "Ngozi Eze (Superintendent pharmacist)", "Opebi Road, Ikeja"),
        new("Kolanut Media Productions", "Kayode Afolabi (Producer)", "Herbert Macaulay Way, Yaba"),
        new("Lekki Smiles Dental Clinic", "Dr. Ifeoma Nwosu (Clinic director)", "Admiralty Way, Lekki"),
        new("Mainland Auto Spares Ltd", "Ikenna Okeke (Owner)", "Ikorodu Road, Maryland"),
        new("Nkem Couture Fashion House", "Nkem Ogbonna (Creative director)", "Awolowo Road, Ikoyi"),
        new("Obudu Highlands Resort", "Imaobong Edet (Guest relations)", "Adeola Odeku Street, Victoria Island"),
        new("Palmview Montessori School", "Mrs. Bukola Adeleke (Head teacher)", "Isheri Road, Ojodu"),
        new("Amina Royal Catering Services", "Amina Suleiman (Owner)", "Ago Palace Way, Okota"),
        new("Riverside Cooperative Thrift Society", "Godwin Okpara (Secretary)", "Ipaja Road, Egbeda"),
        new("Sahel Grains and Commodities Ltd", "Abubakar Yakubu (Head of sales)", "Obafemi Awolowo Way, Ikeja"),
        new("Yaba Tech Co-working Hub", "Damilare Ilori (Community manager)", "Herbert Macaulay Way, Yaba"),
        new("Unity Bridge Cleaning Services", "Esther Umoh (Operations)", "Ikotun-Egbe Road, Ikotun"),
        new("Victoria Crest Serviced Apartments", "Olumide Ajayi (General manager)", "Adeola Odeku Street, Victoria Island"),
        new("Wazobia Pot Restaurant", "Chioma Amadi (Owner)", "Allen Avenue, Ikeja"),
        new("Yankari Trails Travel and Tours", "Hassan Bello (Director)", "Awolowo Road, Ikoyi"),
        new("Ikoyi Wellness Spa", "Morenike Oladipo (Manager)", "Awolowo Road, Ikoyi"),
        new("Badagry Heritage Foundation", "Rotimi Fashola (Programme officer)", "Badagry Expressway, Festac"),
        new("Calabar Spice Kitchen", "Ekaette Ekpo (Chef-owner)", "Lekki-Epe Expressway, Ajah"),
        new("Delta Creek Marine Services Ltd", "Efosa Igbinedion (Procurement)", "Akin Adesola Street, Victoria Island"),
        new("Ebony Hair Studio", "Favour Okoro (Owner)", "Ogudu Road, Ojota"),
        new("Festac Pharma Distributors Ltd", "Uchenna Nwachukwu (Finance)", "Badagry Expressway, Festac"),
        new("Gbenga Ola Architects", "Gbenga Olatunji (Principal)", "Opebi Road, Ikeja"),
        new("Harmony Hospital Ajah", "Dr. Halima Danjuma (Medical director)", "Lekki-Epe Expressway, Ajah"),
        new("Ibadan Road Print Works Ltd", "Tunde Ogundipe (MD)", "Ikorodu Road, Maryland"),
        new("Plateau Fresh Dairy Ltd", "Daniel Ayodele (Sales)", "Agege Motor Road, Mushin"),
        new("Kano Leather Crafts Ltd", "Usman Ibrahim (Export manager)", "Obafemi Awolowo Way, Ikeja"),
        new("Lagos Island Bookshop", "Deborah Lawal (Manager)", "Awolowo Road, Ikoyi"),
        new("Marina Freight Forwarders", "Femi Akande (Operations)", "Akin Adesola Street, Victoria Island"),
        new("Niger Bridge Construction Ltd", "Obinna Ezeh (Project director)", "Ikorodu Road, Maryland"),
        new("Opebi Fitness Centre", "Victor Salami (Owner)", "Opebi Road, Ikeja"),
        new("Ajah Fresh Mart Supermarket", "Blessing Etim (Store manager)", "Lekki-Epe Expressway, Ajah"),
        new("Broad Street Insurance Brokers", "Kemi Oyebanji (Head of IT)", "Adeola Odeku Street, Victoria Island"),
        new("Urban Roots Interiors", "Ese Osagie (Designer)", "Admiralty Way, Lekki"),
        new("Valley Springs Table Water Ltd", "Sani Mohammed (Factory manager)", "Iju Road, Ifako"),
        new("Westgate Solar Energy Ltd", "Ayodeji Adekunle (CTO)", "Isheri Road, Ojodu"),
        new("Ogba Furniture Makers", "Peter Oyelaran (Owner)", "Agege Motor Road, Mushin"),
        new("Magodo Estates Residents Association", "Mrs. Titilayo Ilori (Treasurer)", "Isheri Road, Ojodu"),
        new("Ikeja Fabrics and Textiles", "Habiba Abubakar (Owner)", "Allen Avenue, Ikeja"),
        new("Oshodi Electronics Plaza", "Anthony Uchenna (Admin)", "Agege Motor Road, Mushin"),
        new("Surulere Sports Academy", "Coach Emmanuel Adebayo", "Ojuelegba Road, Surulere"),
        new("Ojodu Community Health Centre", "Grace Ndukwe (Administrator)", "Isheri Road, Ojodu"),
    ];

    private static readonly ClientSpec[] Foreign =
    [
        new("Harbourline Consulting Ltd", "Sarah Whitmore (Operations)", "14 Mill Lane, London EC2A 4BX", "GBP", "United Kingdom", "+44 20 7946 0321"),
        new("Thameside Creative Agency", "James Okafor-Reid (Partner)", "3 Tib Street, Manchester M4 1LA", "GBP", "United Kingdom", "+44 161 496 0774"),
        new("Meridian Handel GmbH", "Katrin Vogel (Einkauf)", "Torstraße 112, 10119 Berlin", "EUR", "Germany", "+49 30 5550 1847"),
        new("Atelier Lumen SARL", "Claire Dubois (Gérante)", "8 Rue Mercière, 69002 Lyon", "EUR", "France", "+33 4 72 55 01 38"),
        new("Northgate Analytics LLC", "Michael Turner (COO)", "2200 Post Oak Blvd, Houston, TX 77056", "USD", "United States", "+1 713 555 0142"),
        new("Cedar Ridge Community Trust Inc", "Angela Brooks (Programs)", "191 Peachtree St NE, Atlanta, GA 30303", "USD", "United States", "+1 404 555 0187"),
    ];

    private sealed class StudioSeed(DemoKit kit, Tenant tenant, DemoSeedReport report)
    {
        private Random Rng => kit.Rng;
        private DateOnly Today => kit.Today;
        private DateTimeOffset Now => kit.Now;
        private DateOnly Start => Today.AddDays(-180);

        private BusinessSettings business = null!;
        private TaxRate vat = null!;
        private readonly List<CatalogItem> items = [];
        private readonly List<(Client Row, ClientSpec Spec, bool Person)> clients = [];
        private readonly List<Invoice> invoices = [];
        private readonly List<Quote> quotes = [];
        private readonly List<RecurringSchedule> schedules = [];
        private readonly List<Expense> expenses = [];
        private readonly List<StoredFile> files = [];
        private readonly List<Membership> memberships = [];

        public async Task RunAsync(CancellationToken ct)
        {
            var timings = new List<string>();
            async Task Step(string name, Func<Task> run)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await run();
                timings.Add($"{name} {watch.Elapsed.TotalSeconds:0.0}s");
            }

            await Step("team", () => TeamAsync(ct));
            await kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, async (sp, db) =>
            {
                await Step("profile", () => ProfileAsync(sp, db, ct));
                await Step("documents", () =>
                {
                    Clients();
                    Recurring();
                    Quotes();
                    OneOffInvoices();
                    Number();
                    return Task.CompletedTask;
                });
                await Step("expenses", () => ExpensesAsync(sp, ct));
                await Step("save", () => SaveAsync(db, ct));
            });
            await kit.Log.WriteLineAsync($"  {tenant.Name}: {string.Join(", ", timings)}");

            report.Count("invoice clients", clients.Count);
            report.Count("invoices", invoices.Count);
            report.Count("invoice payments", invoices.Sum(i => i.Payments.Count));
            report.Count("quotes", quotes.Count);
            report.Count("recurring schedules", schedules.Count);
            report.Count("expenses", expenses.Count);
            report.Count("invoice team members", memberships.Count);
        }

        // ---------- Team ----------

        private async Task TeamAsync(CancellationToken ct)
        {
            (string Email, string Name, MemberRole Role, string? Label)[] team =
            [
                (kit.PlusEmail("invoices.admin"), "Chiamaka Eze", MemberRole.Admin, "Admin (operations manager)"),
                (kit.PlusEmail("invoices.accountant"), "Babatunde Olawale", MemberRole.Accountant, "Accountant"),
                (DemoKit.BulkEmail("invoices.designer"), "Tobi Adeleke", MemberRole.Staff, null),
            ];
            foreach (var (email, name, role, label) in team)
            {
                var user = await kit.EnsureUserAsync(email, name, ct);
                memberships.Add(new Membership { TenantId = tenant.Id, UserId = user.Id, Role = role, InvitedBy = kit.Owner.Id, CreatedAt = When(Start.AddDays(-20), 10) });
                if (label is not null) report.Logins.Add(new DemoLogin(tenant.Name, label, email));
            }
        }

        // ---------- Business profile, letterhead, tax and saved items ----------

        private async Task ProfileAsync(IServiceProvider sp, AppDbContext db, CancellationToken ct)
        {
            business = await db.BusinessSettings.SingleAsync(ct);
            vat = await db.TaxRates.SingleAsync(t => t.Name == "VAT", ct);
            var storage = sp.GetRequiredService<IFileStorage>();

            business.LegalName = "Brightwave Digital Studio Ltd";
            business.Address = "Plot 7, Admiralty Way\nLekki Phase 1, Lagos\nNigeria";
            business.Phone = "+234 803 412 7765";
            business.TaxId = "21458796-0001";
            business.RegistrationNumber = "RC 1487263";
            business.BankDetails = "Bank: Demo Commercial Bank\nAccount name: Brightwave Digital Studio Ltd\nAccount number: 0000000000 (demo)";
            business.PaymentTermsDays = 14;
            business.InvoicePrefix = "BWD-";
            business.QuotePrefix = "BWQ-";
            business.DefaultTemplate = "executive";
            business.BrandColor = "#0f766e";
            business.SecondaryColor = "#f59e0b";
            business.Tagline = "Design, web and IT support for growing businesses";
            business.HeaderLine = "tagline";
            business.LogoSize = "medium";
            business.FontStyle = "modern";
            business.DocumentTitle = "Invoice";
            business.ShowSignature = true;
            business.SignatureName = "Adewale Okafor";
            business.SignatureRole = "Managing Director";
            business.FooterText = "Thank you for your business. Brightwave Digital Studio Ltd, RC 1487263.";
            business.DefaultNotes = "Please quote the invoice number as your transfer reference.";
            business.DefaultTerms = "Payment is due within 14 days. Work is released on full payment. Prices include 7.5% VAT where shown.";
            business.RemindersEnabled = true;
            business.ReminderDaysBefore = 3;
            business.ReminderDaysAfter = [1, 7, 14];

            // The letterhead images where an upload puts them (the URL on the profile plus a stored-file row), under fixed demo keys.
            business.LogoUrl = await StoreAsync(storage, "demo/invoices/logo.png", DemoImages.Picture(320, 320, "#0f766e", "BW", "BRIGHTWAVE", png: true), "image/png", "business-logo", ct);
            business.SignatureImageUrl = await StoreAsync(storage, "demo/invoices/signature.png", DemoImages.Ink(420, 140, "A. Okafor"), "image/png", "business-signature", ct);
            business.StampImageUrl = await StoreAsync(storage, "demo/invoices/stamp.png", DemoImages.Ink(260, 260, "BRIGHTWAVE", "#1d4ed8", ring: true), "image/png", "business-stamp", ct);

            foreach (var s in Services)
                items.Add(new CatalogItem
                {
                    TenantId = tenant.Id, Name = s.Name, Description = s.Description, UnitPriceMinor = s.PriceMinor, Unit = s.Unit,
                    TaxRateId = s.Taxed ? vat.Id : null, CreatedAt = When(Start.AddDays(-28), 11),
                });
        }

        private async Task<string> StoreAsync(IFileStorage storage, string key, byte[] bytes, string mime, string purpose, CancellationToken ct)
        {
            using var stream = new MemoryStream(bytes);
            var url = await storage.SaveAsync(key, stream, mime, ct);
            files.Add(new StoredFile { TenantId = tenant.Id, Key = key, Url = purpose == "expense-receipt" ? key : url, MimeType = mime, SizeBytes = bytes.Length, Purpose = purpose, CreatedAt = When(Start.AddDays(-25), 12) });
            return url;
        }

        // ---------- Clients ----------

        private void Clients()
        {
            var n = 0;
            foreach (var spec in Companies)
            {
                n++;
                clients.Add((new Client
                {
                    TenantId = tenant.Id, Name = spec.Name, Email = DemoKit.BulkEmail($"invoices.client{n:D2}"), Phone = DemoNames.Phone(Rng),
                    Address = $"{Rng.Next(2, 120)} {spec.Area}, Lagos, Nigeria", TaxId = kit.Chance(0.6) ? $"{Rng.Next(10_000_000, 99_999_999)}-0001" : null,
                    Notes = $"Contact: {spec.Contact}", CreatedAt = When(Start.AddDays(-Rng.Next(0, 60)), 10, Rng.Next(60)),
                }, spec, false));
            }
            for (var i = 0; i < 6; i++)
            {
                n++;
                var female = i % 2 == 0;
                var first = kit.Pick(female ? DemoNames.Female : DemoNames.Male);
                var last = kit.Pick(DemoNames.Surnames);
                var area = kit.Pick(DemoNames.Streets);
                var spec = new ClientSpec($"{first} {last}", null, area);
                clients.Add((new Client
                {
                    TenantId = tenant.Id, Name = spec.Name, Email = DemoKit.BulkEmail($"invoices.client{n:D2}"), Phone = DemoNames.Phone(Rng),
                    Address = $"{Rng.Next(2, 60)} {area}, Lagos, Nigeria", Notes = kit.Pick(new[] { "Freelance photographer", "Author, self-publishing", "Personal website", "Wedding planner" }),
                    CreatedAt = When(Start.AddDays(Rng.Next(0, 120)), 12, Rng.Next(60)),
                }, spec, true));
            }
            foreach (var spec in Foreign)
            {
                n++;
                clients.Add((new Client
                {
                    TenantId = tenant.Id, Name = spec.Name, Email = DemoKit.BulkEmail($"invoices.client{n:D2}"), Phone = spec.Phone,
                    Address = $"{spec.Area}, {spec.Country}", Notes = $"Contact: {spec.Contact}. Bills in {spec.Currency}.",
                    CreatedAt = When(Start.AddDays(-Rng.Next(0, 40)), 15, Rng.Next(60)),
                }, spec, false));
            }
        }

        private (Client Row, ClientSpec Spec, bool Person) ClientOf(string name) => clients.First(c => c.Spec.Name == name);

        private (Client Row, ClientSpec Spec, bool Person) PickClient()
        {
            var roll = Rng.NextDouble();
            if (roll < 0.12) return kit.Pick(clients.Where(c => c.Spec.Currency != "NGN").ToList());
            if (roll < 0.22) return kit.Pick(clients.Where(c => c.Person).ToList());
            return clients[Rng.Next(Companies.Length)];
        }

        // ---------- Money ----------

        /// <summary>Naira per unit of a currency on a day: a steady drift with a small wobble, fixed per day (no random source).</summary>
        private decimal Rate(string currency, DateOnly day)
        {
            if (currency == "NGN") return 1;
            var baseRate = currency switch { "USD" => 1530m, "GBP" => 1950m, "EUR" => 1655m, _ => throw new ArgumentOutOfRangeException(nameof(currency)) };
            var t = (day.DayNumber - Start.DayNumber) / 180m;
            var wobble = (decimal)Math.Sin(day.DayNumber / 9.0) * baseRate * 0.006m;
            return Math.Round(baseRate * (1 + 0.035m * t) + wobble, 2);
        }

        /// <summary>A service's price in a currency: naira as listed, others at the reference rate rounded to 5 units.</summary>
        private long Price(Service s, string currency) =>
            currency == "NGN" ? s.PriceMinor : Math.Max(500, (long)Math.Round(s.PriceMinor / Rate(currency, Start) / 500m) * 500);

        private sealed record LineSpec(Guid? ItemId, string Description, decimal Quantity, long UnitPriceMinor, decimal DiscountPercent, TaxRate? Tax);

        private LineSpec Line(int service, string currency, bool person, decimal? qty = null, decimal discount = 0)
        {
            var s = Services[service];
            var q = qty ?? (s.MaxQty > 1 ? Rng.Next(s.MinQty, s.MaxQty + 1) : 1);
            // Naira invoices to companies carry VAT; private individuals and clients abroad are not charged it.
            var tax = currency == "NGN" && !person && s.Taxed ? vat : null;
            return new LineSpec(items[service].Id, s.Name, q, Price(s, currency), discount, tax);
        }

        private List<LineSpec> OneOffLines(string currency, bool person)
        {
            int[][] bundles =
            [
                [Logo], [Logo, Cards], [Brand], [Brand, Social], [Website, Hosting], [Website, Hosting, Maintenance], [Shop, Hosting],
                [AppUi], [Laptops], [Laptops, Workspace], [Network, Laptops], [Network, Cctv], [Social], [DevDays], [Consulting],
                [Workspace, Training], [Cctv], [Training], [Consulting, DevDays], [Cards],
            ];
            int[][] personal = [[Logo], [Website, Hosting], [Hosting], [Consulting], [Cards], [Social], [Logo, Cards]];
            int[][] abroad = [[Logo], [Brand], [Website, Hosting], [AppUi], [DevDays], [Consulting], [Social], [Shop, Hosting]];
            var pick = person ? kit.Pick(personal) : currency != "NGN" ? kit.Pick(abroad) : kit.Pick(bundles);
            var lines = pick.Select(i => Line(i, currency, person)).ToList();
            // About one invoice in six gives a loyalty or bundle discount on its first line.
            if (kit.Chance(0.17)) lines[0] = lines[0] with { DiscountPercent = kit.Pick(new[] { 5m, 10m, 15m }) };
            return lines;
        }

        private static List<TLine> Build<TLine>(Guid tenantId, IEnumerable<LineSpec> specs) where TLine : DocumentLine, new() =>
            specs.Select((l, i) => new TLine
            {
                TenantId = tenantId, ItemId = l.ItemId, Description = l.Description, Quantity = l.Quantity, UnitPriceMinor = l.UnitPriceMinor,
                DiscountPercent = l.DiscountPercent, TaxRateId = l.Tax?.Id, TaxName = l.Tax?.Name, TaxRatePercent = l.Tax?.RatePercent ?? 0,
                Position = i,
            }).ToList();

        // ---------- Invoices ----------

        private enum Outcome { Draft, Unpaid, Partial, Paid, Void }

        private Invoice NewInvoice((Client Row, ClientSpec Spec, bool Person) client, DateOnly issue, int dueDays, IEnumerable<LineSpec> lines,
            string? note = null, Guid? quoteId = null, Guid? scheduleId = null, string? template = null)
        {
            var currency = client.Spec.Currency;
            var invoice = new Invoice
            {
                TenantId = tenant.Id, Number = "", Currency = currency, PublicToken = InvoiceWorkspace.NewPublicToken(), ClientId = client.Row.Id,
                Client = ClientSnapshot.From(client.Row), IssueDate = issue, DueDate = issue.AddDays(dueDays), ExchangeRate = Rate(currency, issue),
                Template = template ?? (issue < Today.AddDays(-120) ? "modern" : business.DefaultTemplate),
                Notes = business.DefaultNotes, Terms = currency == "NGN" ? business.DefaultTerms : $"Payment is due within {dueDays} days by international transfer in {currency}.",
                QuoteId = quoteId, RecurringScheduleId = scheduleId, CreatedAt = When(issue, 9, Rng.Next(60)),
            };
            invoice.Items.AddRange(Build<InvoiceItem>(tenant.Id, lines));
            foreach (var l in invoice.Items) l.InvoiceId = invoice.Id;
            // Printed cards are delivered (one-off naira invoices only, so converted quotes keep the total the client accepted).
            if (quoteId is null && scheduleId is null && currency == "NGN" && invoice.Items.Any(l => l.Description.StartsWith("Business cards")))
                invoice.ShippingMinor = 500_000;
            InvoiceMath.Apply(invoice, invoice.Items.Cast<DocumentLine>().ToList());
            invoice.Events.Add(Event(invoice, InvoiceEventType.Created, invoice.CreatedAt, note));
            invoices.Add(invoice);
            return invoice;
        }

        /// <summary>How an invoice ended up: older invoices are mostly paid, recent ones mostly still open; clients abroad pay reliably.</summary>
        private Outcome Decide(DateOnly issue, bool abroad)
        {
            var age = Today.DayNumber - issue.DayNumber;
            if (age < 1) return Outcome.Unpaid;
            var (paid, partial) = age switch
            {
                > 60 => (0.80, 0.08),
                > 30 => (0.64, 0.12),
                > 14 => (0.45, 0.15),
                _ => (0.2, 0.3),
            };
            if (abroad) paid += 0.1;
            var roll = Rng.NextDouble();
            return roll < paid ? Outcome.Paid : roll < paid + partial ? Outcome.Partial : Outcome.Unpaid;
        }

        /// <summary>Sends, views, pays, reminds or voids an invoice as the app would have over its life, ending with the services' own status rules.</summary>
        private void Settle(Invoice invoice, Outcome outcome, bool shared = false)
        {
            if (outcome == Outcome.Draft)
            {
                InvoiceMath.ApplyPayments(invoice, Now);
                return;
            }
            invoice.SentAt = Min(Max(When(invoice.IssueDate, 10, Rng.Next(60)), invoice.CreatedAt.AddMinutes(5)), Now.AddMinutes(-5));
            invoice.Status = InvoiceStatus.Sent;
            invoice.Events.Add(Event(invoice, InvoiceEventType.Sent, invoice.SentAt.Value,
                shared || kit.Chance(0.25) ? "Shared" : $"Emailed to {invoice.Client.Email}"));
            var viewChance = outcome switch { Outcome.Unpaid => 0.6, Outcome.Void => 0.5, _ => 0.9 };
            if (kit.Chance(viewChance))
            {
                var viewed = Min(invoice.SentAt.Value.AddHours(Rng.Next(1, 30)), Now.AddMinutes(-3));
                invoice.ViewedAt = viewed;
                invoice.Status = InvoiceStatus.Viewed;
                invoice.Events.Add(Event(invoice, InvoiceEventType.Viewed, viewed));
            }

            if (outcome == Outcome.Void)
            {
                invoice.Status = InvoiceStatus.Void;
                var at = Min(invoice.SentAt.Value.AddDays(Rng.Next(1, 8)), Now.AddMinutes(-2));
                invoice.Events.Add(Event(invoice, InvoiceEventType.Voided, at, "Raised in error; replaced by a new invoice"));
                InvoiceMath.ApplyPayments(invoice, Now);
                return;
            }

            var dueDays = invoice.DueDate.DayNumber - invoice.IssueDate.DayNumber;
            DateOnly PayDay(DateOnly after) =>
                Min(after.AddDays(Rng.Next(1, Math.Max(2, dueDays + 18))), Today);
            if (outcome == Outcome.Partial)
            {
                AddPayment(invoice, Round(invoice.TotalMinor * Rng.Next(30, 71) / 100), PayDay(invoice.IssueDate));
            }
            else if (outcome == Outcome.Paid)
            {
                if (kit.Chance(0.25) && invoice.TotalMinor > 20_000)
                {
                    var first = PayDay(invoice.IssueDate);
                    var part = Round(invoice.TotalMinor * Rng.Next(40, 61) / 100);
                    AddPayment(invoice, part, first);
                    AddPayment(invoice, invoice.TotalMinor - part, Min(first.AddDays(Rng.Next(3, 21)), Today));
                }
                else AddPayment(invoice, invoice.TotalMinor, PayDay(invoice.IssueDate));
            }
            var last = invoice.Payments.OrderBy(p => p.PaidAt).LastOrDefault();
            invoice.PaidAt = last?.CreatedAt;
            InvoiceMath.ApplyPayments(invoice, Now);
            if (invoice.Status == InvoiceStatus.Paid)
                invoice.Events.Add(Event(invoice, InvoiceEventType.Paid, last!.CreatedAt.AddSeconds(1)));

            // Reminders the daily job sent while it was open: 3 days before the due date, then 1, 7 and 14 days after.
            if (invoice.Status is InvoiceStatus.Sent or InvoiceStatus.Viewed or InvoiceStatus.PartiallyPaid)
            {
                var sentDay = invoice.IssueDate;
                foreach (var day in new[] { invoice.DueDate.AddDays(-3), invoice.DueDate.AddDays(1), invoice.DueDate.AddDays(7), invoice.DueDate.AddDays(14) })
                {
                    if (day <= sentDay || day >= Today) continue;
                    var overdue = day > invoice.DueDate;
                    invoice.Events.Add(Event(invoice, InvoiceEventType.Reminded, When(day, 8, Rng.Next(15)),
                        overdue ? $"Overdue reminder sent to {invoice.Client.Email}" : $"Upcoming reminder sent to {invoice.Client.Email}"));
                    invoice.LastReminderOn = day;
                }
            }
        }

        private static long Round(long minor) => Math.Max(100, minor / 100 * 100);

        private void AddPayment(Invoice invoice, long amount, DateOnly day)
        {
            if (day < invoice.IssueDate) day = invoice.IssueDate;
            var abroad = invoice.Currency != "NGN";
            var method = abroad ? PaymentMethod.BankTransfer : Rng.NextDouble() switch
            {
                < 0.72 => PaymentMethod.BankTransfer,
                < 0.84 => PaymentMethod.Card,
                < 0.93 => PaymentMethod.Cash,
                _ => PaymentMethod.Other,
            };
            var reference = method switch
            {
                PaymentMethod.BankTransfer => abroad ? $"SWIFT {Rng.Next(100000, 999999)}" : $"TRF/{Rng.Next(10_000_000, 99_999_999)}",
                PaymentMethod.Card => $"POS {Rng.Next(100000, 999999)}",
                PaymentMethod.Other => "Cheque " + Rng.Next(100000, 999999).ToString(CultureInfo.InvariantCulture),
                _ => null,
            };
            var rate = Rate(invoice.Currency, day);
            var at = When(day, 14, Rng.Next(60));
            if (invoice.ViewedAt is { } viewed && viewed > at)
            {
                // Seen before it was paid.
                invoice.ViewedAt = Max(at.AddMinutes(-30), invoice.SentAt!.Value);
                invoice.Events.First(e => e.Type == InvoiceEventType.Viewed).CreatedAt = invoice.ViewedAt.Value;
            }
            var payment = new InvoicePayment
            {
                TenantId = tenant.Id, InvoiceId = invoice.Id, AmountMinor = amount, ExchangeRate = rate, BaseAmountMinor = ExchangeRateService.ToBase(amount, rate),
                Method = method, Reference = reference, PaidAt = day, ReceiptNumber = "", CreatedAt = at,
                Note = abroad ? "Received net of bank charges, which we absorbed" : null,
            };
            invoice.Payments.Add(payment);
            invoice.Events.Add(Event(invoice, InvoiceEventType.PaymentRecorded, at, $"{Money.Format(amount, invoice.Currency)} by {method}"));
        }

        private InvoiceEvent Event(Invoice invoice, InvoiceEventType type, DateTimeOffset at, string? note = null) =>
            new() { TenantId = tenant.Id, InvoiceId = invoice.Id, Type = type, Note = note, CreatedAt = at };

        // ---------- Recurring schedules and the invoices they made ----------

        private sealed record ScheduleSpec(string Client, int[] Services, RecurringFrequency Frequency, int StartAgo, bool AutoSend, int? StopAfter = null);

        private static readonly ScheduleSpec[] ScheduleSpecs =
        [
            new("Yaba Tech Co-working Hub", [Retainer], RecurringFrequency.Monthly, 172, true),
            new("Harmony Hospital Ajah", [Retainer, Maintenance], RecurringFrequency.Monthly, 160, true),
            new("Lekki Smiles Dental Clinic", [Maintenance], RecurringFrequency.Monthly, 175, true),
            new("Harbourline Consulting Ltd", [Maintenance], RecurringFrequency.Monthly, 150, true),
            new("Sapphire Bloom Events", [Social], RecurringFrequency.Quarterly, 165, false),
            new("Wazobia Pot Restaurant", [Social], RecurringFrequency.Monthly, 178, true, StopAfter: 3),
        ];

        private void Recurring()
        {
            foreach (var spec in ScheduleSpecs)
            {
                var client = ClientOf(spec.Client);
                var start = Today.AddDays(-spec.StartAgo);
                var lines = spec.Services.Select(s => Line(s, client.Spec.Currency, client.Person, qty: 1)).ToList();
                var schedule = new RecurringSchedule
                {
                    TenantId = tenant.Id, ClientId = client.Row.Id, Frequency = spec.Frequency, StartDate = start, DueInDays = 7, AutoSend = spec.AutoSend,
                    Currency = client.Spec.Currency, Template = business.DefaultTemplate,
                    Notes = "Thank you for being on a monthly plan with us.", Terms = business.DefaultTerms,
                    Lines = lines.Select(l => new RecurringLine
                    {
                        ItemId = l.ItemId, Description = l.Description, Quantity = l.Quantity, UnitPriceMinor = l.UnitPriceMinor,
                        DiscountPercent = l.DiscountPercent, TaxRateId = l.Tax?.Id,
                    }).ToList(),
                    CreatedAt = When(start.AddDays(-1), 16),
                };
                var n = 0;
                for (var run = start; run <= Today && (spec.StopAfter is not { } stop || n < stop); run = Schedule.Occurrence(start, spec.Frequency, ++n))
                {
                    var invoice = NewInvoice(client, run, schedule.DueInDays, lines, scheduleId: schedule.Id, template: schedule.Template);
                    invoice.Notes = schedule.Notes;
                    invoice.Terms = schedule.Terms;
                    invoice.CreatedAt = invoice.Events[0].CreatedAt = When(run, 7, Rng.Next(5));
                    var outcome = Decide(run, client.Spec.Currency != "NGN");
                    if (spec.AutoSend) Settle(invoice, outcome == Outcome.Unpaid && run < Today.AddDays(-45) ? Outcome.Paid : outcome);
                    else Settle(invoice, outcome == Outcome.Unpaid ? Outcome.Paid : outcome, shared: true);
                    schedule.LastRunDate = run;
                    schedule.InvoicesCreated++;
                }
                if (spec.StopAfter is not null)
                {
                    // Stopped by the client after three months: kept for its history, no longer running.
                    schedule.IsActive = false;
                    schedule.EndDate = schedule.LastRunDate;
                    schedule.NextRunDate = Schedule.NextAfter(start, spec.Frequency, schedule.LastRunDate!.Value);
                }
                else schedule.NextRunDate = Schedule.NextAfter(start, spec.Frequency, Today);
                schedules.Add(schedule);
            }
        }

        // ---------- Quotes ----------

        private void Quotes()
        {
            // (state, issued days ago range)
            (QuoteStatus State, int Oldest, int Newest, int Count)[] plan =
            [
                (QuoteStatus.Converted, 170, 6, 11),
                (QuoteStatus.Accepted, 12, 2, 3),
                (QuoteStatus.Declined, 150, 10, 4),
                (QuoteStatus.Sent, 20, 1, 5),
                (QuoteStatus.Expired, 130, 40, 4),
                (QuoteStatus.Draft, 5, 0, 3),
            ];
            var toConvert = new List<Quote>();
            foreach (var (state, oldest, newest, count) in plan)
            {
                for (var k = 0; k < count; k++)
                {
                    var client = PickClient();
                    // Spread evenly across the range, with a little jitter.
                    var ago = oldest - (oldest - newest) * k / Math.Max(1, count - 1) - Rng.Next(0, 3);
                    var issue = Today.AddDays(-Math.Clamp(ago, newest, oldest));
                    var lines = OneOffLines(client.Spec.Currency, client.Person);
                    var quote = new Quote
                    {
                        TenantId = tenant.Id, Number = "", Currency = client.Spec.Currency, PublicToken = InvoiceWorkspace.NewPublicToken(),
                        ClientId = client.Row.Id, Client = ClientSnapshot.From(client.Row), IssueDate = issue, ExpiryDate = issue.AddDays(30),
                        ExchangeRate = Rate(client.Spec.Currency, issue), Template = business.DefaultTemplate,
                        Notes = "This quote is valid for 30 days. A 50% deposit starts the work.", Terms = business.DefaultTerms,
                        CreatedAt = When(issue, 11, Rng.Next(60)),
                    };
                    quote.Items.AddRange(Build<QuoteItem>(tenant.Id, lines));
                    foreach (var l in quote.Items) l.QuoteId = quote.Id;
                    InvoiceMath.Apply(quote, quote.Items.Cast<DocumentLine>().ToList());
                    if (state != QuoteStatus.Draft)
                    {
                        quote.Status = QuoteStatus.Sent;
                        quote.SentAt = When(issue, 12, Rng.Next(60));
                        if (state != QuoteStatus.Expired || kit.Chance(0.5)) quote.ViewedAt = Min(quote.SentAt.Value.AddHours(Rng.Next(2, 40)), Now.AddMinutes(-4));
                    }
                    if (state is QuoteStatus.Accepted or QuoteStatus.Declined or QuoteStatus.Converted)
                    {
                        var respondedOn = Min(issue.AddDays(Rng.Next(1, 8)), Today);
                        quote.RespondedAt = Max(When(respondedOn, 16, Rng.Next(60)), quote.ViewedAt ?? quote.SentAt!.Value);
                        quote.Status = state == QuoteStatus.Declined ? QuoteStatus.Declined : QuoteStatus.Accepted;
                    }
                    quotes.Add(quote);
                    if (state == QuoteStatus.Converted) toConvert.Add(quote);
                }
            }
            // Numbered in the order they were written.
            var n = 0;
            foreach (var q in quotes.OrderBy(q => q.IssueDate).ThenBy(q => q.CreatedAt)) q.Number = $"{business.QuotePrefix}{++n:D4}";
            business.NextQuoteNumber = n + 1;

            // Converted quotes became invoices on the day they were accepted (the newest ones are still drafts being checked).
            foreach (var q in toConvert)
            {
                var client = clients.First(c => c.Row.Id == q.ClientId);
                var on = DateOnly.FromDateTime(q.RespondedAt!.Value.ToOffset(DemoKit.Lagos).DateTime);
                var lines = q.Items.OrderBy(l => l.Position).Select(l => new LineSpec(l.ItemId, l.Description, l.Quantity, l.UnitPriceMinor, l.DiscountPercent,
                    l.TaxRateId is null ? null : vat));
                var invoice = NewInvoice(client, on, business.PaymentTermsDays, lines, note: $"From quote {q.Number}", quoteId: q.Id, template: q.Template);
                invoice.Notes = q.Notes;
                invoice.Terms = q.Terms;
                invoice.CreatedAt = invoice.Events[0].CreatedAt = Min(Max(q.RespondedAt!.Value.AddMinutes(20), When(on, 9)), Now.AddMinutes(-10));
                q.Status = QuoteStatus.Converted;
                q.ConvertedInvoiceId = invoice.Id;
                Settle(invoice, Today.DayNumber - on.DayNumber <= 3 ? Outcome.Draft : Decide(on, client.Spec.Currency != "NGN"));
            }
        }

        // ---------- One-off invoices ----------

        private void OneOffInvoices()
        {
            const int count = 112;
            var abroad = clients.Where(c => c.Spec.Currency != "NGN").ToList();
            for (var k = 0; k < count; k++)
            {
                // Every eighth invoice goes to a client abroad in turn, so each foreign currency has its share.
                var client = k % 8 == 3 ? abroad[k / 8 % abroad.Count] : PickClient();
                // Seven drafts still being written, three voided invoices; a third of the rest fall in the last three weeks.
                var draft = k % 16 == 0;
                var voided = k % 37 == 5;
                var ago = draft ? Rng.Next(0, 8) : voided ? Rng.Next(41, 170) : k % 3 == 0 ? Rng.Next(0, 22) : Rng.Next(15, 178);
                var issue = Today.AddDays(-ago);
                var dueDays = client.Spec.Currency != "NGN" ? 30 : kit.Chance(0.15) ? 7 : business.PaymentTermsDays;
                var invoice = NewInvoice(client, issue, dueDays, OneOffLines(client.Spec.Currency, client.Person));
                Settle(invoice, draft ? Outcome.Draft : voided ? Outcome.Void : Decide(issue, client.Spec.Currency != "NGN"));
            }
        }

        /// <summary>Invoice and receipt numbers in the order they were issued, and the counters past them.</summary>
        private void Number()
        {
            var n = 0;
            foreach (var i in invoices.OrderBy(i => i.IssueDate).ThenBy(i => i.CreatedAt)) i.Number = $"{business.InvoicePrefix}{++n:D4}";
            business.NextInvoiceNumber = n + 1;
            var r = 0;
            foreach (var p in invoices.SelectMany(i => i.Payments).OrderBy(p => p.PaidAt).ThenBy(p => p.CreatedAt)) p.ReceiptNumber = $"RCT-{++r:D4}";
            business.NextReceiptNumber = r + 1;
        }

        // ---------- Expenses ----------

        private sealed record Spend(string Category, string Vendor, string Description, long MinMinor, long MaxMinor, string Currency, PaymentMethod Method, bool Vat, int PerMonth = 1);

        private static readonly Spend[] Monthly =
        [
            new("Rent", "Admiralty Estates Ltd", "Office rent, Plot 7 Admiralty Way", 85_000_000, 85_000_000, "NGN", PaymentMethod.BankTransfer, false),
            new("Salaries", "Staff payroll", "Monthly salaries (4 staff)", 420_000_000, 420_000_000, "NGN", PaymentMethod.BankTransfer, false),
            new("Internet & phone", "Lagos Fibre Networks Ltd", "Office fibre broadband, 100 Mbps", 6_450_000, 6_450_000, "NGN", PaymentMethod.BankTransfer, true),
            new("Utilities", "Prepaid electricity", "Electricity token, office meter", 9_000_000, 16_000_000, "NGN", PaymentMethod.Card, true),
            new("Utilities", "Lekki Energy filling station", "Diesel for the office generator", 12_000_000, 22_000_000, "NGN", PaymentMethod.Cash, false),
            new("Software", "Adobe", "Creative Cloud, team licence", 23_996, 23_996, "USD", PaymentMethod.Card, false),
            new("Software", "Figma", "Figma Professional, 3 editors", 4_500, 4_500, "USD", PaymentMethod.Card, false),
            new("Software", "Google", "Google Workspace Business Standard, 6 users", 8_400, 8_400, "USD", PaymentMethod.Card, false),
            new("Transport", "Ride-hailing", "Rides to client meetings", 650_000, 2_400_000, "NGN", PaymentMethod.Card, false, 3),
            new("Supplies", "Lekki Office Supplies", "Printer paper, toner and stationery", 2_500_000, 6_500_000, "NGN", PaymentMethod.Cash, true),
            new("Bank charges", "Demo Commercial Bank", "Account maintenance and transfer fees", 250_000, 1_200_000, "NGN", PaymentMethod.Other, false),
        ];

        private async Task ExpensesAsync(IServiceProvider sp, CancellationToken ct)
        {
            var storage = sp.GetRequiredService<IFileStorage>();
            for (var m = 5; m >= 0; m--)
            {
                var month = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-m);
                foreach (var s in Monthly)
                {
                    for (var k = 0; k < s.PerMonth; k++)
                    {
                        var day = month.AddDays(s.Category == "Rent" || s.Category == "Salaries" ? (s.Category == "Rent" ? 0 : 24) : Rng.Next(0, 27));
                        if (day > Today || day < Start) continue;
                        Add(day, s.Category, s.Vendor, s.Description, s.MinMinor == s.MaxMinor ? s.MinMinor : Rng.Next((int)(s.MinMinor / 100), (int)(s.MaxMinor / 100) + 1) * 100L,
                            s.Currency, s.Method, s.Vat, clientId: s.Category == "Transport" && kit.Chance(0.5) ? PickClient().Row.Id : null);
                    }
                }
                if (m % 2 == 0)
                {
                    var day = month.AddDays(Rng.Next(3, 20));
                    if (day <= Today) Add(day, "Advertising", "Social media ads", "Instagram and Facebook campaign for the studio", Rng.Next(800, 2001) * 10_000L, "NGN", PaymentMethod.Card, true);
                }
            }
            Add(Today.AddDays(-150), "Equipment", "Slot Systems Ikeja", "MacBook Pro 14-inch for the design team", 285_000_000, "NGN", PaymentMethod.BankTransfer, true);
            Add(Today.AddDays(-96), "Equipment", "Computer Village vendor", "27-inch monitor (2 units)", 64_000_000, "NGN", PaymentMethod.BankTransfer, true);
            Add(Today.AddDays(-41), "Equipment", "Computer Village vendor", "UPS and surge protectors", 18_500_000, "NGN", PaymentMethod.Cash, true);
            Add(Today.AddDays(-70), "Other", "Web Summit Lisbon", "Conference ticket", 89_500, "EUR", PaymentMethod.Card, false);
            Add(Today.AddDays(-55), "Other", "Envato", "Stock photo and font licences", 16_500, "GBP", PaymentMethod.Card, false);

            // Receipt photos on a dozen of them: one private file each (deleting an expense deletes only its own receipt).
            var withReceipts = expenses.Where(e => e.Category is "Equipment" or "Supplies" or "Advertising" or "Utilities")
                .OrderByDescending(e => e.Date).Take(12).ToList();
            var n = 0;
            foreach (var e in withReceipts)
            {
                n++;
                var key = $"private/demo/invoices/receipt-{n:D2}.jpg";
                var amount = (e.AmountMinor / 100m).ToString("#,0", CultureInfo.InvariantCulture);
                await StoreAsync(storage, key, DemoImages.Picture(360, 480, DemoImages.Colour(n), "RECEIPT", $"{e.Vendor} {e.Currency} {amount}"), "image/jpeg", "expense-receipt", ct);
                e.ReceiptKey = key;
                e.ReceiptUrl = null;
            }
        }

        private void Add(DateOnly day, string category, string vendor, string description, long amount, string currency, PaymentMethod method, bool vat, Guid? clientId = null)
        {
            var rate = Rate(currency, day);
            expenses.Add(new Expense
            {
                TenantId = tenant.Id, Date = day, Category = category, Vendor = vendor, Description = description, AmountMinor = amount, Currency = currency,
                TaxMinor = vat ? (long)Math.Round(amount * 7.5m / 107.5m, MidpointRounding.AwayFromZero) : 0, ExchangeRate = rate,
                BaseAmountMinor = ExchangeRateService.ToBase(amount, rate), PaymentMethod = method,
                Reference = method == PaymentMethod.BankTransfer ? $"TRF/{Rng.Next(10_000_000, 99_999_999)}" : null, ClientId = clientId,
                Notes = clientId is null ? null : "Billable to the client", CreatedAt = When(day, 17, Rng.Next(60)),
            });
        }

        // ---------- Save ----------

        private async Task SaveAsync(AppDbContext db, CancellationToken ct)
        {
            db.SkipRowAudit = true;
            await db.SaveChangesAsync(ct); // the profile
            db.ChangeTracker.Clear();
            await DemoKit.BulkInsertAsync(db, memberships, ct);
            await DemoKit.BulkInsertAsync(db, items, ct);
            await DemoKit.BulkInsertAsync(db, clients.Select(c => c.Row), ct);
            await DemoKit.BulkInsertAsync(db, files, ct);
            await DemoKit.BulkInsertAsync(db, schedules, ct);
            await DemoKit.BulkInsertAsync(db, quotes, ct, chunk: 50);
            await DemoKit.BulkInsertAsync(db, invoices, ct, chunk: 50);
            await DemoKit.BulkInsertAsync(db, expenses, ct);
        }

        // ---------- Time ----------

        /// <summary>A Lagos time on a day, never later than now (documents issued today were written earlier today).</summary>
        private DateTimeOffset When(DateOnly day, int hour, int minute = 0) => Min(DemoKit.At(day, hour, minute), Now.AddMinutes(-15));

        private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
        private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
        private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
    }
}
