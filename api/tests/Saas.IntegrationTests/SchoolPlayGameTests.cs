using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4b item 10): the spelling bee, times-tables race and matching game, dealt and scored by the server, and class high scores
/// (opt-in by the school, first names only, per class, reset by the class teacher). Students and pupils on a class device both play.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolPlayGameTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == r.StatusCode, $"expected {(int)expected}, got {(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private sealed record Setup(SchoolKit.School School, Guid ClassId, HttpClient Teacher, HttpClient OtherTeacher, HttpClient Bursar);

    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync(name);
        var classId = await kit.ClassAsync(school);
        var (teacher, teacherUserId) = await kit.StaffAsync(school, MemberRole.Staff, "Class teacher");
        var (other, _) = await kit.StaffAsync(school, MemberRole.Staff, "Other teacher");
        var (bursar, _) = await kit.StaffAsync(school, MemberRole.Accountant, "Bursar");
        var staffId = await api.WithDbAsync(db => db.StaffProfiles.IgnoreQueryFilters().Where(p => p.UserId == teacherUserId && p.TenantId == school.TenantId).Select(p => p.Id).FirstAsync(Ct));
        (await school.Owner.PutAsJsonAsync($"/api/school/classes/{classId}/class-teacher", new { staffId }, Ct)).EnsureSuccessStatusCode();
        return new Setup(school, classId, teacher, other, bursar);
    }

    private async Task<HttpClient> StudentAsync(Setup s, string firstName, Guid? classId = null) =>
        await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, classId ?? s.ClassId, firstName, "Surnameson"));

    private static Task<HttpResponseMessage> StartAsync(HttpClient c, string game) => c.PostAsJsonAsync("/api/student/play/rounds", new { game }, Ct);

    private static Task<HttpResponseMessage> FinishAsync(HttpClient c, Guid id, object body) => c.PostAsJsonAsync($"/api/student/play/rounds/{id}/finish", body, Ct);

    /// <summary>The right answers for a times-tables round.</summary>
    private static string[] Products(JsonElement round) =>
        round.GetProperty("questions").EnumerateArray().Select(q => (q.GetProperty("a").GetInt32() * q.GetProperty("b").GetInt32()).ToString()).ToArray();

    /// <summary>Every matching pair of a matching round, as card positions.</summary>
    private static int[][] Pairs(JsonElement round) =>
        round.GetProperty("cards").EnumerateArray().Select((c, i) => (Word: c.GetString()!, Index: i))
            .GroupBy(x => x.Word).Select(g => g.Select(x => x.Index).ToArray()).ToArray();

    [Fact]
    public async Task The_spelling_bee_is_dealt_from_the_word_lists_and_scored_once_by_the_server()
    {
        var s = await SetupAsync("Spelling Bee School");
        await Json(await s.Teacher.PostAsJsonAsync("/api/school/play/words", new { name = "Week one", words = new[] { "CAT", "DOG", "SUN", "HAT" } }, Ct));
        var ada = await StudentAsync(s, "Ada");
        var round = await Json(await StartAsync(ada, "SpellingBee"));
        var words = round.GetProperty("words").EnumerateArray().Select(w => w.GetString()!).ToList();
        Assert.Equal(new[] { "CAT", "DOG", "HAT", "SUN" }, words.Order());
        Assert.Equal(4, round.GetProperty("maxScore").GetInt32());
        var id = round.GetProperty("id").GetGuid();

        // Case and spaces don't matter; the last one is wrong.
        var answers = words.Select((w, i) => i == 3 ? "XYZ" : $" {w.ToLowerInvariant()} ").ToArray();
        var result = await Json(await FinishAsync(ada, id, new { answers }));
        Assert.Equal(3, result.GetProperty("score").GetInt32());
        Assert.Equal(new[] { true, true, true, false }, result.GetProperty("correct").EnumerateArray().Select(c => c.GetBoolean()));
        Assert.Equal(3, result.GetProperty("best").GetInt32());
        Assert.False(result.GetProperty("highScoresEnabled").GetBoolean());

        Assert.Equal("round_finished", (await ProblemAsync(await FinishAsync(ada, id, new { answers }), HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var bola = await StudentAsync(s, "Bola");
        await ProblemAsync(await FinishAsync(bola, id, new { answers }), HttpStatusCode.NotFound);

        // A round left for more than 30 minutes has ended.
        var stale = (await Json(await StartAsync(ada, "SpellingBee"))).GetProperty("id").GetGuid();
        await api.WithDbAsync(db => db.PlayRounds.IgnoreQueryFilters().Where(r => r.Id == stale).ExecuteUpdateAsync(x => x.SetProperty(r => r.StartedAt, DateTimeOffset.UtcNow.AddMinutes(-31)), Ct));
        Assert.Equal("round_ended", (await ProblemAsync(await FinishAsync(ada, stale, new { answers }), HttpStatusCode.Conflict)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Concurrent_finishes_of_one_round_score_it_once()
    {
        var s = await SetupAsync("Finish Race School");
        await Json(await s.Teacher.PostAsJsonAsync("/api/school/play/words", new { name = "Week one", words = new[] { "CAT", "DOG", "SUN", "HAT" } }, Ct));
        var ada = await StudentAsync(s, "Ada");
        for (var round = 0; round < 3; round++)
        {
            var dealt = await Json(await StartAsync(ada, "SpellingBee"));
            var id = dealt.GetProperty("id").GetGuid();
            var words = dealt.GetProperty("words").EnumerateArray().Select(w => w.GetString()!).ToArray();
            // Different answers each time: 0 to 4 right.
            var finishes = Enumerable.Range(0, 8).Select(k => FinishAsync(ada, id, new { answers = words.Select((w, i) => i < k % 5 ? w : "XYZ").ToArray() })).ToList();
            await Task.WhenAll(finishes);
            var won = finishes.Where(f => f.Result.IsSuccessStatusCode).ToList();
            var single = Assert.Single(won);
            Assert.All(finishes.Except(won), f => Assert.Equal(HttpStatusCode.Conflict, f.Result.StatusCode));
            var score = (await Json(single.Result)).GetProperty("score").GetInt32();
            Assert.Equal(score, await api.WithDbAsync(db => db.PlayRounds.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.Score).SingleAsync(Ct)));
        }
    }

    [Fact]
    public async Task The_times_tables_race_counts_right_answers_inside_the_minute()
    {
        var s = await SetupAsync("Times Race School");
        var ada = await StudentAsync(s, "Ada");
        var round = await Json(await StartAsync(ada, "TimesTables"));
        Assert.Equal(20, round.GetProperty("questions").GetArrayLength());
        Assert.Equal(60, round.GetProperty("seconds").GetInt32());
        Assert.All(round.GetProperty("questions").EnumerateArray(), q => Assert.InRange(q.GetProperty("a").GetInt32(), 2, 12)); // JSS
        var answers = Products(round);
        answers[0] = "-1";
        var result = await Json(await FinishAsync(ada, round.GetProperty("id").GetGuid(), new { answers }));
        Assert.Equal(19, result.GetProperty("score").GetInt32());
        Assert.False(result.GetProperty("late").GetBoolean());

        // Finished well after the minute: no score.
        var late = await Json(await StartAsync(ada, "TimesTables"));
        var lateId = late.GetProperty("id").GetGuid();
        await api.WithDbAsync(db => db.PlayRounds.IgnoreQueryFilters().Where(r => r.Id == lateId).ExecuteUpdateAsync(x => x.SetProperty(r => r.StartedAt, DateTimeOffset.UtcNow.AddSeconds(-90)), Ct));
        var lateResult = await Json(await FinishAsync(ada, lateId, new { answers = Products(late) }));
        Assert.True(lateResult.GetProperty("late").GetBoolean());
        Assert.Equal(0, lateResult.GetProperty("score").GetInt32());
        Assert.Equal(19, lateResult.GetProperty("best").GetInt32());
    }

    [Fact]
    public async Task The_matching_game_replays_the_turns_and_takes_two_off_a_miss()
    {
        var s = await SetupAsync("Matching School");
        var ada = await StudentAsync(s, "Ada");
        var round = await Json(await StartAsync(ada, "Matching"));
        var cards = round.GetProperty("cards").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Equal(12, cards.Count);
        Assert.All(cards.GroupBy(c => c), g => Assert.Equal(2, g.Count()));
        Assert.Equal(60, round.GetProperty("maxScore").GetInt32());
        var pairs = Pairs(round).ToList();
        var miss = new[] { pairs[0][0], pairs[1][0] };
        var turns = new List<int[]> { miss, pairs[0], pairs[0], new[] { 0, 0 }, new[] { 0, 99 } };
        turns.AddRange(pairs.Skip(1));
        var result = await Json(await FinishAsync(ada, round.GetProperty("id").GetGuid(), new { pairs = turns }));
        // 6 pairs × 10, less 4 misses (a mismatch, a pair already matched, the same card twice, a card that doesn't exist) × 2.
        Assert.Equal(52, result.GetProperty("score").GetInt32());
        Assert.All(result.GetProperty("correct").EnumerateArray(), c => Assert.True(c.GetBoolean()));
    }

    [Fact]
    public async Task Class_high_scores_are_opt_in_first_names_only_per_class_and_reset_by_the_class_teacher()
    {
        var s = await SetupAsync("High Score School");
        var ada = await StudentAsync(s, "Ada");
        var bola = await StudentAsync(s, "Bola");
        var otherClass = await kit.ClassAsync(s.School, "B");
        var chidi = await StudentAsync(s, "Chidi", otherClass);

        async Task PlayAsync(HttpClient c, int right)
        {
            var round = await Json(await StartAsync(c, "TimesTables"));
            var answers = Products(round).Select((a, i) => i < right ? a : "0").ToArray();
            await Json(await FinishAsync(c, round.GetProperty("id").GetGuid(), new { answers }));
        }
        await PlayAsync(ada, 12);
        await PlayAsync(ada, 15);
        await PlayAsync(bola, 18);
        await PlayAsync(chidi, 20);

        // Off until the school opts in.
        var off = await Json(await ada.GetAsync("/api/student/play/high-scores?game=TimesTables", Ct));
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Empty(off.GetProperty("entries").EnumerateArray());
        await ProblemAsync(await ada.GetAsync("/api/student/play/high-scores", Ct), HttpStatusCode.BadRequest);
        var settings = await Json(await s.School.Owner.PutAsJsonAsync("/api/school/settings/play", new { enabled = true, highScoresEnabled = true }, Ct));
        Assert.True(settings.GetProperty("highScoresEnabled").GetBoolean());
        Assert.True((await Json(await s.School.Owner.PutAsJsonAsync("/api/school/settings/play", new { enabled = true }, Ct))).GetProperty("highScoresEnabled").GetBoolean());

        var response = await ada.GetAsync("/api/student/play/high-scores?game=TimesTables", Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, raw);
        Assert.DoesNotContain("Surnameson", raw);
        Assert.DoesNotContain("Chidi", raw); // another class
        var board = JsonDocument.Parse(raw).RootElement;
        Assert.Equal(new (string?, int)[] { ("Bola", 18), ("Ada", 15) }, board.GetProperty("entries").EnumerateArray().Select(e => (e.GetProperty("firstName").GetString(), e.GetProperty("score").GetInt32())));
        Assert.Equal(new[] { 1, 2 }, board.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("rank").GetInt32()));
        Assert.Equal(15, board.GetProperty("myBest").GetInt32());
        Assert.Empty((await Json(await ada.GetAsync("/api/student/play/high-scores?game=Matching", Ct))).GetProperty("entries").EnumerateArray());

        // Staff: the class teacher and leadership; another teacher 404; the bursar 403.
        var path = $"/api/school/classes/{s.ClassId}/play-scores";
        await ProblemAsync(await s.OtherTeacher.GetAsync(path, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await s.OtherTeacher.PostAsync($"{path}/reset", null, Ct), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Bursar.PostAsync($"{path}/reset", null, Ct)).StatusCode);
        var staff = await Json(await s.Teacher.GetAsync(path, Ct));
        Assert.Equal(2, staff.GetProperty("games").EnumerateArray().Single(g => g.GetProperty("game").GetString() == "TimesTables").GetProperty("entries").GetArrayLength());

        var reset = await Json(await s.Teacher.PostAsync($"{path}/reset", null, Ct));
        Assert.NotEqual(JsonValueKind.Null, reset.GetProperty("resetAt").ValueKind);
        Assert.All(reset.GetProperty("games").EnumerateArray(), g => Assert.Empty(g.GetProperty("entries").EnumerateArray()));
        Assert.Empty((await Json(await ada.GetAsync("/api/student/play/high-scores?game=TimesTables", Ct))).GetProperty("entries").EnumerateArray());
        // The other class is untouched by the reset.
        Assert.Single((await Json(await chidi.GetAsync("/api/student/play/high-scores?game=TimesTables", Ct))).GetProperty("entries").EnumerateArray());
        await PlayAsync(bola, 3);
        Assert.Equal("Bola", Assert.Single((await Json(await ada.GetAsync("/api/student/play/high-scores?game=TimesTables", Ct))).GetProperty("entries").EnumerateArray()).GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task Pupils_on_a_class_device_play_the_games_and_play_off_closes_them()
    {
        var s = await SetupAsync("Device Games School");
        var levelId = (await Json(await s.School.Owner.PostAsJsonAsync("/api/school/levels", new { name = "Nursery 2", stage = "Nursery", order = 3, hasStudentLogins = false }, Ct))).GetProperty("id").GetGuid();
        var nursery = (await Json(await s.School.Owner.PostAsJsonAsync("/api/school/classes", new { levelId, arm = "A" }, Ct))).GetProperty("id").GetGuid();
        var pupilId = await kit.StudentAsync(s.School, nursery, "Dayo");
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/classes/{nursery}/device-sign-in", new { enabled = true }, Ct));
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/students/{pupilId}/picture-code", new { code = new[] { 1, 2, 3, 4 } }, Ct));
        var code = (await Json(await s.School.Owner.PostAsync($"/api/school/classes/{nursery}/device-link", null, Ct))).GetProperty("code").GetString();
        var anon = api.CreateClient();
        var device = (await Json(await anon.PostAsJsonAsync("/api/class-device/register", new { code }, Ct))).GetProperty("deviceToken").GetString()!;
        HttpRequestMessage Call(HttpMethod method, string url, string? pupil, object? body = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
            request.Headers.Add("X-Class-Device", device);
            if (pupil is not null) request.Headers.Add("X-Pupil-Session", pupil);
            return request;
        }
        var pupil = (await Json(await anon.SendAsync(Call(HttpMethod.Post, "/api/class-device/sign-in", null, new { studentId = pupilId, code = new[] { 1, 2, 3, 4 } }), Ct))).GetProperty("pupilToken").GetString()!;

        await ProblemAsync(await anon.SendAsync(Call(HttpMethod.Post, "/api/class-device/play/rounds", null, new { game = "TimesTables" }), Ct), HttpStatusCode.Unauthorized);
        var round = await Json(await anon.SendAsync(Call(HttpMethod.Post, "/api/class-device/play/rounds", pupil, new { game = "TimesTables" }), Ct));
        Assert.All(round.GetProperty("questions").EnumerateArray(), q => Assert.InRange(q.GetProperty("a").GetInt32() * q.GetProperty("b").GetInt32(), 1, 25)); // nursery sums
        var result = await Json(await anon.SendAsync(Call(HttpMethod.Post, $"/api/class-device/play/rounds/{round.GetProperty("id").GetGuid()}/finish", pupil, new { answers = Products(round) }), Ct));
        Assert.Equal(20, result.GetProperty("score").GetInt32());
        await Json(await s.School.Owner.PutAsJsonAsync("/api/school/settings/play", new { enabled = true, highScoresEnabled = true }, Ct));
        var board = await Json(await anon.SendAsync(Call(HttpMethod.Get, "/api/class-device/play/high-scores?game=TimesTables", pupil), Ct));
        Assert.Equal("Dayo", Assert.Single(board.GetProperty("entries").EnumerateArray()).GetProperty("firstName").GetString());
        var spelling = await Json(await anon.SendAsync(Call(HttpMethod.Post, "/api/class-device/play/rounds", pupil, new { game = "SpellingBee" }), Ct));
        Assert.Contains("BALL", spelling.GetProperty("words").EnumerateArray().Select(w => w.GetString())); // the nursery built-in list

        // A student's own round can't be finished from the device (it is not this pupil's).
        var ada = await StudentAsync(s, "Ada");
        var adaRound = (await Json(await StartAsync(ada, "Matching"))).GetProperty("id").GetGuid();
        await ProblemAsync(await anon.SendAsync(Call(HttpMethod.Post, $"/api/class-device/play/rounds/{adaRound}/finish", pupil, new { pairs = Array.Empty<int[]>() }), Ct), HttpStatusCode.NotFound);

        await Json(await s.School.Owner.PutAsJsonAsync("/api/school/settings/play", new { enabled = false }, Ct));
        Assert.Equal("play_off", (await ProblemAsync(await anon.SendAsync(Call(HttpMethod.Post, "/api/class-device/play/rounds", pupil, new { game = "Matching" }), Ct), HttpStatusCode.NotFound)).GetProperty("code").GetString());
        Assert.Equal("play_off", (await ProblemAsync(await StartAsync(ada, "Matching"), HttpStatusCode.NotFound)).GetProperty("code").GetString());
    }
}
