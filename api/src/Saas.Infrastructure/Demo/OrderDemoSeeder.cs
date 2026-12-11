using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Auth;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Orders;
using Saas.Domain.Core;
using Saas.Domain.Orders;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// OrderLink demo data: a Lagos fashion and home store with about 40 products (categories, sizes and colours, compare-at prices, stock
/// counts including low and sold-out items, a few untracked), delivery zones, discount codes and about 120 orders over the last six weeks
/// in every status, with their customers, status history, online payment records and the stock log.
/// <list type="bullet">
/// <item>Rows look as the app makes them: order numbers from 1001 with the store's counter moved past them, six-letter order codes from
/// the app's alphabet, totals from <see cref="OrderPricing"/>, the WhatsApp message from <see cref="WhatsAppMessage"/>, a Sale row in the
/// stock log for every count an order lowered (the line's taken flags) and a Cancellation row for every count a cancel gave back; each
/// tracked count is its opening count plus its log, never below zero.</item>
/// <item>Payments show as connected with <see cref="PlaceholderKey"/>, an obviously fake key (protected as a real one is). Ruling: a demo
/// store takes no real money, so <see cref="OrderPaymentService"/> refuses its checkouts and return checks with 409 <c>demo_business</c>
/// and its webhook with 401 (the placeholder is public); the "paid online" orders are records only (Succeeded, reference <c>ol_{id}_demo...</c>).</item>
/// <item>Product pictures are a small fixed set under <c>demo/whatsapp-orders/</c> with no storage key on the image rows, so deleting a demo
/// product never deletes a shared file. No custom domain.</item>
/// </list>
/// </summary>
public sealed class OrderDemoSeeder(ISecretProtector secrets, IFileStorage storage) : IDemoSeeder
{
    /// <summary>The demo store's "connected" Paystack key: not a key, never sent anywhere (demo checkouts are refused).</summary>
    public const string PlaceholderKey = "sk_test_demo_placeholder_not_a_real_key";
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public string Product => Products.WhatsAppOrders;
    private ISecretProtector Secrets { get; } = secrets;

    // ---------- The catalogue ----------

    private sealed record Spec(string Name, int Cat, long Naira, long? Was, string Desc, (string Name, string[] Values)[] Options,
        int? Count = null, bool TrackVariants = false, Dictionary<int, int>? VariantCounts = null, long[]? VariantNaira = null,
        bool InStock = true, int Weight = 3);

    private static readonly string[] Categories = ["Women's Wear", "Men's Wear", "Ankara & Fabrics", "Bags & Shoes", "Jewellery & Accessories", "Home & Decor", "Kids"];
    private static readonly (string Label, string Sub)[] Pictures =
    [
        ("Ankara", "Women's wear"), ("Lace", "Women's wear"), ("Senator", "Men's wear"), ("Agbada", "Men's wear"), ("Ankara", "6 yards"),
        ("Adire", "Hand-dyed"), ("Tote", "Bags"), ("Heels", "Shoes"), ("Coral", "Jewellery"), ("Beads", "Accessories"), ("Adire", "Home"),
        ("Raffia", "Home"), ("Kids", "Ankara"),
    ];
    private static readonly int[][] CategoryPictures = [[0, 1], [2, 3], [4, 5], [6, 7], [8, 9], [10, 11], [12]];

