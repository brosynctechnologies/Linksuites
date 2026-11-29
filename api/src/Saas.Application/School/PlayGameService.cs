using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.School;

namespace Saas.Application.School;

/// <param name="ClassSubjectId">Spelling bee and matching: words from this class subject's list when it is a subject of the pupil's class.</param>
public sealed record StartPlayRoundRequest(PlayGame Game, Guid? ClassSubjectId = null);
public sealed record TimesQuestionDto(int A, int B);
/// <summary>
/// A dealt round. Spelling bee: <see cref="Words"/> to spell (the page says each word aloud). Times tables: <see cref="Questions"/> within
/// <see cref="Seconds"/>. Matching: <see cref="Cards"/>, each word twice, to pair up.
/// </summary>
public sealed record PlayRoundDto(
    Guid Id, PlayGame Game, IReadOnlyList<string> Words, IReadOnlyList<TimesQuestionDto> Questions, IReadOnlyList<string> Cards, int Seconds, int MaxScore);
/// <param name="Answers">Spelling bee and times tables: one answer per word or question, in order.</param>
/// <param name="Pairs">Matching: every pair of cards turned over, in order (two card positions each).</param>
public sealed record FinishPlayRoundRequest(IReadOnlyList<string?>? Answers, IReadOnlyList<IReadOnlyList<int>>? Pairs);
/// <param name="Late">Times tables: finished after the time allowed (plus a short grace), so the round scores 0.</param>
public sealed record PlayResultDto(Guid RoundId, PlayGame Game, int Score, int MaxScore, IReadOnlyList<bool> Correct, bool Late, int Best, bool HighScoresEnabled);
public sealed record HighScoreDto(int Rank, string FirstName, int Score);
/// <param name="MyBest">The pupil's own best since the last reset (null for staff, or before a finished round).</param>
public sealed record HighScoresDto(PlayGame Game, bool Enabled, IReadOnlyList<HighScoreDto> Entries, int? MyBest = null);
public sealed record ClassPlayScoresDto(Guid ClassId, string ClassName, bool Enabled, DateTimeOffset? ResetAt, IReadOnlyList<HighScoresDto> Games);

/// <summary>
/// Wave 4 Play games: a spelling bee and a matching game from the Play word lists, and a times-tables race. The server deals each round
/// and scores it when it is finished, so a high score is the server's count. Class high scores (best per pupil since the class teacher's
/// last reset, first names only) show only when the school has opted in. Nothing here writes a score sheet or a report card.
/// </summary>
public sealed class PlayGameService(IAppDbContext db, ITenantContext tenant, SchoolAccess access, PlayService play, ClassDeviceService devices, TimeProvider clock)
{
    public const int SpellingWords = 10;
    public const int MatchingPairs = 6;
    public const int TimesQuestions = 20;
    public const int TimesSeconds = 60;
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RoundLifetime = TimeSpan.FromMinutes(30);
    public const int PairPoints = 10;
    public const int MissPenalty = 2;
    public const int MaxPairTurns = 500;
    public const int TopEntries = 10;
    public const string Finished = "This round is already finished.";
    public const string Ended = "This round has ended. Start a new one.";

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    // ---------- Student portal and class device ----------

    public async Task<PlayRoundDto> StudentStartAsync(StartPlayRoundRequest r, CancellationToken ct) => await StartAsync(await play.OpenAsync(ct), r, ct);
    public async Task<PlayResultDto> StudentFinishAsync(Guid id, FinishPlayRoundRequest r, CancellationToken ct) => await FinishAsync(await play.OpenAsync(ct), id, r, ct);
    public async Task<HighScoresDto> StudentHighScoresAsync(PlayGame? game, CancellationToken ct) => await HighScoresAsync(await play.OpenAsync(ct), game, ct);

    public async Task<PlayRoundDto> DeviceStartAsync(string? device, string? pupil, StartPlayRoundRequest r, CancellationToken ct) =>
        await StartAsync(await DevicePlaceAsync(device, pupil, ct), r, ct);
    public async Task<PlayResultDto> DeviceFinishAsync(string? device, string? pupil, Guid id, FinishPlayRoundRequest r, CancellationToken ct) =>
        await FinishAsync(await DevicePlaceAsync(device, pupil, ct), id, r, ct);
    public async Task<HighScoresDto> DeviceHighScoresAsync(string? device, string? pupil, PlayGame? game, CancellationToken ct) =>
        await HighScoresAsync(await DevicePlaceAsync(device, pupil, ct), game, ct);

    private async Task<PlayPlace> DevicePlaceAsync(string? device, string? pupil, CancellationToken ct)
    {
        var signedIn = await devices.RequirePupilAsync(device, pupil, ct);
        await play.EnsureOnAsync(ct);
        return signedIn.Place;
    }

