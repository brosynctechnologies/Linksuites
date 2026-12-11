using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Courses;
using Saas.Domain.Core;
using Saas.Domain.Courses;
using Saas.Domain.Payouts;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// LearnLink demo data: a Lagos tech and business skills academy with eight courses (marketplace-approved, academy-only, in review,
/// rejected, free and a draft), their curricula and quizzes, a tutor, about 120 learners with two months of enrolments, progress, quiz
/// attempts, certificates, notes, Q&amp;A and reviews, coupons, course sales (recorded as paid; no money moved) with their earnings, and
/// payouts (display only, never sent). Rows are inserted as the application makes them, with backdated times; counters (students, ratings,
/// coupon uses) agree with the rows. Only the kit's fixed-seed random source is used.
/// </summary>
public sealed class CourseDemoSeeder : IDemoSeeder
{
    public string Product => Products.Courses;

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var tenant = await kit.CreateBusinessAsync("courses:main", "Demo Yaba Skills Academy", "demo-yaba-skills-academy", ct);
        report.TenantIds.Add(tenant.Id);
        report.Logins.Add(new DemoLogin(tenant.Name, "Owner (studio, earnings and payouts)", kit.Owner.Email!));
        await new AcademySeed(kit, tenant, report).RunAsync(ct);
        return report;
    }

    internal sealed record QuizItem(string Prompt, string Answer, string[] Wrong);

    internal sealed record CourseSpec(string Title, string Subtitle, string Category, CourseLevel Level, long PriceMinor, CourseStatus Status,
        MarketplaceStatus Market, double Weight, int CreatedDaysAgo, string[] Outcomes, string[] Requirements, (string Title, string[] Lessons)[] Sections,
        QuizItem[] Quiz, (string Statement, bool True) Fact, (string Prompt, string[] Accepted) Short, bool Worksheet)
    {
        public bool IsFree => PriceMinor == 0;
    }

    private static readonly CourseSpec[] Specs =
    [
        new("Excel for Business: Data, Dashboards and Reports", "From messy sales sheets to a one-page dashboard your manager will love", "Business",
            CourseLevel.Beginner, 2_500_000, CourseStatus.Published, MarketplaceStatus.Approved, 0.18, 85,
            ["Clean and structure raw business data", "Use XLOOKUP, SUMIFS and pivot tables with confidence", "Build a one-page sales dashboard", "Automate a monthly report"],
            ["A laptop with Excel 2019 or Microsoft 365", "No prior Excel experience needed"],
            [
                ("Getting started", ["Welcome and how to use this course", "The Excel screen and shortcuts that save hours", "Entering and formatting data properly"]),
                ("Formulas that do the work", ["SUMIFS, COUNTIFS and AVERAGEIFS", "XLOOKUP for matching customer records"]),
                ("Pivot tables and dashboards", ["Your first pivot table", "Charts that tell a story", "Building the sales dashboard"]),
            ],
            [
                new("Which function returns a value from a matching row in another table?", "XLOOKUP", ["SUMIFS", "CONCAT", "TRIM"]),
                new("What does SUMIFS do?", "Adds values that meet one or more conditions", ["Counts blank cells", "Sorts a range", "Rounds a number"]),
                new("Which shortcut turns a range into a Table?", "Ctrl + T", ["Ctrl + P", "Ctrl + Shift + L", "Alt + F4"]),
                new("A pivot table is best for...", "Summarising large data by categories", ["Writing letters", "Drawing shapes", "Checking spelling"]),
                new("Where do you change what a pivot table adds up?", "The Values area", ["The Rows area", "The page header", "The status bar"]),
                new("A good dashboard should...", "Show the few numbers that matter at a glance", ["Use every chart type", "Hide the totals", "Avoid titles"]),
            ],
            ("A pivot table changes your original data.", false), ("Which Excel feature summarises data by category without formulas? (two words)", ["pivot table", "pivot tables"]), true),
        new("Python Programming: From Zero to Job-Ready", "Learn to code with Python by building tools for real Nigerian businesses", "Technology and coding",
            CourseLevel.Beginner, 4_500_000, CourseStatus.Published, MarketplaceStatus.Approved, 0.22, 90,
            ["Write clean Python programs from scratch", "Work with lists, dictionaries and files", "Call web APIs and process JSON", "Build a small inventory app for a shop"],
            ["A laptop (Windows, Mac or Linux)", "Curiosity; no coding experience needed"],
            [
                ("Python basics", ["Installing Python and VS Code", "Variables, numbers and text", "Making decisions with if"]),
                ("Collections and loops", ["Lists and for loops", "Dictionaries for real-world records"]),
                ("Building a real project", ["Reading and writing files", "Calling a web API", "Project: a shop inventory tracker"]),
            ],
            [
                new("Which keyword starts a loop over a list?", "for", ["loop", "repeat", "each"]),
                new("What is the result of len([3, 5, 7])?", "3", ["15", "7", "2"]),
                new("Which type stores key-value pairs?", "dict", ["list", "tuple", "str"]),
                new("Which function reads a JSON string into Python objects?", "json.loads", ["json.dumps", "open", "print"]),
                new("What does 'with open(...) as f' take care of?", "Closing the file for you", ["Encrypting the file", "Deleting the file", "Renaming the file"]),
                new("Which HTTP method usually fetches data from an API?", "GET", ["POST", "DELETE", "PATCH"]),
            ],
            ("In Python, indentation is part of the syntax.", true), ("What keyword defines a function in Python?", ["def"]), true),
        new("Digital Marketing for Nigerian Small Businesses", "Instagram, WhatsApp and Google tools that bring paying customers", "Marketing",
            CourseLevel.Beginner, 1_800_000, CourseStatus.Published, MarketplaceStatus.Approved, 0.14, 80,
            ["Plan a month of content in one afternoon", "Run a small Instagram ad that pays for itself", "Sell on WhatsApp Business with catalogues", "Read the numbers that matter"],
            ["A business or side hustle to promote", "A smartphone"],
            [
                ("Foundations", ["Who your customer really is", "Choosing the right channels", "Writing posts that sell"]),
                ("Social selling", ["WhatsApp Business catalogues and labels", "Instagram content that converts"]),
                ("Ads and measurement", ["Your first ₦5,000 ad", "Google Business Profile for local search", "Reading your results"]),
            ],
            [
                new("What should you define before posting content?", "Your target customer", ["Your font", "Your logo colour", "Your office address"]),
                new("Which WhatsApp Business feature shows products?", "Catalogue", ["Status mute", "Archive", "Broadcast lists only"]),
                new("A call to action tells people...", "What to do next", ["Your history", "Your prices only", "Nothing"]),
                new("What does CTR measure?", "How many people clicked after seeing the ad", ["Total sales", "Followers lost", "Page loading speed"]),
                new("Google Business Profile helps most with...", "Local search and maps", ["Email newsletters", "Payroll", "Bookkeeping"]),
                new("A small test ad should...", "Have one clear goal and a small budget", ["Target everyone", "Run without a link", "Use ten different offers"]),
            ],
            ("More followers always means more sales.", false), ("What does the 'C' in CTR stand for?", ["click", "clicks"]), true),
        new("UI/UX Design Fundamentals with Figma", "Design simple, beautiful app screens people can actually use", "Design",
            CourseLevel.Intermediate, 3_500_000, CourseStatus.Published, MarketplaceStatus.NotListed, 0.10, 75,
            ["Run quick user interviews", "Turn ideas into wireframes", "Build a clickable prototype in Figma", "Present your design case study"],
            ["A free Figma account", "Basic computer skills"],
            [
                ("Thinking like a designer", ["What UX really means", "User interviews on a budget", "Personas and journeys"]),
                ("From sketch to wireframe", ["Information architecture", "Wireframing in Figma"]),
                ("Visual design and prototyping", ["Colour, type and spacing", "Components and auto layout", "Prototyping and handover"]),
            ],
            [
                new("What does UX stand for?", "User experience", ["User exchange", "Universal export", "Unique extension"]),
                new("A wireframe focuses on...", "Layout and structure", ["Final colours", "Brand photography", "Animations"]),
                new("Which Figma feature makes reusable buttons?", "Components", ["Comments", "Version history", "Export"]),
                new("A persona is...", "A profile that represents a group of users", ["A real customer's password", "A colour palette", "A font family"]),
                new("Auto layout in Figma helps you...", "Keep spacing consistent as content changes", ["Write code", "Send emails", "Resize photos only"]),
                new("A prototype is used to...", "Test the flow before building", ["Replace the developer", "Store files", "Count users"]),
            ],
            ("Good UX design starts with understanding users.", true), ("What is the free design tool used in this course?", ["figma"]), true),
        new("Personal Finance and Investing Basics", "Budget, save and invest your naira wisely, with no jargon", "Finance and accounting",
            CourseLevel.Beginner, 0, CourseStatus.Published, MarketplaceStatus.Approved, 0.18, 70,
            ["Build a monthly budget that works", "Set up an emergency fund", "Understand treasury bills, mutual funds and stocks", "Avoid common money traps"],
            ["Nothing but the will to start"],
            [
                ("Your money today", ["Where does your money go?", "The 50/30/20 budget, Naija style", "Getting out of bad debt"]),
                ("Saving with purpose", ["Emergency funds", "Savings apps and what to check"]),
                ("Investing basics", ["Treasury bills and money market funds", "Stocks on the NGX", "Avoiding Ponzi schemes"]),
            ],
            [
                new("In a 50/30/20 budget, the 20 is for...", "Savings and debt repayment", ["Fun", "Rent only", "Transport"]),
                new("An emergency fund should cover about...", "3 to 6 months of expenses", ["One week", "Ten years", "Nothing"]),
                new("High-interest debt should be...", "Paid off as soon as possible", ["Ignored", "Increased", "Hidden"]),
                new("Treasury bills are issued by...", "The Central Bank on behalf of the government", ["Commercial banks only", "Telecom companies", "Your employer"]),
                new("A promise of 'guaranteed 40% monthly returns' is most likely...", "A Ponzi scheme", ["A treasury bill", "A savings account", "A pension"]),
                new("Diversification means...", "Spreading money across different investments", ["Putting everything in one stock", "Saving in cash only", "Borrowing to invest"]),
            ],
            ("Higher promised returns usually mean higher risk.", true), ("How many months of expenses is the minimum recommended emergency fund?", ["3", "three"]), false),
        new("Data Analysis with SQL and Power BI", "Answer business questions with SQL and share them as live reports", "Technology and coding",
            CourseLevel.Intermediate, 4_000_000, CourseStatus.Published, MarketplaceStatus.InReview, 0.10, 45,
            ["Write SELECT queries with joins and grouping", "Clean data with SQL", "Model data in Power BI", "Publish an interactive report"],
            ["Comfortable with Excel", "A Windows laptop for Power BI Desktop"],
            [
                ("SQL foundations", ["Databases and tables", "SELECT, WHERE and ORDER BY", "Aggregates and GROUP BY"]),
                ("Joining data", ["INNER and LEFT joins", "Cleaning data with SQL"]),
                ("Power BI reports", ["Loading data into Power BI", "Measures with DAX", "Publishing your report"]),
            ],
            [
                new("Which clause filters rows?", "WHERE", ["ORDER BY", "SELECT", "FROM"]),
                new("Which join keeps every row of the left table?", "LEFT JOIN", ["INNER JOIN", "CROSS JOIN", "SELF JOIN"]),
                new("COUNT(*) with GROUP BY region gives...", "The number of rows per region", ["The sum of all sales", "The first region", "Nothing"]),
                new("In Power BI, a measure is...", "A calculation evaluated in the report's context", ["A table of raw data", "A colour theme", "A file format"]),
                new("DAX stands for...", "Data Analysis Expressions", ["Digital Access Exchange", "Data Archive Export", "Dynamic Axis"]),
                new("Which clause sorts results?", "ORDER BY", ["GROUP BY", "HAVING", "LIMIT"]),
            ],
            ("HAVING filters groups after aggregation.", true), ("Which SQL keyword removes duplicate rows from results?", ["distinct"]), false),
        new("Project Management Essentials", "Plan, run and close projects on time, PMP-style", "Professional certifications",
            CourseLevel.AllLevels, 3_000_000, CourseStatus.Published, MarketplaceStatus.Rejected, 0.08, 60,
            ["Write a project charter", "Build a work breakdown structure and schedule", "Manage risks and stakeholders", "Close projects and capture lessons"],
            ["Some work experience helps"],
            [
                ("Starting right", ["What a project is (and isn't)", "The project charter", "Stakeholder mapping"]),
                ("Planning", ["Work breakdown structure", "Scheduling with Gantt charts"]),
                ("Delivering", ["Risk registers", "Status reports that people read", "Closing the project"]),
            ],
            [
                new("A project charter...", "Formally authorises the project", ["Lists staff salaries", "Is written after closing", "Replaces the schedule"]),
                new("WBS stands for...", "Work breakdown structure", ["Weekly budget sheet", "Web based system", "Work balance score"]),
                new("A Gantt chart shows...", "Tasks over time", ["Profit and loss", "Org structure", "Customer reviews"]),
                new("A risk register records...", "Risks, their impact and responses", ["Only completed tasks", "Employee leave", "Bank balances"]),
                new("The critical path is...", "The longest chain of dependent tasks", ["The cheapest task", "The first task", "Optional work"]),
                new("Lessons learned are captured...", "Throughout and at the close of the project", ["Never", "Only by the client", "Before the charter"]),
            ],
            ("Every project has a definite start and end.", true), ("What does the 'S' in WBS stand for?", ["structure"]), false),
        new("Freelancing and Remote Work for Africans", "Win clients on global platforms and get paid without stress", "Personal development",
            CourseLevel.AllLevels, 1_200_000, CourseStatus.Draft, MarketplaceStatus.NotListed, 0, 10,
            ["Package your skills into services", "Write proposals that win", "Get paid internationally"],
            ["A skill you can sell"],
            [
                ("Getting ready", ["Choosing your niche", "Building a portfolio in a weekend"]),
                ("Winning work", ["Writing proposals that win", "Pricing your services"]),
            ],
            [], ("", false), ("", []), false),
    ];

    private static readonly string[] ReviewComments =
    [
        "Very practical. I used what I learnt at work the next day.", "Clear explanations, and the examples are Nigerian, which helps a lot.",
        "Worth every kobo. The quizzes kept me honest.", "Good course, but I wish the later lessons were a bit longer.", "The tutor answers questions quickly. Thank you!",
        "I finally understand this topic after years of avoiding it.", "Straight to the point, no long talk.", "Nice one. Please add an advanced version.",
        "The project at the end tied everything together.", "Some lessons felt rushed, but overall solid.", "My manager noticed the difference in my reports.",
        "Perfect for beginners like me.", null!, null!,
    ];

    private static readonly string[] QuestionBodies =
    [
        "Please can you share the sample file used in this lesson?", "Does this also work on a Mac?", "I'm getting a different result from the one in the lesson. What could be wrong?",
        "Is there a shortcut for this on Android?", "How long should this exercise take a beginner?", "Can you recommend extra practice for this part?",
        "Will this be on the final quiz?", "What's the difference between this approach and the one in the previous lesson?", "Is this still valid in 2026?",
    ];

    private static readonly string[] TutorAnswers =
    [
        "Great question! The file is attached under the lesson resources now.", "Yes, it works the same way; only the shortcut keys differ (use Cmd instead of Ctrl).",
        "Check that your range starts from the first row of data. Send a screenshot if it still doesn't match.", "About 20 minutes the first time. It gets faster with practice.",
        "Try the exercise again with your own data; that is the best practice.", "Good catch. This approach is faster for larger data; the earlier one is simpler to read.",
    ];

    private static readonly string[] NoteBodies =
    [
        "Revisit this before the quiz.", "Key idea: start small, then improve.", "Try this on the shop's sales sheet on Monday.", "Shortcut list: copy into my notebook.",
        "Ask the tutor about the second example.", "This part was confusing; watch again.", "Use this template for the client report.", "Remember the three steps!",
    ];

    private sealed class AcademySeed(DemoKit kit, Tenant tenant, DemoSeedReport report)
    {
        private Random Rng => kit.Rng;
        private DateTimeOffset Now => kit.Now;
        private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

        private sealed record Learner(AppUser User, DateOnly Joined);
        private sealed record Built(CourseSpec Spec, Course Course, List<Lesson> Lessons);

        private Academy academy = null!;
        private AppUser tutor = null!;
        private readonly List<Built> courses = [];
        private readonly List<Learner> learners = [];
        private readonly Dictionary<string, CourseCoupon> coupons = [];
        private long feePercent;

        // Rows made in memory, inserted together.
        private readonly List<Enrollment> enrollments = [];
        private readonly List<CourseOrder> orders = [];
        private readonly List<Earning> earnings = [];
        private readonly List<LessonProgress> progress = [];
        private readonly List<QuizAttempt> attempts = [];
        private readonly List<Certificate> certificates = [];
        private readonly List<LessonNote> notes = [];
        private readonly List<LessonQuestion> questions = [];
        private readonly List<CourseReview> reviews = [];
        private readonly List<Payout> payouts = [];
        private readonly HashSet<string> codes = [];

        private Task InAcademyAsync(Func<IServiceProvider, AppDbContext, Task> work) => kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, work);

        public async Task RunAsync(CancellationToken ct)
        {
            var steps = new List<(string Name, Func<CancellationToken, Task> Run)>
            {
                ("academy", AcademyAsync), ("courses", CoursesAsync), ("learners", LearnersAsync), ("enrolments and sales", EnrolmentsAsync),
                ("payouts", PayoutsAsync), ("save", SaveAsync),
            };
            var timings = new List<string>();
            foreach (var (name, run) in steps)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await run(ct);
                timings.Add($"{name} {watch.Elapsed.TotalSeconds:0.0}s");
            }
            await kit.Log.WriteLineAsync($"  {tenant.Name}: {string.Join(", ", timings)}");
        }

        private DateTimeOffset Clamp(DateTimeOffset at) => at <= Now ? at : Now.AddMinutes(-kit.Between(5, 90));

        private DateTimeOffset DayTime(DateOnly day) => Clamp(DemoKit.At(day, kit.Between(7, 21), kit.Between(0, 59)));

        private string CertificateCode()
        {
            while (true)
            {
                var code = string.Create(10, Rng, static (span, rng) =>
                {
                    for (var i = 0; i < span.Length; i++) span[i] = Alphabet[rng.Next(Alphabet.Length)];
                });
                if (codes.Add(code)) return code;
            }
        }

        // ---------- Academy, tutor, pictures ----------

        private async Task AcademyAsync(CancellationToken ct)
        {
            var storage = kit.Services.GetRequiredService<IFileStorage>();
            async Task<string> Save(string key, byte[] bytes, string type)
            {
                using var stream = new MemoryStream(bytes);
                return await storage.SaveAsync(key, stream, type, ct);
            }
            var logo = await Save("demo/courses/logo.png", DemoImages.Picture(256, 256, "#1d4ed8", "YSA", "Yaba Skills", png: true), "image/png");
            for (var i = 0; i < Specs.Length; i++)
            {
                var spec = Specs[i];
                var label = spec.Title.Split(':')[0];
                if (label.Length > 22) label = string.Join(' ', label.Split(' ').Take(3));
                var url = await Save($"demo/courses/course-{i + 1}.jpg", DemoImages.Picture(960, 540, DemoImages.Colour(i), label, spec.Category), "image/jpeg");
                thumbnails.Add(url);
                if (spec.Worksheet)
                    worksheets[i] = (await Save($"demo/courses/worksheet-{i + 1}.png",
                        DemoImages.Picture(800, 1100, DemoImages.Colour(i + 3), "Worksheet", label, png: true), "image/png"), $"demo/courses/worksheet-{i + 1}.png");
            }

            tutor = await kit.EnsureUserAsync(kit.PlusEmail("learn.tutor"), "Tobi Adekunle", ct);
            report.Logins.Add(new DemoLogin(tenant.Name, "Tutor (staff: courses, students, Q&A)", tutor.Email!));

            await InAcademyAsync(async (sp, db) =>
            {
                academy = await db.Academies.FirstAsync(ct);
                academy.Headline = "Practical tech and business skills, taught in Lagos";
                academy.Bio = "Yaba Skills Academy trains young professionals and small business owners in the skills employers and customers pay for: "
                    + "spreadsheets, coding, design, marketing, data and money. Our tutors work in Lagos tech and business every day.";
                academy.LogoUrl = logo;
                academy.BrandColor = "#1d4ed8";
                academy.PayoutAccount = new PayoutAccount
                {
                    BankName = "Guaranty Trust Bank", AccountNumber = "0451234789", AccountName = "YABA SKILLS ACADEMY LTD", BankCode = "058",
                    VerifiedAt = Now.AddDays(-80),
                };
                db.Memberships.Add(new Membership { UserId = tutor.Id, Role = MemberRole.Staff, InvitedBy = kit.Owner.Id, CreatedAt = Now.AddDays(-88) });
                var top = await db.Plans.Where(p => p.Product == Products.Courses && p.Pricing == PlanPricing.Fixed).OrderByDescending(p => p.SortOrder).ThenByDescending(p => p.PriceMinor).FirstAsync(ct);
                feePercent = top.Limit(LimitKeys.AcademyFeePercent);
                await db.SaveChangesAsync(ct);
            });
            report.Count("tutors", 1);
        }

        private readonly List<string> thumbnails = [];
        private readonly Dictionary<int, (string Url, string Key)> worksheets = [];

        // ---------- Courses, curricula, quizzes ----------

        private async Task CoursesAsync(CancellationToken ct)
        {
            var categories = await InAcademyAsync2(db => db.CourseCategories.AsNoTracking().ToDictionaryAsync(c => c.Name, c => c.Id, ct));
            for (var i = 0; i < Specs.Length; i++)
            {
                var spec = Specs[i];
                var created = Now.AddDays(-spec.CreatedDaysAgo);
                var published = spec.Status == CourseStatus.Published ? created.AddDays(kit.Between(3, 6)) : (DateTimeOffset?)null;
                var course = new Course
                {
                    Title = spec.Title, Slug = Slugs.From(spec.Title), Subtitle = spec.Subtitle, CategoryId = categories.TryGetValue(spec.Category, out var cat) ? cat : null,
                    Description = $"{spec.Subtitle}.\n\nThis course is practical from the first lesson: short lessons, real examples from Lagos businesses, "
                        + "and quizzes to check you've got it before moving on.\n\n**By the end you will be able to:**\n"
                        + string.Join("\n", spec.Outcomes.Select(o => $"- {o}")),
                    Level = spec.Level, ThumbnailUrl = thumbnails[i], PriceMinor = spec.PriceMinor, Currency = "NGN", IsFree = spec.IsFree,
                    Outcomes = [.. spec.Outcomes], Requirements = [.. spec.Requirements], Status = spec.Status,
                    ListOnMarketplace = spec.Market != MarketplaceStatus.NotListed, MarketplaceStatus = spec.Market,
                    SubmittedAt = spec.Market switch
                    {
                        MarketplaceStatus.InReview => Now.AddDays(-2).AddHours(-3),
                        MarketplaceStatus.NotListed => null,
                        _ => published!.Value.AddDays(1),
                    },
                    MarketplaceNote = spec.Market == MarketplaceStatus.Rejected
                        ? "Thanks for submitting. Please add captions or transcripts to the lessons and a clearer course thumbnail, then send it again."
                        : null,
                    PublishedAt = published, CreatedAt = created, UpdatedAt = published ?? created.AddDays(2),
                };
                var lessons = new List<Lesson>();
                for (var s = 0; s < spec.Sections.Length; s++)
                {
                    var (title, titles) = spec.Sections[s];
                    var section = new CourseSection { CourseId = course.Id, Title = title, Position = s, CreatedAt = created };
                    course.Sections.Add(section);
                    var position = 0;
                    Lesson Add(Lesson lesson)
                    {
                        lesson.CourseId = course.Id;
                        lesson.SectionId = section.Id;
                        lesson.Position = position++;
                        lesson.CreatedAt = created.AddMinutes(lessons.Count * 7);
                        section.Lessons.Add(lesson);
                        lessons.Add(lesson);
                        return lesson;
                    }
                    foreach (var t in titles)
                        Add(new Lesson
                        {
                            Title = t, Type = LessonType.Text, IsPreview = lessons.Count == 0 || (s == 0 && position == 1 && kit.Chance(0.4)),
                            Content = LessonText(spec, title, t), DurationSec = kit.Between(5, 16) * 60,
                        });
                    if (s == 1 && spec.Worksheet && worksheets.TryGetValue(i, out var sheet))
                    {
                        var file = Add(new Lesson
                        {
                            Title = "Worksheet: practise what you learnt", Type = LessonType.File, DurationSec = 15 * 60,
                            Content = "Download the worksheet below, complete it with your own figures, and keep it for the final project.",
                        });
                        resources.Add(new LessonResource
                        {
                            LessonId = file.Id, Title = $"{title} worksheet", FileName = $"worksheet-{i + 1}.png", StorageKey = sheet.Key, Url = sheet.Url,
                            SizeBytes = 48_000 + i * 1_337, CreatedAt = created,
                        });
                    }
                    if (spec.Quiz.Length > 0 && s >= 1)
                        Add(new Lesson
                        {
                            Title = $"Quiz: {title}", Type = LessonType.Quiz, DurationSec = 10 * 60,
                            Content = "Answer the questions below. You need 70% to pass; you can try again.",
                            Quiz = BuildQuiz(spec, s == 1 ? spec.Quiz[..3] : spec.Quiz[3..], s == 1, timeLimit: s == 2 ? 15 : null),
                        });
                }
                courses.Add(new Built(spec, course, lessons));
            }
            report.Count("courses", courses.Count);
            report.Count("lessons", courses.Sum(c => c.Lessons.Count));
            report.Count("quizzes", courses.Sum(c => c.Lessons.Count(l => l.Type == LessonType.Quiz)));
        }

        private readonly List<LessonResource> resources = [];

        private Task<T> InAcademyAsync2<T>(Func<AppDbContext, Task<T>> work) =>
            kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, (_, db) => work(db));

        private static string LessonText(CourseSpec spec, string section, string lesson) =>
            $"## {lesson}\n\nPart of **{section}** in *{spec.Title}*.\n\n"
            + $"In this lesson we work through {lesson.ToLowerInvariant()} step by step, using an example from a small Lagos business: "
            + "a provisions shop in Yaba that wants to understand its customers and grow its sales.\n\n"
            + "### Key points\n\n- Start with the goal, then pick the tool.\n- Keep it simple enough to repeat every week.\n- Check your result against common sense.\n\n"
            + "### Try it yourself\n\nApply the steps to your own work or business, then note one thing you'd do differently next time. "
            + "Post your question under this lesson if you get stuck.";

        private QuizDefinition BuildQuiz(CourseSpec spec, QuizItem[] items, bool trueFalse, int? timeLimit)
        {
            var questions = items.Select(item =>
            {
                var options = item.Wrong.Select(w => new QuizOption { Text = w }).Append(new QuizOption { Text = item.Answer, IsCorrect = true })
                    .OrderBy(_ => Rng.Next()).ToList();
                return new QuizQuestion { Type = QuestionType.SingleChoice, Prompt = item.Prompt, Options = options, Explanation = $"The answer is: {item.Answer}." };
            }).ToList();
            if (trueFalse)
                questions.Add(new QuizQuestion
                {
                    Type = QuestionType.TrueFalse, Prompt = spec.Fact.Statement,
                    Options = [new QuizOption { Text = "True", IsCorrect = spec.Fact.True }, new QuizOption { Text = "False", IsCorrect = !spec.Fact.True }],
                    Explanation = spec.Fact.True ? "True." : "False.",
                });
            else
                questions.Add(new QuizQuestion
                {
                    Type = QuestionType.ShortAnswer, Prompt = spec.Short.Prompt, AcceptedAnswers = [.. spec.Short.Accepted],
                    Explanation = $"Accepted answer: {spec.Short.Accepted[0]}.",
                });
            return new QuizDefinition { PassMarkPercent = 70, TimeLimitMinutes = timeLimit, MaxAttempts = null, Shuffle = timeLimit is not null, Questions = questions };
        }

        // ---------- Learners ----------

        private async Task LearnersAsync(CancellationToken ct)
        {
            for (var i = 1; i <= 120; i++)
            {
                var female = kit.Chance(0.5);
                var name = $"{kit.Pick(female ? DemoNames.Female : DemoNames.Male)} {kit.Pick(DemoNames.Surnames)}";
                var email = i <= 3 ? kit.PlusEmail($"learner{i:00}") : DemoKit.BulkEmail($"learn.learner{i:000}");
                var user = await kit.EnsureUserAsync(email, name, ct);
                var joined = kit.Today.AddDays(-kit.Between(i <= 3 ? 40 : 1, 62));
                learners.Add(new Learner(user, joined));
                if (i <= 3) report.Logins.Add(new DemoLogin(tenant.Name, "Learner (sign in on LearnLink with an emailed code)", email));
            }
            report.Count("learners", learners.Count);
        }

        // ---------- Enrolments, sales, learning ----------

        private sealed record Journey(Learner Learner, Built Course, DateTimeOffset At, int? Done);

        private async Task EnrolmentsAsync(CancellationToken ct)
        {
            var live = courses.Where(c => c.Spec.Status == CourseStatus.Published).ToList();
            var start = Now.AddDays(-75);
            coupons["LAUNCH20"] = new CourseCoupon { Code = "LAUNCH20", DiscountType = CouponDiscountType.Percent, Value = 20, ExpiresAt = CourseRules.EndOfDayInLagos(kit.Today.AddDays(30)), CreatedAt = start };
            coupons["EASTER30"] = new CourseCoupon { Code = "EASTER30", DiscountType = CouponDiscountType.Percent, Value = 30, ExpiresAt = CourseRules.EndOfDayInLagos(kit.Today.AddDays(-25)), CreatedAt = start };
            coupons["PYTHON5K"] = new CourseCoupon { Code = "PYTHON5K", CourseId = live[1].Course.Id, DiscountType = CouponDiscountType.Fixed, Value = 500_000, MaxUses = 50, CreatedAt = start.AddDays(10) };
            coupons["SCHOLAR100"] = new CourseCoupon { Code = "SCHOLAR100", CourseId = courses[3].Course.Id, DiscountType = CouponDiscountType.Percent, Value = 100, MaxUses = 5, CreatedAt = start.AddDays(5) };
            coupons["WELCOME10"] = new CourseCoupon { Code = "WELCOME10", DiscountType = CouponDiscountType.Percent, Value = 10, IsActive = false, CreatedAt = start };
            var easterEnd = coupons["EASTER30"].ExpiresAt!.Value;

            // Who takes what: the three plus-address learners have set journeys, everyone else picks one to three courses.
            var plans = new List<Journey>();
            int Full(Built b) => b.Lessons.Count;
            Built ByIndex(int i) => courses[i];
            var fixedJourneys = new (int Learner, int Course, Func<Built, int> Done, int DaysAgo)[]
            {
                (0, 1, Full, 40), (0, 0, b => Full(b) / 2, 20), (0, 4, _ => 1, 3),
                (1, 2, b => Full(b) - 1, 25), (1, 3, _ => 2, 9),
                (2, 4, Full, 30), (2, 6, _ => 0, 2),
            };
            foreach (var j in fixedJourneys)
                plans.Add(new Journey(learners[j.Learner], ByIndex(j.Course), DayTime(kit.Today.AddDays(-j.DaysAgo)), j.Done(ByIndex(j.Course))));
            foreach (var learner in learners.Skip(3))
            {
                var r = Rng.NextDouble();
                var count = r < 0.35 ? 1 : r < 0.75 ? 2 : 3;
                var chosen = new List<Built>();
                while (chosen.Count < count)
                {
                    var pick = WeightedPick(live);
                    if (!chosen.Contains(pick)) chosen.Add(pick);
                }
                var span = kit.Today.DayNumber - learner.Joined.DayNumber;
                foreach (var c in chosen)
                    plans.Add(new Journey(learner, c, DayTime(learner.Joined.AddDays(kit.Between(0, Math.Max(0, span)))), null));
            }

            var paidCount = 0;
            foreach (var plan in plans.OrderBy(p => p.At))
            {
                var (learner, built, at, done) = (plan.Learner, plan.Course, plan.At, plan.Done);
                var course = built.Course;
                var enrollment = new Enrollment { UserId = learner.User.Id, CourseId = course.Id, CreatedAt = at };
                enrollments.Add(enrollment);
                var refunded = false;
                if (built.Spec.IsFree)
                {
                    enrollment.Source = EnrollmentSource.Free;
                }
                else if (course.Id == coupons["SCHOLAR100"].CourseId && coupons["SCHOLAR100"].Uses < 5 && plan.Done is null && kit.Chance(0.3))
                {
                    enrollment.Source = EnrollmentSource.Coupon; // a 100% scholarship code: enrolled with no order
                    coupons["SCHOLAR100"].Uses++;
                }
                else
                {
                    paidCount++;
                    CourseCoupon? coupon = null;
                    if (plan.Done is null && kit.Chance(0.16))
                    {
                        if (course.Id == coupons["PYTHON5K"].CourseId && kit.Chance(0.6)) coupon = coupons["PYTHON5K"];
                        else if (at <= easterEnd) coupon = coupons["EASTER30"];
                        else coupon = coupons["LAUNCH20"];
                    }
                    var discount = coupon is null ? 0 : CourseRules.ApplyCoupon(coupon, course.Id, course.PriceMinor, at).DiscountMinor;
                    var channel = built.Spec.Market == MarketplaceStatus.Approved && kit.Chance(0.55) ? SaleChannel.Marketplace : SaleChannel.Academy;
                    if (paidCount % 15 == 4)
                        orders.Add(Order(learner, course, channel, null, 0, at.AddMinutes(-kit.Between(20, 600)), OrderState.Failed));
                    var order = Order(learner, course, channel, coupon, discount, at.AddMinutes(-3), OrderState.Paid);
                    order.PaidAt = at.AddMinutes(-1);
                    orders.Add(order);
                    if (coupon is not null) coupon.Uses++;
                    enrollment.Source = coupon is null ? EnrollmentSource.Purchase : EnrollmentSource.Coupon;
                    enrollment.OrderId = order.Id;
                    var (pct, fee, net) = CourseRules.Split(order.TotalMinor, channel, feePercent);
                    var earning = new Earning
                    {
                        Source = EarningSource.CourseOrder, SourceId = order.Id, Description = course.Title, UserId = learner.User.Id, Channel = channel,
                        CourseId = course.Id, GrossMinor = order.TotalMinor, FeePercent = pct, FeeMinor = fee, NetMinor = net,
                        AvailableAt = order.PaidAt.Value.Add(CourseRules.RefundWindow), CreatedAt = order.PaidAt.Value,
                    };
                    earnings.Add(earning);
                    // A few learners asked for their money back within the window: the order is refunded, access revoked, the earning reversed.
                    var refundAt = order.PaidAt.Value.AddDays(kit.Between(1, 3)).AddHours(kit.Between(1, 8));
                    if (paidCount % 50 == 17 && plan.Done is null && refundAt < Now)
                    {
                        refunded = true;
                        order.Status = OrderState.Refunded;
                        order.RefundedAt = refundAt;
                        order.RefundAttempts = 1;
                        order.UpdatedAt = refundAt;
                        earning.Reversed = true;
                        earning.UpdatedAt = refundAt;
                        enrollment.Revoked = true;
                    }
                }
                Learn(enrollment, learner, built, refunded ? Math.Min(1, built.Lessons.Count) : done);
            }

            report.Count("enrolments", enrollments.Count);
            report.Count("course orders", orders.Count);
            report.Count("certificates", certificates.Count);
            report.Count("quiz attempts", attempts.Count);
            report.Count("reviews", reviews.Count);
            report.Count("questions", questions.Count);
            report.Count("coupons", coupons.Count);
            await Task.CompletedTask;
        }

        private Built WeightedPick(List<Built> live)
        {
            var total = live.Sum(c => c.Spec.Weight);
            var x = Rng.NextDouble() * total;
            foreach (var c in live)
            {
                x -= c.Spec.Weight;
                if (x <= 0) return c;
            }
            return live[^1];
        }

        private CourseOrder Order(Learner learner, Course course, SaleChannel channel, CourseCoupon? coupon, long discount, DateTimeOffset at, OrderState status)
        {
            var order = new CourseOrder
            {
                UserId = learner.User.Id, CourseId = course.Id, PriceMinor = course.PriceMinor, DiscountMinor = discount, TotalMinor = course.PriceMinor - discount,
                Currency = "NGN", CouponCode = discount > 0 ? coupon!.Code : null, Channel = channel, Status = status, Reference = "", Provider = "paystack",
                CreatedAt = at, UpdatedAt = at.AddMinutes(2),
            };
            order.Reference = $"crs_{order.Id:N}";
            return order;
        }

        /// <summary>Lessons done in order (a quiz only by passing an attempt), with the attempts, a certificate when finished, notes, Q&amp;A and a review.</summary>
        private void Learn(Enrollment enrollment, Learner learner, Built built, int? fixedDone)
        {
            var lessons = built.Lessons;
            var n = lessons.Count;
            var at = enrollment.CreatedAt;
            int done;
            if (fixedDone is { } f) done = f;
            else
            {
                var r = Rng.NextDouble();
                done = r < 0.15 ? 0 : r < 0.37 ? n : kit.Between(1, n - 1);
            }
            if (enrollment.Revoked) done = Math.Min(done, 1);
            // Fresh enrolments haven't had time to finish.
            if ((Now - at).TotalDays < 2 && fixedDone is null) done = Math.Min(done, 2);

            var span = (Now - at).TotalMinutes * 0.92;
            var marks = Enumerable.Range(0, done).Select(_ => Rng.NextDouble()).Order().ToList();
            var last = at;
            for (var i = 0; i < done; i++)
            {
                var lesson = lessons[i];
                var when = at.AddMinutes(Math.Max(5 * (i + 1), span * marks[i]));
                if (when <= last) when = last.AddMinutes(4);
                when = Clamp(when);
                if (lesson.Type == LessonType.Quiz)
                {
                    if (kit.Chance(0.3)) Attempt(lesson, learner, when.AddMinutes(-40), passed: false);
                    Attempt(lesson, learner, when.AddMinutes(-9), passed: true);
                }
                progress.Add(new LessonProgress
                {
                    EnrollmentId = enrollment.Id, LessonId = lesson.Id, PositionSec = lesson.Type == LessonType.Quiz ? 0 : lesson.DurationSec,
                    CompletedAt = when, CreatedAt = when.AddMinutes(-Math.Max(1, lesson.DurationSec / 60)), UpdatedAt = when,
                });
                last = when;
            }
            if (done < n && done > 0 && !enrollment.Revoked)
            {
                var next = lessons[done];
                var when = Clamp(last.AddHours(kit.Between(1, 30)));
                if (next.Type == LessonType.Quiz && kit.Chance(0.45)) Attempt(next, learner, when, passed: false);
                else if (next.Type != LessonType.Quiz && kit.Chance(0.5))
                    progress.Add(new LessonProgress { EnrollmentId = enrollment.Id, LessonId = next.Id, PositionSec = kit.Between(30, Math.Max(31, next.DurationSec - 60)), CreatedAt = when, UpdatedAt = when });
                enrollment.LastLessonId = next.Id;
                last = when > last ? when : last;
            }
            else if (done > 0) enrollment.LastLessonId = lessons[done - 1].Id;

            enrollment.ProgressPercent = CourseRules.ProgressPercent(done, n);
            if (done == n && n > 0)
            {
                enrollment.CompletedAt = last;
                certificates.Add(new Certificate
                {
                    EnrollmentId = enrollment.Id, CourseId = built.Course.Id, UserId = learner.User.Id, Code = CertificateCode(),
                    StudentName = learner.User.FullName, CourseTitle = built.Course.Title, IssuedAt = last, CreatedAt = last,
                });
            }
            enrollment.UpdatedAt = last > enrollment.CreatedAt ? last : null;
            if (enrollment.Revoked) return;

            // Notes, questions and a review from some learners.
            if (done >= 2 && kit.Chance(0.2))
            {
                var lesson = lessons[kit.Between(0, done - 1)];
                if (lesson.Type != LessonType.Quiz)
                    notes.Add(new LessonNote { LessonId = lesson.Id, UserId = learner.User.Id, Body = kit.Pick(NoteBodies), CreatedAt = Clamp(at.AddHours(kit.Between(1, 48))) });
            }
            if (done >= 1 && kit.Chance(0.13))
            {
                var lesson = lessons[kit.Between(0, Math.Min(done, n - 1))];
                var asked = Clamp(at.AddHours(kit.Between(2, 72)));
                var question = new LessonQuestion { CourseId = built.Course.Id, LessonId = lesson.Id, UserId = learner.User.Id, Body = kit.Pick(QuestionBodies), CreatedAt = asked };
                if (kit.Chance(0.7) && asked.AddHours(2) < Now)
                {
                    var answered = Clamp(asked.AddHours(kit.Between(1, 20)));
                    question.Answers.Add(new LessonAnswer { QuestionId = question.Id, UserId = tutor.Id, IsTutor = true, Body = kit.Pick(TutorAnswers), CreatedAt = answered });
                    if (kit.Chance(0.35))
                        question.Answers.Add(new LessonAnswer { QuestionId = question.Id, UserId = learner.User.Id, Body = "Thank you, that worked!", CreatedAt = Clamp(answered.AddHours(kit.Between(1, 6))) });
                }
                questions.Add(question);
            }
            if (enrollment.ProgressPercent >= 30 && kit.Chance(0.5))
            {
                var roll = Rng.NextDouble();
                var rating = roll < 0.47 ? 5 : roll < 0.82 ? 4 : roll < 0.94 ? 3 : roll < 0.98 ? 2 : 1;
                reviews.Add(new CourseReview
                {
                    CourseId = built.Course.Id, UserId = learner.User.Id, Rating = rating, Comment = kit.Pick(ReviewComments), CreatedAt = Clamp(last.AddHours(kit.Between(1, 24))),
                });
            }
        }

        private void Attempt(Lesson lesson, Learner learner, DateTimeOffset started, bool passed)
        {
            var quiz = lesson.Quiz!;
            started = Clamp(started);
            var wrong = passed ? (kit.Chance(0.55) ? 0 : 1) : kit.Between(2, 3);
            var wrongIds = quiz.Questions.OrderBy(_ => Rng.Next()).Take(wrong).Select(q => q.Id).ToHashSet();
            var given = quiz.Questions.ToDictionary(q => q.Id, q =>
            {
                var right = !wrongIds.Contains(q.Id);
                return q.Type == QuestionType.ShortAnswer
                    ? new QuizAnswer { QuestionId = q.Id, Text = right ? q.AcceptedAnswers[0] : "not sure" }
                    : new QuizAnswer { QuestionId = q.Id, OptionIds = [(right ? q.Options.First(o => o.IsCorrect) : kit.Pick(q.Options.Where(o => !o.IsCorrect).ToList())).Id] };
            });
            var grade = CourseRules.Grade(quiz, given);
            var submitted = Clamp(started.AddMinutes(kit.Between(3, 9)));
            attempts.Add(new QuizAttempt
            {
                LessonId = lesson.Id, CourseId = lesson.CourseId, UserId = learner.User.Id, StartedAt = started,
                EndsAt = quiz.TimeLimitMinutes is { } m ? started.AddMinutes(m) : null, SubmittedAt = submitted, ScorePercent = grade.ScorePercent, Passed = grade.Passed,
                QuestionOrder = quiz.Questions.Select(q => q.Id).ToList(),
                Answers = quiz.Questions.Select(q => new QuizAnswer
                {
                    QuestionId = q.Id, OptionIds = given[q.Id].OptionIds, Text = given[q.Id].Text, Correct = grade.Questions.First(g => g.QuestionId == q.Id).Correct,
                }).ToList(),
                CreatedAt = started, UpdatedAt = submitted,
            });
        }

        // ---------- Payouts ----------

        /// <summary>
        /// Two payouts paid by hand (bank transfer references), one rejected, and one waiting for Finance. Each is no more than the money
        /// available when it was asked for. Records only: a demo business's payouts are never sent.
        /// </summary>
        private Task PayoutsAsync(CancellationToken ct)
        {
            long Matured(DateTimeOffset at) => earnings.Where(e => !e.Reversed && e.AvailableAt <= at).Sum(e => e.NetMinor);
            static long Round(double minor) => (long)(minor / 100_000) * 100_000; // whole ₦1,000s
            var held = 0L;
            void Add(int daysAgo, double share, PayoutStatus status, string? note = null)
            {
                var at = Clamp(DemoKit.At(kit.Today.AddDays(-daysAgo), 10, kit.Between(0, 50)));
                var amount = Round((Matured(at) - held) * share);
                if (amount < Saas.Application.Payouts.LedgerRules.MinimumPayoutMinor) return;
                var a = academy.PayoutAccount!;
                var payout = new Payout
                {
                    AmountMinor = amount, Status = status, RequestedBy = kit.Owner.Id, Note = note, CreatedAt = at,
                    Account = new PayoutAccount { BankName = a.BankName, AccountNumber = a.AccountNumber, AccountName = a.AccountName, BankCode = a.BankCode, VerifiedAt = a.VerifiedAt },
                };
                if (status == PayoutStatus.Paid)
                {
                    payout.PaidAt = Clamp(at.AddDays(kit.Between(1, 2)).AddHours(3));
                    payout.Reference = $"GTB/TRF/{payout.PaidAt.Value.ToOffset(DemoKit.Lagos):yyyyMMdd}/{kit.Between(100000, 999999)}";
                    payout.UpdatedAt = payout.PaidAt;
                }
                if (status == PayoutStatus.Rejected) payout.UpdatedAt = Clamp(at.AddDays(1));
                if (status is PayoutStatus.Paid or PayoutStatus.Requested) held += amount;
                payouts.Add(payout);
            }
            Add(34, 0.85, PayoutStatus.Paid);
            Add(21, 0.5, PayoutStatus.Rejected, "The account name on this request didn't match our records. Please check your payout account and request again.");
            Add(13, 0.9, PayoutStatus.Paid);
            Add(1, 0.75, PayoutStatus.Requested);
            report.Count("payouts", payouts.Count);
            return Task.CompletedTask;
        }

        // ---------- Insert ----------

        private async Task SaveAsync(CancellationToken ct) => await InAcademyAsync(async (sp, db) =>
        {
            // Counters as the application keeps them: learners (a refund takes one off), ratings.
            foreach (var b in courses)
            {
                b.Course.StudentsCount = enrollments.Count(e => e.CourseId == b.Course.Id && !e.Revoked);
                var rs = reviews.Where(r => r.CourseId == b.Course.Id).ToList();
                b.Course.RatingCount = rs.Count;
                b.Course.RatingAverage = rs.Count == 0 ? 0 : rs.Average(r => r.Rating);
            }
            db.Courses.AddRange(courses.Select(c => c.Course));
            db.LessonResources.AddRange(resources);
            db.CourseCoupons.AddRange(coupons.Values);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await DemoKit.BulkInsertAsync(db, enrollments, ct);
            await DemoKit.BulkInsertAsync(db, orders, ct);
            await DemoKit.BulkInsertAsync(db, earnings, ct);
            await DemoKit.BulkInsertAsync(db, progress, ct);
            await DemoKit.BulkInsertAsync(db, attempts, ct);
            await DemoKit.BulkInsertAsync(db, certificates, ct);
            await DemoKit.BulkInsertAsync(db, notes, ct);
            await DemoKit.BulkInsertAsync(db, questions, ct);
            await DemoKit.BulkInsertAsync(db, reviews, ct);
            await DemoKit.BulkInsertAsync(db, payouts, ct);
            report.Count("lesson progress", progress.Count);
            report.Count("earnings", earnings.Count);
        });
    }
}