    private static readonly string[] S_M_L_XL = ["S", "M", "L", "XL"];
    private static readonly Spec[] Catalogue =
    [
        new("Ankara Wrap Dress", 0, 28_500, 35_000, "A flattering wrap dress in bold Ankara print, fully lined, with a tie waist.", [("Size", S_M_L_XL)], TrackVariants: true, Weight: 6),
        new("Adire Kaftan", 0, 22_000, null, "Free-size kaftan in hand-dyed Abeokuta adire. Light and breezy.", [("Colour", ["Indigo", "Wine", "Emerald"])], TrackVariants: true, Weight: 5),
        new("Lace Iro and Buba Set", 0, 65_000, 78_000, "Cord lace iro and buba with a matching ipele. Owambe ready.", [("Size", ["M", "L", "XL"])], TrackVariants: true,
            VariantCounts: new() { [2] = 0 }, Weight: 3),
        new("Ankara Peplum Top", 0, 15_500, null, "Structured peplum top that pairs with jeans or a pencil skirt.", [("Size", ["S", "M", "L"])], TrackVariants: true, Weight: 5),
        new("Bubu Maxi Gown", 0, 32_000, null, "Flowing bubu in soft silk-cotton with embroidered neckline.", [("Colour", ["Gold", "Navy", "Burgundy"])], Weight: 4),
        new("Aso-oke Gele", 0, 18_000, null, "Ready-to-tie aso-oke gele. Shared stock across colours.", [("Colour", ["Gold", "Silver", "Coral"])], Count: 3, Weight: 4),
        new("Ankara Palazzo Trousers", 0, 14_000, null, "Wide-leg palazzo trousers with an elastic waist.", [], Count: 0, Weight: 4),
        new("Senator Kaftan Set", 1, 45_000, 52_000, "Two-piece senator set in premium cashmere wool. Tailored fit.", [("Size", ["M", "L", "XL", "XXL"]), ("Colour", ["Black", "Wine"])],
            TrackVariants: true, Weight: 5),
        new("Agbada (3-piece)", 1, 120_000, null, "Embroidered three-piece agbada with cap. Made to order in Yaba.", [("Size", ["L", "XL"])], TrackVariants: true,
            VariantCounts: new() { [0] = 2, [1] = 1 }, Weight: 2),
        new("Ankara Short-Sleeve Shirt", 1, 16_500, null, "Casual Friday shirt in a bold Ankara print.", [("Size", ["M", "L", "XL"])], TrackVariants: true, Weight: 5),
        new("Hand-woven Fila Cap", 1, 7_500, null, "Traditional fila cap, hand-woven aso-oke.", [], Count: 12, Weight: 4),
        new("Plain Native Trousers", 1, 12_000, null, "Straight-cut native trousers to match any top.", [("Waist", ["32", "34", "36", "38"])], Weight: 3),
        new("Hollandais Ankara (6 yards)", 2, 24_000, 27_500, "Premium Hollandais wax print, six yards.", [("Design", ["Blue Swirl", "Orange Bloom", "Green Kente"])], TrackVariants: true, Weight: 6),
        new("Adire Fabric (2 yards)", 2, 9_500, null, "Hand-dyed adire cotton from Itoku market, two yards.", [], Count: 30, Weight: 5),
        new("Swiss Voile Lace (5 yards)", 2, 85_000, null, "Swiss voile lace with stone detailing, five yards.", [("Colour", ["Peach", "Lilac", "Champagne"])], TrackVariants: true,
            VariantCounts: new() { [1] = 0 }, Weight: 2),
        new("Aso-oke Bundle", 2, 55_000, null, "Complete aso-oke bundle: gele, ipele and wrapper.", [], Count: 2, Weight: 2),
        new("George Wrapper", 2, 38_000, null, "Indian george wrapper with sequins.", [], Weight: 2),
        new("Cotton Ankara (6 yards)", 2, 12_500, 14_000, "Everyday Nigerian-made Ankara cotton, six yards.", [], Count: 40, Weight: 6),
        new("Ankara Tote Bag", 3, 11_000, null, "Roomy tote with leather handles and an inner zip pocket.", [], Count: 18, Weight: 4),
        new("Leather Palm Slippers (Men)", 3, 18_500, null, "Hand-made leather palm slippers from Kano leather.", [("Size", ["41", "42", "43", "44", "45"])], TrackVariants: true,
            VariantCounts: new() { [4] = 0 }, Weight: 4),
        new("Beaded Clutch Purse", 3, 16_000, 20_000, "Hand-beaded evening clutch with a chain strap.", [("Colour", ["Gold", "Coral", "Silver"])], TrackVariants: true, Weight: 3),
        new("Women's Block Heels", 3, 24_000, null, "Comfortable block heels in faux leather.", [("Size", ["37", "38", "39", "40", "41"])], TrackVariants: true,
            VariantCounts: new() { [4] = 2 }, Weight: 4),
        new("Aso-oke Handbag", 3, 21_000, null, "Structured handbag trimmed in aso-oke.", [], Count: 4, Weight: 2),
        new("Leather Sandals (Women)", 3, 13_500, null, "Flat leather sandals. Back in stock soon.", [], InStock: false, Weight: 2),
        new("Coral Bead Necklace Set", 4, 35_000, null, "Coral bead necklace with matching bracelet and earrings.", [], Count: 6, Weight: 3),
        new("Brass Bangles (set of 3)", 4, 6_500, null, "Hand-beaten brass bangles from Bida.", [], Count: 25, Weight: 4),
        new("Waist Beads (pair)", 4, 3_500, null, "Glass waist beads on a tie string.", [("Colour", ["Red & Gold", "Blue & White", "Rainbow"])], Count: 50, Weight: 5),
        new("Gold-plated Earrings", 4, 8_000, 10_000, "Gold-plated drop earrings.", [], Count: 0, Weight: 3),
        new("Ankara Hair Scarf", 4, 4_500, null, "Long Ankara head wrap, easy to tie.", [], Count: 35, Weight: 5),
        new("Beaded Wristwatch", 4, 19_500, null, "Quartz wristwatch with a beaded strap.", [], Weight: 2),
        new("Adire Throw Pillow Cover", 5, 7_000, null, "45 x 45 cm adire cushion cover with a hidden zip.", [("Colour", ["Indigo", "Rust", "Charcoal"])], TrackVariants: true, Weight: 4),
        new("Woven Raffia Basket", 5, 12_000, null, "Hand-woven raffia storage basket.", [("Size", ["Small", "Medium", "Large"])], TrackVariants: true,
            VariantNaira: [9_000, 12_000, 16_000], Weight: 3),
        new("Ankara Table Runner", 5, 8_500, null, "Table runner in Ankara with tasselled ends.", [], Count: 15, Weight: 3),
        new("Calabash Bowl Set", 5, 14_000, null, "Set of three carved calabash bowls.", [], Count: 3, Weight: 2),
        new("Shea and Vanilla Candle", 5, 6_000, 7_500, "Scented soy candle with shea butter, 40 hours.", [], Count: 28, Weight: 4),
        new("Aso-oke Cushion", 5, 9_500, null, "Filled cushion in aso-oke weave.", [], Weight: 2),
        new("Mud Cloth Wall Hanging", 5, 26_000, null, "Hand-painted mud cloth on a wooden rod.", [], Count: 5, Weight: 2),
        new("Hand-woven Mat", 5, 18_000, null, "Natural fibre floor mat.", [("Size", ["4 x 6 ft", "5 x 8 ft"])], VariantNaira: [18_000, 26_000], Weight: 2),
        new("Kids' Ankara Dress", 6, 9_500, 11_000, "Twirly Ankara party dress for little ones.", [("Age", ["2-3", "4-5", "6-7"])], TrackVariants: true, Weight: 4),
        new("Boys' Senator Set", 6, 14_500, null, "Two-piece senator set for boys.", [("Age", ["4-5", "6-7", "8-9"])], TrackVariants: true, Weight: 3),
    ];