    /// <summary>Deals a round for the pupil and keeps what it takes to score it.</summary>
    private async Task<PlayRoundDto> StartAsync(PlayPlace place, StartPlayRoundRequest r, CancellationToken ct)
    {
        if (!Enum.IsDefined(r.Game)) throw BadRequestException.Field("game", "Choose a game.");
        var random = Random.Shared;
        List<string> items;
        int maxScore;
        switch (r.Game)
        {
            case PlayGame.SpellingBee:
                items = Shuffled(await play.WordsForAsync(place, r.ClassSubjectId, ct), random).Take(SpellingWords).ToList();
                maxScore = items.Count;
                break;
            case PlayGame.Matching:
                var words = Shuffled(await play.WordsForAsync(place, r.ClassSubjectId, ct), random).Take(MatchingPairs).ToList();
                items = Shuffled([.. words, .. words], random);
                maxScore = words.Count * PairPoints;
                break;
            default:
                var (low, high, lowB) = place.Stage switch
                {
                    Stage.Creche or Stage.Nursery => (1, 5, 1),
                    Stage.Primary => (2, 12, 1),
                    _ => (2, 12, 2),
                };
                items = Enumerable.Range(0, TimesQuestions).Select(_ => $"{random.Next(low, high + 1)}x{random.Next(lowB, high + 1)}").ToList();
                maxScore = items.Count;
                break;
        }
        var round = new PlayRound
        {
            TenantId = TenantId, StudentId = place.StudentId, ClassId = place.ClassId, Game = r.Game, Items = items,
            StartedAt = clock.GetUtcNow(), MaxScore = maxScore,
        };
        db.PlayRounds.Add(round);
        await db.SaveChangesAsync(ct);
        return ToDto(round);
    }

    /// <summary>Scores a round once, from what the server dealt. Only the pupil who started it can finish it, within 30 minutes.</summary>
    private async Task<PlayResultDto> FinishAsync(PlayPlace place, Guid id, FinishPlayRoundRequest r, CancellationToken ct)
    {
        var round = await db.PlayRounds.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.StudentId == place.StudentId, ct) ?? throw new NotFoundException("This round");
        if (round.FinishedAt is not null) throw new ConflictException(Finished, "round_finished");
        var now = clock.GetUtcNow();
        if (now - round.StartedAt > RoundLifetime) throw new ConflictException(Ended, "round_ended");