    private static readonly (string Name, long Naira, string Eta, bool Active)[] Zones =
    [
        ("Lagos Mainland", 2_500, "Same day if you order by 12 noon", true),
        ("Lagos Island, Ikoyi & VI", 3_500, "Same day or next day", true),
        ("Lekki - Ajah", 4_000, "Next day", true),
        ("Ikorodu", 4_500, "1 to 2 days", true),
        ("Outside Lagos (courier)", 8_000, "2 to 4 working days", true),
        ("Epe", 5_000, "2 days", false),
    ];

    /// <summary>Addresses by delivery zone (the index into <see cref="Zones"/>).</summary>
    private static readonly string[][] Areas =
    [
        ["Herbert Macaulay Way, Yaba", "Bode Thomas Street, Surulere", "Allen Avenue, Ikeja", "Opebi Road, Ikeja", "Ago Palace Way, Okota",
            "Ikorodu Road, Maryland", "Isheri Road, Ojodu", "Ipaja Road, Egbeda", "Badagry Expressway, Festac"],
        ["Adeola Odeku Street, Victoria Island", "Awolowo Road, Ikoyi", "Akin Adesola Street, Victoria Island", "Broad Street, Lagos Island"],
        ["Admiralty Way, Lekki Phase 1", "Lekki-Epe Expressway, Ajah", "Chevron Drive, Lekki", "Abraham Adesanya Road, Ajah"],
        ["Lagos Road, Ikorodu", "Ebute Road, Ikorodu", "Sagamu Road, Ikorodu"],
        ["Ring Road, Ibadan", "Oke-Ilewo, Abeokuta", "Wuse 2, Abuja", "GRA, Port Harcourt"],
    ];

    private static readonly string[] Notes =
    [
        "Please call before delivery.", "Gift wrap it please, it's for my sister.", "I need it before Saturday's wedding.",
        "Deliver after 4pm, I'm at work.", "Can I get it in a bigger size if this one doesn't fit?", "Leave it with the gateman.",
    ];

    private static readonly string?[] CancelNotes =
        ["Customer stopped replying on WhatsApp", "Customer changed their mind", "Ordered the wrong size, placing a new order", null];

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var watch = Stopwatch.StartNew();
        var admin = await kit.EnsureUserAsync(kit.PlusEmail("orders.admin"), "Tolani Adebayo", ct);
        var staff = await kit.EnsureUserAsync(kit.PlusEmail("orders.staff"), "Chidi Okeke", ct);
        var tenant = await CreateStoreAsync(kit, "whatsapp-orders:main", "Demo Adunni Fashion & Home", "demo-adunni-store", "08031234700", ct);
        report.TenantIds.Add(tenant.Id);
        report.Logins.Add(new DemoLogin(tenant.Name, "Owner", kit.Owner.Email!));
        report.Logins.Add(new DemoLogin(tenant.Name, "Admin", admin.Email!));
        report.Logins.Add(new DemoLogin(tenant.Name, "Staff", staff.Email!));
        await kit.Log.WriteLineAsync($"whatsapp-orders: store made ({watch.ElapsedMilliseconds} ms)");

        var urls = await PicturesAsync(ct);
        await kit.Log.WriteLineAsync($"whatsapp-orders: pictures saved ({watch.ElapsedMilliseconds} ms)");