        var late = false;
        List<bool> correct;
        int score;
        switch (round.Game)
        {
            case PlayGame.SpellingBee:
                correct = round.Items.Select((word, i) => string.Equals(Answer(r.Answers, i).ToUpperInvariant(), word, StringComparison.Ordinal)).ToList();
                score = correct.Count(c => c);
                break;
            case PlayGame.TimesTables:
                correct = round.Items.Select((sum, i) =>
                {
                    var parts = sum.Split('x');
                    return int.TryParse(Answer(r.Answers, i), out var given) && given == int.Parse(parts[0]) * int.Parse(parts[1]);
                }).ToList();
                late = now - round.StartedAt > TimeSpan.FromSeconds(TimesSeconds) + Grace;
                score = late ? 0 : correct.Count(c => c);
                break;
            default:
                (score, correct) = ScoreMatching(round.Items, r.Pairs);
                break;
        }
        // Conditional on the round still being open, so of two finishes at the same moment only one scores it.
        if (await db.PlayRounds.Where(x => x.Id == round.Id && x.FinishedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FinishedAt, (DateTimeOffset?)now).SetProperty(x => x.Score, (int?)score), ct) == 0)
            throw new ConflictException(Finished, "round_finished");

        var best = await BestQuery(place.ClassId, round.Game, await ResetAtAsync(place.ClassId, ct))
            .Where(x => x.StudentId == place.StudentId).MaxAsync(x => x.Score, ct) ?? 0;
        return new PlayResultDto(round.Id, round.Game, score, round.MaxScore, correct, late, best, await HighScoresOnAsync(ct));
    }

    /// <summary>The class's top ten for a game since the last reset, best per pupil, first names only. Empty while the school has not opted in.</summary>
    private async Task<HighScoresDto> HighScoresAsync(PlayPlace place, PlayGame? chosen, CancellationToken ct)
    {
        if (chosen is not { } game || !Enum.IsDefined(game)) throw BadRequestException.Field("game", "Choose a game.");
        if (!await HighScoresOnAsync(ct)) return new HighScoresDto(game, false, []);
        var resetAt = await ResetAtAsync(place.ClassId, ct);
        var mine = await BestQuery(place.ClassId, game, resetAt).Where(x => x.StudentId == place.StudentId).MaxAsync(x => x.Score, ct);
        return new HighScoresDto(game, true, await TopAsync(place.ClassId, game, resetAt, ct), mine);
    }

    /// <summary>
    /// Matching: replays every pair turned over. A pair of two different, unmatched cards with the same word is matched; any other pair is a
    /// miss. Score: 10 a matched pair, less 2 a miss, never below 0. <c>correct[i]</c> is whether card i ended up matched.
    /// </summary>
    private static (int Score, List<bool> Matched) ScoreMatching(IReadOnlyList<string> cards, IReadOnlyList<IReadOnlyList<int>>? pairs)
    {
        var turns = pairs ?? [];
        if (turns.Count > MaxPairTurns) throw BadRequestException.Field("pairs", $"Send {MaxPairTurns} turns or fewer.");
        var matched = new bool[cards.Count];
        int found = 0, misses = 0;
        foreach (var turn in turns)
        {
            if (turn is not { Count: 2 } || turn[0] == turn[1] || turn.Any(i => i < 0 || i >= cards.Count) || matched[turn[0]] || matched[turn[1]]
                || cards[turn[0]] != cards[turn[1]])
            {
                misses++;
                continue;
            }
            matched[turn[0]] = matched[turn[1]] = true;
            found++;
        }
        return (Math.Max(0, found * PairPoints - misses * MissPenalty), matched.ToList());
    }

    // ---------- Staff ----------

    /// <summary>The class's high scores for every game, for its class teacher or leadership (shown whether or not pupils see them).</summary>
    public async Task<ClassPlayScoresDto> ClassScoresAsync(Guid classId, CancellationToken ct)
    {
        var cls = await OpenClassAsync(classId, ct);
        var games = new List<HighScoresDto>();
        foreach (var game in Enum.GetValues<PlayGame>())
            games.Add(new HighScoresDto(game, true, await TopAsync(cls.Id, game, cls.PlayScoresResetAt, ct)));
        return new ClassPlayScoresDto(cls.Id, cls.Name, await HighScoresOnAsync(ct), cls.PlayScoresResetAt, games);
    }

    /// <summary>Starts the class's high scores afresh: rounds before now no longer count. The rounds themselves are kept.</summary>
    public async Task<ClassPlayScoresDto> ResetAsync(Guid classId, CancellationToken ct)
    {
        var cls = await OpenClassAsync(classId, ct);
        var row = await db.SchoolClasses.FirstAsync(c => c.Id == cls.Id, ct);
        row.PlayScoresResetAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await ClassScoresAsync(classId, ct);
    }

    private async Task<SchoolClass> OpenClassAsync(Guid classId, CancellationToken ct)
    {
        play.RefuseBursar();
        var cls = await db.SchoolClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == classId, ct) ?? throw new NotFoundException("This class");
        if (access.IsLeadership) return cls;
        if (await access.StaffIdAsync(ct) is not { } staffId || cls.ClassTeacherStaffId != staffId) throw new NotFoundException("This class");
        return cls;
    }

    // ---------- Shared ----------

    private IQueryable<PlayRound> BestQuery(Guid classId, PlayGame game, DateTimeOffset? resetAt) =>
        db.PlayRounds.AsNoTracking().Where(x => x.ClassId == classId && x.Game == game && x.FinishedAt != null && x.Score != null
            && (resetAt == null || x.FinishedAt >= resetAt));

    private async Task<IReadOnlyList<HighScoreDto>> TopAsync(Guid classId, PlayGame game, DateTimeOffset? resetAt, CancellationToken ct)
    {
        // Best per pupil (the earliest round wins a tie), pupils still active in the class.
        var rows = await (from x in BestQuery(classId, game, resetAt).Where(x => x.Score > 0)
                          join s in db.Students.AsNoTracking() on x.StudentId equals s.Id
                          where s.Status == StudentStatus.Active
                              && db.Enrolments.Any(e => e.StudentId == s.Id && e.ClassId == classId)
                          select new { x.StudentId, s.FirstName, Score = x.Score!.Value, x.FinishedAt }).ToListAsync(ct);
        return rows.GroupBy(x => x.StudentId)
            .Select(g => g.OrderByDescending(x => x.Score).ThenBy(x => x.FinishedAt).First())
            .OrderByDescending(x => x.Score).ThenBy(x => x.FinishedAt).Take(TopEntries)
            .Select((x, i) => new HighScoreDto(i + 1, x.FirstName, x.Score)).ToList();
    }

    private Task<DateTimeOffset?> ResetAtAsync(Guid classId, CancellationToken ct) =>
        db.SchoolClasses.AsNoTracking().Where(c => c.Id == classId).Select(c => c.PlayScoresResetAt).FirstOrDefaultAsync(ct);

    private Task<bool> HighScoresOnAsync(CancellationToken ct) => db.SchoolProfiles.AsNoTracking().Select(p => p.PlayHighScoresEnabled).FirstAsync(ct);

    private static string Answer(IReadOnlyList<string?>? answers, int i) =>
        answers is not null && i < answers.Count && answers[i] is { } a ? a.Trim()[..Math.Min(a.Trim().Length, 40)] : "";

    private static List<T> Shuffled<T>(IEnumerable<T> source, Random random)
    {
        var list = source.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    private static PlayRoundDto ToDto(PlayRound round) => round.Game switch
    {
        PlayGame.SpellingBee => new PlayRoundDto(round.Id, round.Game, round.Items, [], [], 0, round.MaxScore),
        PlayGame.Matching => new PlayRoundDto(round.Id, round.Game, [], [], round.Items, 0, round.MaxScore),
        _ => new PlayRoundDto(round.Id, round.Game, [], round.Items.Select(s => s.Split('x')).Select(p => new TimesQuestionDto(int.Parse(p[0]), int.Parse(p[1]))).ToList(),
            [], TimesSeconds, round.MaxScore),
    };
}