        await kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, async (sp, db) =>
        {
            var seed = new StoreSeed(this, kit, tenant, sp.GetRequiredService<AppUrls>(), urls, [kit.Owner.Id, admin.Id, staff.Id], report);
            await seed.RunAsync(db, admin.Id, staff.Id, ct);
        });
        await kit.Log.WriteLineAsync($"whatsapp-orders: catalogue, orders and stock saved ({watch.ElapsedMilliseconds} ms)");
        return report;
    }

    /// <summary>
    /// The demo store's business, made as <see cref="DemoKit.CreateBusinessAsync"/> makes one, plus the WhatsApp number OrderLink's sign-up
    /// requires (the shared helper sends none): the provisioner's store, the owner's membership, the top plan as a demo comp, flagged demo.
    /// </summary>
    private static async Task<Tenant> CreateStoreAsync(DemoKit kit, string key, string name, string slugBase, string whatsapp, CancellationToken ct)
    {
        using var scope = kit.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var slug = slugBase;
        for (var n = 2; await db.Tenants.AnyAsync(t => t.Slug == slug, ct) || await db.Stores.IgnoreQueryFilters().AnyAsync(s => s.Slug == slug, ct); n++)
            slug = $"{slugBase}-{n}";
        var tenant = new Tenant { Name = name, Slug = slug, Product = Products.WhatsAppOrders, IsDemo = true, DemoKey = key };
        db.Tenants.Add(tenant);
        sp.GetRequiredService<ITenantContext>().SetTenant(tenant.Id);
        db.Memberships.Add(new Membership { UserId = kit.Owner.Id, Role = MemberRole.Owner });
        var provisioner = sp.GetServices<IProductProvisioner>().First(p => p.Product == Products.WhatsAppOrders);
        await provisioner.ProvisionAsync(tenant, new SignupRequest(kit.Owner.FullName, kit.Owner.Email!, "", "NG", Products.WhatsAppOrders,
            BusinessName: name, StoreName: name, WhatsappNumber: whatsapp), kit.Owner.Id, ct);
        var top = await db.Plans.Where(p => p.Product == Products.WhatsAppOrders && p.Pricing == PlanPricing.Fixed).OrderByDescending(p => p.SortOrder).ThenByDescending(p => p.PriceMinor).FirstAsync(ct);
        var comp = new Subscription
        {
            PlanId = top.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = kit.Now, CurrentPeriodEnd = null,
            Provider = CurrentSubscription.CompProvider, ProviderRef = "demo",
        };
        comp.Snapshot(top, 0, top.Currency);
        db.Subscriptions.Add(comp);
        db.SkipRowAudit = true;
        await db.SaveChangesAsync(ct);
        return tenant;
    }

    /// <summary>The fixed pictures (logo, cover, one or two per category), overwritten on every run: their public URLs by key.</summary>
    private async Task<Dictionary<string, string>> PicturesAsync(CancellationToken ct)
    {
        var urls = new Dictionary<string, string>();
        async Task Save(string key, byte[] bytes, string mime)
        {
            using var stream = new MemoryStream(bytes);
            urls[key] = await storage.SaveAsync($"demo/whatsapp-orders/{key}", stream, mime, ct);
        }
        await Save("logo.png", DemoImages.Picture(256, 256, "#9d174d", "AF&H", "Lagos", png: true), "image/png");
        await Save("cover.jpg", DemoImages.Picture(1200, 400, "#b45309", "Adunni Fashion & Home", "Ankara · Adire · Lace · Home"), "image/jpeg");
        for (var i = 0; i < Pictures.Length; i++)
            await Save($"product-{i + 1:00}.jpg", DemoImages.Picture(600, 600, DemoImages.Colour(i), Pictures[i].Label, Pictures[i].Sub), "image/jpeg");
        return urls;
    }

    // ---------- One store's rows ----------

    private sealed class StoreSeed(OrderDemoSeeder owner, DemoKit kit, Tenant tenant, AppUrls appUrls, Dictionary<string, string> pictures,
        Guid[] team, DemoSeedReport report)
    {
        private Random Rng => kit.Rng;
        private DateTimeOffset Now => kit.Now;
        private DateOnly Today => kit.Today;
        private Store store = null!;

        private readonly List<Category> categories = [];
        private readonly List<(Spec Spec, Product Product)> products = [];
        private readonly List<DeliveryZone> zones = [];
        private readonly List<DiscountCode> codes = [];
        private readonly List<Customer> customers = [];
        private readonly List<Order> orders = [];
        private readonly List<OrderItem> items = [];
        private readonly List<OrderStatusHistory> history = [];
        private readonly List<OrderPayment> payments = [];
        private readonly List<StockAdjustment> log = [];
        private readonly List<Membership> memberships = [];

        /// <summary>A stock change waiting to be logged: the count it belongs to and when.</summary>
        private sealed record Change(Guid ProductId, Guid? VariantId, string ProductName, string? VariantTitle, DateTimeOffset At, int Delta,
            StockChangeKind Kind, string Reason, Guid? By = null, Order? Order = null);
        private readonly List<Change> changes = [];
        private readonly Dictionary<(Guid, Guid?), int> finals = [];

        private DateTimeOffset Opened => DemoKit.At(Today.AddDays(-45), 10);

        public async Task RunAsync(AppDbContext db, Guid admin, Guid staff, CancellationToken ct)
        {
            store = await db.Stores.FirstAsync(ct);
            store.Description = "Ankara, adire, lace and home pieces made in Lagos. Pick up at our Yaba shop or get it delivered anywhere in Nigeria.";
            store.OpeningHours = "Mon to Sat, 9am to 7pm. Closed on Sundays.";
            store.ThemeColor = "#9d174d";
            store.LogoUrl = pictures["logo.png"];
            store.CoverUrl = pictures["cover.jpg"];
            store.LowStockThreshold = 5;
            store.AcceptsOnlinePayment = true;
            store.PaystackSecretKeyProtected = owner.Secrets.Protect(PlaceholderKey);
            store.CreatedAt = Opened.AddDays(-2);

            memberships.Add(new Membership { TenantId = tenant.Id, UserId = admin, Role = MemberRole.Admin, InvitedBy = kit.Owner.Id, CreatedAt = Opened.AddDays(-1) });
            memberships.Add(new Membership { TenantId = tenant.Id, UserId = staff, Role = MemberRole.Staff, InvitedBy = kit.Owner.Id, CreatedAt = Opened.AddDays(3) });

            BuildCatalogue();
            Setup();
            await OrdersAsync(db, ct);
            Stock(admin, staff);

            store.NextOrderNumber = orders.Max(o => o.Number) + 1;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            foreach (var (_, p) in products) p.Category = null;
            foreach (var o in orders) { o.Items = []; o.History = []; }
            await DemoKit.BulkInsertAsync(db, memberships, ct);
            await DemoKit.BulkInsertAsync(db, categories, ct);
            await DemoKit.BulkInsertAsync(db, products.Select(p => p.Product), ct);
            await DemoKit.BulkInsertAsync(db, zones, ct);
            await DemoKit.BulkInsertAsync(db, codes, ct);
            await DemoKit.BulkInsertAsync(db, customers, ct);
            await DemoKit.BulkInsertAsync(db, orders, ct);
            await DemoKit.BulkInsertAsync(db, items, ct);
            await DemoKit.BulkInsertAsync(db, history, ct);
            await DemoKit.BulkInsertAsync(db, payments, ct);
            await DemoKit.BulkInsertAsync(db, log, ct);

            report.Count("order products", products.Count);
            report.Count("order variants", products.Sum(p => p.Product.Variants.Count));
            report.Count("orders", orders.Count);
            report.Count("order customers", customers.Count);
            report.Count("online payments (records)", payments.Count);
            report.Count("stock log rows", log.Count);
            report.Count("order staff", memberships.Count + 1);
        }

        // ---------- Catalogue, zones, codes ----------

        private void BuildCatalogue()
        {
            for (var i = 0; i < Categories.Length; i++)
                categories.Add(new Category { TenantId = tenant.Id, StoreId = store.Id, Name = Categories[i], Position = i, CreatedAt = Opened });
            var position = 0;
            foreach (var spec in Catalogue)
            {
                var at = Opened.AddMinutes(position * 7);
                var product = new Product
                {
                    TenantId = tenant.Id, StoreId = store.Id, CategoryId = categories[spec.Cat].Id, Name = spec.Name, Slug = Slugs.From(spec.Name),
                    Description = spec.Desc, PriceMinor = spec.Naira * 100, CompareAtPriceMinor = spec.Was * 100, InStock = spec.InStock, StockQty = spec.Count,
                    Position = position++, CreatedAt = at,
                };
                var shots = CategoryPictures[spec.Cat];
                var first = shots[position % shots.Length];
                product.Images.Add(new ProductImage { TenantId = tenant.Id, ProductId = product.Id, Url = pictures[$"product-{first + 1:00}.jpg"], Position = 0, CreatedAt = at });
                if (shots.Length > 1 && position % 3 == 0)
                    product.Images.Add(new ProductImage { TenantId = tenant.Id, ProductId = product.Id, Url = pictures[$"product-{shots[(position + 1) % shots.Length] + 1:00}.jpg"], Position = 1, CreatedAt = at });
                for (var o = 0; o < spec.Options.Length; o++)
                    product.Options.Add(new ProductOption { TenantId = tenant.Id, ProductId = product.Id, Name = spec.Options[o].Name, Values = [.. spec.Options[o].Values], Position = o, CreatedAt = at });
                var combos = new List<List<string>> { new() };
                foreach (var option in spec.Options)
                    combos = combos.SelectMany(c => option.Values.Select(value => new List<string>(c) { value })).ToList();
                if (spec.Options.Length > 0)
                    for (var v = 0; v < combos.Count; v++)
                    {
                        int? count = null;
                        if (spec.TrackVariants) count = spec.VariantCounts is { } fixedCounts && fixedCounts.TryGetValue(v, out var c) ? c : kit.Between(5, 16);
                        var variant = new ProductVariant
                        {
                            TenantId = tenant.Id, ProductId = product.Id, OptionValues = combos[v], PriceMinor = spec.VariantNaira is { } prices ? prices[v] * 100 : null,
                            Sku = $"AF-{position:00}-{string.Join("-", combos[v]).Replace(" ", "").ToUpperInvariant()}", StockQty = count, CreatedAt = at,
                        };
                        product.Variants.Add(variant);
                        if (count is { } n) finals[(product.Id, variant.Id)] = n;
                    }
                if (spec.Count is { } stock) finals[(product.Id, null)] = stock;
                products.Add((spec, product));
            }
        }

        private void Setup()
        {
            foreach (var z in Zones)
                zones.Add(new DeliveryZone { TenantId = tenant.Id, StoreId = store.Id, Name = z.Name, FeeMinor = z.Naira * 100, EtaText = z.Eta, IsActive = z.Active, CreatedAt = Opened });
            DiscountCode Code(string code, DiscountType type, long value, long minNaira, DateTimeOffset? expires, int? max, bool active, DateTimeOffset created) =>
                new() { TenantId = tenant.Id, StoreId = store.Id, Code = code, Type = type, Value = value, MinOrderMinor = minNaira * 100, ExpiresAt = expires, MaxUses = max, IsActive = active, CreatedAt = created };
            codes.Add(Code("WELCOME10", DiscountType.Percent, 10, 0, null, null, true, Opened));
            codes.Add(Code("LAGOS2000", DiscountType.Fixed, 2_000 * 100, 15_000, null, 8, true, Opened));
            codes.Add(Code("BLACKFRIDAY20", DiscountType.Percent, 20, 20_000, DemoKit.At(Today.AddDays(-4), 23, 59), null, true, DemoKit.At(Today.AddDays(-9), 9)));
            codes.Add(Code("DECEMBER15", DiscountType.Percent, 15, 30_000, DemoKit.At(Today.AddDays(27), 23, 59), null, true, DemoKit.At(Today.AddDays(-3), 8)));
            codes.Add(Code("VIP5000", DiscountType.Fixed, 5_000 * 100, 50_000, null, null, false, Opened));
        }

        // ---------- Orders ----------

        private sealed class Buyer(Customer customer, int zone, string address, bool picksUp)
        {
            public Customer Customer { get; } = customer;
            public int Zone { get; } = zone;
            public string Address { get; } = address;
            public bool PicksUp { get; } = picksUp;
        }

        private async Task OrdersAsync(AppDbContext db, CancellationToken ct)
        {
            // About 70 possible customers; the first 20 are regulars.
            var buyers = new List<Buyer>();
            var phones = new HashSet<string>();
            while (buyers.Count < 70)
            {
                var female = kit.Chance(0.7);
                var name = $"{kit.Pick(female ? DemoNames.Female : DemoNames.Male)} {kit.Pick(DemoNames.Surnames)}";
                var phone = PhoneNumbers.Normalize(DemoNames.Phone(Rng), "NG")!;
                if (!phones.Add(phone)) continue;
                var zone = kit.Chance(0.45) ? 0 : kit.Chance(0.3) ? 1 : kit.Chance(0.55) ? 2 : kit.Chance(0.5) ? 3 : 4;
                var address = $"{kit.Between(1, 120)} {kit.Pick(Areas[zone])}";
                buyers.Add(new Buyer(new Customer { TenantId = tenant.Id, StoreId = store.Id, Name = name, Phone = phone }, zone, address, kit.Chance(0.25)));
            }

            // When each order was placed: a busy last few days, the rest over six weeks, a few already today.
            var times = new List<DateTimeOffset>();
            for (var i = 0; i < 120; i++)
            {
                var bucket = kit.Rng.NextDouble();
                var back = i < 3 ? 0 : bucket < 0.15 ? kit.Between(0, 1) : bucket < 0.3 ? kit.Between(2, 4) : kit.Between(5, 41);
                var at = DemoKit.At(Today.AddDays(-back), kit.Between(8, 21), kit.Between(0, 59));
                if (at > Now.AddMinutes(-20)) at = Now.AddMinutes(-kit.Between(20, 400));
                times.Add(at);
            }
            times.Sort();
            // No two orders in the same minute (the stock log is read in time order).
            for (var i = 1; i < times.Count; i++)
                if (times[i] <= times[i - 1]) times[i] = times[i - 1].AddMinutes(1);

            var codesUsed = await UniqueCodesAsync(db, times.Count, ct);
            var weighted = products.Where(p => p.Product.IsActive).SelectMany(p => Enumerable.Repeat(p, p.Spec.Weight)).ToList();
            for (var i = 0; i < times.Count; i++)
            {
                var placed = times[i];
                var buyer = kit.Chance(0.4) ? buyers[kit.Between(0, 19)] : kit.Pick(buyers);
                var order = new Order
                {
                    TenantId = tenant.Id, StoreId = store.Id, Number = 1001 + i, Code = codesUsed[i], CustomerId = buyer.Customer.Id, CustomerName = buyer.Customer.Name,
                    Phone = buyer.Customer.Phone, Currency = store.Currency, CreatedAt = placed,
                    Fulfilment = kit.Chance(buyer.PicksUp ? 0.8 : 0.08) ? Fulfilment.Pickup : Fulfilment.Delivery,
                    Note = kit.Chance(0.15) ? kit.Pick(Notes) : null,
                };
                buyer.Customer.OrdersCount++;
                if (buyer.Customer.OrdersCount == 1) buyer.Customer.CreatedAt = placed;
                if (order.Fulfilment == Fulfilment.Delivery)
                {
                    var zone = zones[buyer.Zone];
                    order.DeliveryZoneId = zone.Id;
                    order.DeliveryZoneName = zone.Name;
                    order.DeliveryFeeMinor = zone.FeeMinor;
                    order.Address = buyer.Address;
                    buyer.Customer.Address = buyer.Address;
                }

                // One to four different products.
                var lines = kit.Chance(0.5) ? 1 : kit.Chance(0.6) ? 2 : kit.Chance(0.75) ? 3 : 4;
                var chosen = new HashSet<Guid>();
                while (order.Items.Count < lines)
                {
                    var (spec, product) = kit.Pick(weighted);
                    if (!chosen.Add(product.Id)) continue;
                    var variant = product.Variants.Count > 0 ? kit.Pick(product.Variants) : null;
                    var quantity = spec.Cat == 2 || spec.Naira < 8_000 ? kit.Between(1, 3) : kit.Chance(0.15) ? 2 : 1;
                    var unit = variant?.PriceMinor ?? product.PriceMinor;
                    order.Items.Add(new OrderItem
                    {
                        TenantId = tenant.Id, OrderId = order.Id, ProductId = product.Id, VariantId = variant?.Id, NameSnapshot = product.Name, VariantSnapshot = variant?.Title,
                        UnitPriceMinor = unit, Quantity = quantity, LineTotalMinor = unit * quantity, CreatedAt = placed,
                        ProductStockTaken = finals.ContainsKey((product.Id, null)),
                        VariantStockTaken = variant is not null && finals.ContainsKey((product.Id, variant.Id)),
                    });
                }
                order.SubtotalMinor = order.Items.Sum(x => x.LineTotalMinor);
                Discount(order, buyer);
                order.TotalMinor = OrderPricing.Total(order.SubtotalMinor, order.DeliveryFeeMinor, order.DiscountMinor);
                var orderUrl = appUrls.OrderUrl(order.PublicToken);
                order.WhatsappMessage = WhatsAppMessage.Build(order, orderUrl, order.TotalMinor > 0 ? OrderPaymentService.PayUrl(orderUrl) : null);

                foreach (var item in order.Items)
                {
                    var variant = item.VariantId is { } vid ? products.First(p => p.Product.Id == item.ProductId).Product.Variants.First(v => v.Id == vid) : null;
                    if (item.ProductStockTaken)
                        changes.Add(new(item.ProductId!.Value, null, item.NameSnapshot, null, placed, -item.Quantity, StockChangeKind.Sale, $"Order #{order.Number}", Order: order));
                    if (item.VariantStockTaken)
                        changes.Add(new(item.ProductId!.Value, variant!.Id, item.NameSnapshot, variant.Title, placed, -item.Quantity, StockChangeKind.Sale, $"Order #{order.Number}", Order: order));
                }

                Lifecycle(order, (Now - placed).TotalDays);
                orders.Add(order);
                items.AddRange(order.Items);
                history.AddRange(order.History);
            }
            customers.AddRange(buyers.Select(b => b.Customer).Where(c => c.OrdersCount > 0));
            // The "used up" code: its limit is the uses it had.
            var lagos = codes.First(c => c.Code == "LAGOS2000");
            if (lagos.Uses > 0) lagos.MaxUses = lagos.Uses;
        }

        /// <summary>Codes as the app makes them (six letters from its alphabet), unique across every store.</summary>
        private async Task<List<string>> UniqueCodesAsync(AppDbContext db, int count, CancellationToken ct)
        {
            var result = new List<string>();
            while (result.Count < count)
            {
                var batch = new List<string>();
                while (batch.Count < count - result.Count)
                {
                    var code = new string(Enumerable.Range(0, 6).Select(_ => CodeAlphabet[Rng.Next(CodeAlphabet.Length)]).ToArray());
                    if (!result.Contains(code) && !batch.Contains(code)) batch.Add(code);
                }
                var taken = await db.Orders.IgnoreQueryFilters().Where(o => batch.Contains(o.Code)).Select(o => o.Code).ToListAsync(ct);
                result.AddRange(batch.Except(taken));
            }
            return result;
        }

        /// <summary>A code the customer might have typed, priced by the app's rule at the time of the order (uses so far, expiry, minimum).</summary>
        private void Discount(Order order, Buyer buyer)
        {
            DiscountCode? code = null;
            var at = order.CreatedAt;
            var black = codes.First(c => c.Code == "BLACKFRIDAY20");
            var december = codes.First(c => c.Code == "DECEMBER15");
            if (at >= black.CreatedAt && at < black.ExpiresAt && kit.Chance(0.55)) code = black;
            else if (at >= december.CreatedAt && kit.Chance(0.4)) code = december;
            else if (buyer.Customer.OrdersCount == 1 && kit.Chance(0.25)) code = codes.First(c => c.Code == "WELCOME10");
            else if (at < Now.AddDays(-14) && kit.Chance(0.15)) code = codes.First(c => c.Code == "LAGOS2000");
            else if (at < Now.AddDays(-20) && order.SubtotalMinor >= 50_000 * 100 && kit.Chance(0.5)) code = codes.First(c => c.Code == "VIP5000");
            if (code is null) return;
            var live = new DiscountCode
            {
                StoreId = store.Id, Code = code.Code, Type = code.Type, Value = code.Value, MinOrderMinor = code.MinOrderMinor, ExpiresAt = code.ExpiresAt,
                MaxUses = code.MaxUses, Uses = code.Uses, IsActive = true, // VIP5000 was paused after these orders
            };
            var result = OrderPricing.ApplyDiscount(live, code.Code, order.SubtotalMinor, store.Currency, at);
            if (result.AmountMinor == 0) return;
            order.DiscountMinor = result.AmountMinor;
            order.DiscountCode = result.AppliedCode;
            code.Uses++;
        }

        /// <summary>What happened to the order after it was placed, by its age: the status history, payment and a cancel's stock return.</summary>
        private void Lifecycle(Order order, double ageDays)
        {
            var r = Rng.NextDouble();
            OrderStatus status = ageDays < 2
                ? r < 0.5 ? OrderStatus.New : r < 0.72 ? OrderStatus.Confirmed : r < 0.9 ? OrderStatus.Paid : OrderStatus.Cancelled
                : ageDays < 5
                    ? r < 0.12 ? OrderStatus.New : r < 0.4 ? OrderStatus.Confirmed : r < 0.75 ? OrderStatus.Paid : r < 0.88 ? OrderStatus.Delivered : OrderStatus.Cancelled
                    : r < 0.78 ? OrderStatus.Delivered : r < 0.9 ? OrderStatus.Cancelled : r < 0.96 ? OrderStatus.Paid : OrderStatus.Confirmed;
            var online = kit.Chance(0.55);
            // The steps, as (status, note, by); null "by" is the customer or Paystack.
            var steps = new List<(OrderStatus Status, string? Note, Guid? By, bool Online, double Hours)>();
            Guid By() => team[kit.Between(0, team.Length - 1)];
            var pickup = order.Fulfilment == Fulfilment.Pickup;
            switch (status)
            {
                case OrderStatus.Confirmed:
                    steps.Add((OrderStatus.Confirmed, kit.Chance(0.4) ? "Confirmed on WhatsApp" : null, By(), false, 0.5));
                    break;
                case OrderStatus.Paid when online:
                    steps.Add((OrderStatus.Paid, null, null, true, 0.3));
                    break;
                case OrderStatus.Paid:
                    steps.Add((OrderStatus.Confirmed, kit.Chance(0.4) ? "Confirmed on WhatsApp" : null, By(), false, 0.5));
                    steps.Add((OrderStatus.Paid, kit.Chance(0.6) ? "Bank transfer received" : null, By(), false, 3));
                    break;
                case OrderStatus.Delivered:
                    var later = kit.Chance(0.2) && !online; // paid on delivery
                    if (online) steps.Add((OrderStatus.Paid, null, null, true, 0.3));
                    else
                    {
                        steps.Add((OrderStatus.Confirmed, kit.Chance(0.4) ? "Confirmed on WhatsApp" : null, By(), false, 0.5));
                        if (!later) steps.Add((OrderStatus.Paid, kit.Chance(0.6) ? "Bank transfer received" : null, By(), false, 3));
                    }
                    steps.Add((OrderStatus.Delivered, pickup ? "Collected at the shop" : kit.Chance(0.5) ? "Delivered by our dispatch rider" : null, By(), false, kit.Between(18, 60)));
                    if (later && kit.Chance(0.85)) steps.Add((OrderStatus.Delivered, "Marked as paid", By(), false, 1));
                    break;
                case OrderStatus.Cancelled:
                    if (kit.Chance(0.4)) steps.Add((OrderStatus.Confirmed, null, By(), false, 0.5));
                    steps.Add((OrderStatus.Cancelled, kit.Pick(CancelNotes), By(), false, kit.Between(4, 30)));
                    break;
            }

            AddHistory(order, OrderStatus.New, "Order placed", null, order.CreatedAt);
            // Fit the steps between the order and now (recent orders move faster).
            var total = steps.Sum(s => s.Hours);
            var room = (Now.AddMinutes(-5) - order.CreatedAt).TotalHours;
            var scale = total > room * 0.9 ? room * 0.9 / total : 1;
            var at = order.CreatedAt;
            foreach (var step in steps)
            {
                at = at.AddMinutes(Math.Max(1, step.Hours * 60 * scale));
                var note = step.Note;
                if (step.Online)
                {
                    var reference = $"{OrderPaymentService.ReferencePrefix}{order.Id:N}_demo{Rng.NextInt64(0, 1L << 48):x12}";
                    payments.Add(new OrderPayment
                    {
                        TenantId = tenant.Id, OrderId = order.Id, Reference = reference, AmountMinor = order.TotalMinor, Currency = order.Currency,
                        Status = OrderPaymentState.Succeeded, PaidAt = at, CreatedAt = at.AddMinutes(-3),
                    });
                    note = $"Paid online, {Money.Format(order.TotalMinor, order.Currency)} (Paystack {reference})";
                }
                if (step.Status == OrderStatus.Paid || step.Note == "Marked as paid") order.PaymentStatus = OrderPaymentStatus.Paid;
                if (step.Status == OrderStatus.Cancelled) Restock(order, at);
                order.Status = step.Status;
                AddHistory(order, step.Status, note, step.By, at);
            }
            order.UpdatedAt = order.History.Count > 1 ? at : null;
        }

        private void AddHistory(Order order, OrderStatus status, string? note, Guid? by, DateTimeOffset at) =>
            order.History.Add(new OrderStatusHistory { TenantId = tenant.Id, OrderId = order.Id, Status = status, Note = note, ChangedBy = by, CreatedAt = at });

        private void Restock(Order order, DateTimeOffset at)
        {
            foreach (var item in order.Items)
            {
                if (item.ProductStockTaken)
                    changes.Add(new(item.ProductId!.Value, null, item.NameSnapshot, null, at, item.Quantity, StockChangeKind.Cancellation, $"Order #{order.Number} cancelled", Order: order));
                if (item.VariantStockTaken)
                    changes.Add(new(item.ProductId!.Value, item.VariantId, item.NameSnapshot, item.VariantSnapshot, at, item.Quantity, StockChangeKind.Cancellation,
                        $"Order #{order.Number} cancelled", Order: order));
            }
        }

        // ---------- Stock ----------

        /// <summary>
        /// Works each tracked count back from where it ends: the opening count is the final count less everything logged after it. A count
        /// that would have dipped below zero (or opened empty) opens higher and is brought back by a recount at the end, so the log always adds up.
        /// </summary>
        private void Stock(Guid admin, Guid staff)
        {
            // A few deliveries from the tailors three weeks ago.
            var restockAt = DemoKit.At(Today.AddDays(-21), 11, 30).AddSeconds(30);
            foreach (var key in finals.Keys.Where((_, i) => i % 5 == 1).ToList())
            {
                var sold = -changes.Where(c => c.ProductId == key.Item1 && c.VariantId == key.Item2 && c.At < restockAt).Sum(c => c.Delta);
                if (sold < 4) continue;
                var (name, title) = Names(key);
                changes.Add(new(key.Item1, key.Item2, name, title, restockAt, kit.Between(4, 10), StockChangeKind.Adjustment, "New delivery from the tailor", admin));
            }

            foreach (var (key, final) in finals)
            {
                var (name, title) = Names(key);
                var rows = changes.Where(c => c.ProductId == key.Item1 && c.VariantId == key.Item2).OrderBy(c => c.At).ToList();
                var opening = final - rows.Sum(c => c.Delta);
                var prefix = 0;
                var lowest = 0;
                foreach (var c in rows) { prefix += c.Delta; lowest = Math.Min(lowest, prefix); }
                // The count never goes below zero, and the store opened with at least one.
                var extra = Math.Max(-lowest, 1) - opening;
                if (extra > 0)
                {
                    opening += extra;
                    var last = rows.Count > 0 ? rows[^1].At : Opened;
                    var at = last.AddHours(2) < Now ? last.AddHours(2) : last.AddMinutes(1);
                    rows.Add(new(key.Item1, key.Item2, name, title, at, -extra, StockChangeKind.Adjustment, "Recount: sold at the Lekki pop-up market", staff));
                }
                var running = opening;
                log.Add(Row(key, name, title, Opened.AddMinutes(1), opening, opening, StockChangeKind.Count, "Stock count set in the product form", kit.Owner.Id, null));
                foreach (var c in rows)
                {
                    running += c.Delta;
                    log.Add(Row(key, name, title, c.At, c.Delta, running, c.Kind, c.Reason, c.By, c.Order));
                }
                if (running != final) throw new InvalidOperationException($"Demo stock for {name} {title} ends at {running}, not {final}.");

                var product = products.First(p => p.Product.Id == key.Item1).Product;
                if (key.Item2 is { } vid) product.Variants.First(v => v.Id == vid).LowStockAlerted = final <= store.LowStockThreshold;
                else product.LowStockAlerted = final <= store.LowStockThreshold;
            }
        }

        private (string Name, string? Title) Names((Guid ProductId, Guid? VariantId) key)
        {
            var product = products.First(p => p.Product.Id == key.ProductId).Product;
            return (product.Name, key.VariantId is { } vid ? product.Variants.First(v => v.Id == vid).Title : null);
        }

        private StockAdjustment Row((Guid ProductId, Guid? VariantId) key, string name, string? title, DateTimeOffset at, int delta, int after,
            StockChangeKind kind, string reason, Guid? by, Order? order) => new()
        {
            TenantId = tenant.Id, StoreId = store.Id, ProductId = key.ProductId, VariantId = key.VariantId, ProductName = name, VariantTitle = title,
            Delta = delta, QuantityAfter = after, Kind = kind, Reason = reason, ChangedBy = by, OrderId = order?.Id, OrderNumber = order?.Number, CreatedAt = at,
        };
    }
}
