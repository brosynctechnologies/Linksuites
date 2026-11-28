using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4b item 8): theory (written-answer) questions in a CBT paper. Students type answers; the subject teacher marks them one at a
/// time; the total is the automatic marks plus the teacher's; a counted paper writes its score only once every written answer is marked.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolTheoryCbtTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);

    private const string TestMissing = "This test was not found.";
    private const string AnswerMissing = "This answer was not found.";
    private const string TermLocked = "This term is locked for the class, so scores can't change. Ask the principal to unlock it.";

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

    private sealed record Setup(SchoolKit.School School, Guid ClassId, Guid SubjectId, Guid ClassSubjectId, Guid TermId, HttpClient Teacher, HttpClient OtherTeacher, HttpClient Bursar);

    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync(name);
        var classId = await kit.ClassAsync(school);
        var (teacher, teacherUserId) = await kit.StaffAsync(school, MemberRole.Staff, "Maths teacher");
        var (other, _) = await kit.StaffAsync(school, MemberRole.Staff, "Other teacher");
        var (bursar, _) = await kit.StaffAsync(school, MemberRole.Accountant, "Bursar");
        var staffId = await api.WithDbAsync(db => db.StaffProfiles.IgnoreQueryFilters()
            .Where(p => p.UserId == teacherUserId && p.TenantId == school.TenantId).Select(p => p.Id).FirstAsync(Ct));
        var subjectId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/subjects", new { name = "Mathematics", code = "MTH" }, Ct))).GetProperty("id").GetGuid();
        var link = await Json(await school.Owner.PostAsJsonAsync($"/api/school/classes/{classId}/subjects", new { subjectId, teacherStaffId = staffId }, Ct));
        var termId = await api.WithDbAsync(db => db.Terms.IgnoreQueryFilters().Where(t => t.TenantId == school.TenantId && t.IsCurrent).Select(t => t.Id).FirstAsync(Ct));
        return new Setup(school, classId, subjectId, link.GetProperty("id").GetGuid(), termId, teacher, other, bursar);
    }

    private async Task<Guid> ObjectiveAsync(Setup s, string stem, decimal marks) =>
        (await Json(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem, options = new[] { "w", "x", "y", "z" }, correctIndex = 1, marks }, Ct))).GetProperty("id").GetGuid();

    private async Task<Guid> TheoryAsync(Setup s, string stem, decimal marks, string? guide = null) =>
        (await Json(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem, kind = "Theory", marks, guide, options = Array.Empty<string>(), correctIndex = 0 }, Ct))).GetProperty("id").GetGuid();

    private async Task<Guid> ExamIdAsync(Setup s)
    {
        var assessment = await Json(await s.School.Owner.GetAsync("/api/school/assessment", Ct));
        return assessment.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Exam").GetProperty("id").GetGuid();
    }

    private async Task<Guid> PaperAsync(Setup s, Guid[] picks, Guid? componentId = null)
    {
        var created = await Json(await s.Teacher.PostAsJsonAsync("/api/school/cbt/papers", new
        {
            classSubjectId = s.ClassSubjectId, termId = s.TermId, title = "Theory test", durationMinutes = 40,
            openAt = DateTimeOffset.UtcNow.AddHours(-1), closeAt = DateTimeOffset.UtcNow.AddHours(3),
            assessmentComponentId = componentId, drawCount = 0, pickQuestionIds = picks,
        }, Ct));
        var id = created.GetProperty("id").GetGuid();
        await Json(await s.Teacher.PostAsync($"/api/school/cbt/papers/{id}/publish", null, Ct));
        return id;
    }

    private static JsonElement ItemOf(JsonElement started, string stem) =>
        started.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("stem").GetString() == stem);

    private static Task<HttpResponseMessage> WriteAsync(HttpClient student, Guid attemptId, Guid itemId, string? text) =>
        student.PutAsJsonAsync($"/api/student/cbt/attempts/{attemptId}/answers", new { itemId, text }, Ct);

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient student, Guid attemptId, JsonElement item, string option) =>
        student.PutAsJsonAsync($"/api/student/cbt/attempts/{attemptId}/answers",
            new { itemId = item.GetProperty("id").GetGuid(), chosenIndex = item.GetProperty("options").EnumerateArray().Select(o => o.GetString()).ToList().IndexOf(option) }, Ct);

    private async Task<decimal?> ExamScoreAsync(Setup s, Guid examId, string name)
    {
        var grid = await Json(await s.Teacher.GetAsync($"/api/school/scores?classSubjectId={s.ClassSubjectId}&termId={s.TermId}", Ct));
        var row = grid.GetProperty("students").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);
        var cell = row.GetProperty("values").GetProperty(examId.ToString());
        return cell.ValueKind == JsonValueKind.Null ? null : cell.GetDecimal();
    }

    [Fact]
    public async Task A_theory_question_keeps_no_options_and_its_guide_stays_with_staff()
    {
        var s = await SetupAsync("Theory Bank School");
        var saved = await Json(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem = "  Explain how plants make food.  ", kind = "Theory", marks = 10, guide = " Sunlight, water, carbon dioxide. ", options = new[] { "ignored" }, correctIndex = 3 }, Ct));
        Assert.Equal("Theory", saved.GetProperty("kind").GetString());
        Assert.Equal("Explain how plants make food.", saved.GetProperty("stem").GetString());
        Assert.Empty(saved.GetProperty("options").EnumerateArray());
        Assert.Equal(-1, saved.GetProperty("correctIndex").GetInt32());
        Assert.Equal("Sunlight, water, carbon dioxide.", saved.GetProperty("guide").GetString());

        var objective = await Json(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem = "Pick x", options = new[] { "w", "x" }, correctIndex = 1, marks = 1, guide = "not kept" }, Ct));
        Assert.Equal("Objective", objective.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, objective.GetProperty("guide").ValueKind);

        var noMarks = await ProblemAsync(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem = "Explain", kind = "Theory", marks = 0 }, Ct), HttpStatusCode.BadRequest);
        Assert.True(noMarks.GetProperty("errors").TryGetProperty("marks", out _));
        var longGuide = await ProblemAsync(await s.Teacher.PostAsJsonAsync("/api/school/questions",
            new { subjectId = s.SubjectId, stem = "Explain", kind = "Theory", marks = 5, guide = new string('g', 2001) }, Ct), HttpStatusCode.BadRequest);
        Assert.True(longGuide.GetProperty("errors").TryGetProperty("guide", out _));
    }

    [Fact]
    public async Task Students_type_written_answers_which_autosave_with_a_length_cap()
    {
        var s = await SetupAsync("Theory Typing School");
        var objectiveId = await ObjectiveAsync(s, "Pick x", 2);
        var theoryId = await TheoryAsync(s, "Describe a triangle.", 8, "Three sides.");
        var paperId = await PaperAsync(s, [objectiveId, theoryId]);
        var student = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Ada"));

        var startResponse = await student.PostAsync($"/api/student/cbt/papers/{paperId}/start", null, Ct);
        var startRaw = await startResponse.Content.ReadAsStringAsync(Ct);
        Assert.True(startResponse.IsSuccessStatusCode, startRaw);
        Assert.DoesNotContain("Three sides", startRaw); // the guide is never sent to a student
        var started = JsonDocument.Parse(startRaw).RootElement;
        var attemptId = started.GetProperty("attemptId").GetGuid();
        var theory = ItemOf(started, "Describe a triangle.");
        Assert.Equal("Theory", theory.GetProperty("kind").GetString());
        Assert.Empty(theory.GetProperty("options").EnumerateArray());
        Assert.Equal(8m, theory.GetProperty("marks").GetDecimal());
        Assert.Equal("Objective", ItemOf(started, "Pick x").GetProperty("kind").GetString());
        var theoryItem = theory.GetProperty("id").GetGuid();

        // Autosave: each save replaces the text; the attempt reloads with it.
        await Json(await WriteAsync(student, attemptId, theoryItem, "A shape"));
        var saved = await Json(await WriteAsync(student, attemptId, theoryItem, "  A shape with three sides.\nIts angles add up to 180.  "));
        Assert.Equal("A shape with three sides.\nIts angles add up to 180.", ItemOf(saved, "Describe a triangle.").GetProperty("text").GetString());
        var reloaded = await Json(await student.GetAsync($"/api/student/cbt/attempts/{attemptId}", Ct));
        Assert.Equal("A shape with three sides.\nIts angles add up to 180.", ItemOf(reloaded, "Describe a triangle.").GetProperty("text").GetString());

        var tooLong = await ProblemAsync(await WriteAsync(student, attemptId, theoryItem, new string('a', 5001)), HttpStatusCode.BadRequest);
        Assert.Equal("Use 5,000 characters or fewer.", tooLong.GetProperty("errors").GetProperty("text")[0].GetString());
        Assert.Equal(HttpStatusCode.OK, (await WriteAsync(student, attemptId, theoryItem, new string('a', 5000))).StatusCode);

        // An objective item still needs an option; text alone is refused.
        var objectiveItem = ItemOf(started, "Pick x").GetProperty("id").GetGuid();
        await ProblemAsync(await WriteAsync(student, attemptId, objectiveItem, "x"), HttpStatusCode.BadRequest);

        // After the server's deadline, a written answer is refused like a chosen option.
        await api.WithDbAsync(db => db.CbtAttempts.IgnoreQueryFilters().Where(a => a.Id == attemptId)
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.DeadlineAt, DateTimeOffset.UtcNow.AddSeconds(-5)), Ct));
        Assert.Equal("Time is up. Your answers were saved.",
            (await ProblemAsync(await WriteAsync(student, attemptId, theoryItem, "late"), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_counted_paper_writes_the_score_only_once_every_written_answer_is_marked()
    {
        var s = await SetupAsync("Theory Counted School");
        var examId = await ExamIdAsync(s); // out of 60
        var objectiveId = await ObjectiveAsync(s, "Pick x", 20);
        var theoryId = await TheoryAsync(s, "Explain photosynthesis.", 40, "Light, water, CO2.");
        var paperId = await PaperAsync(s, [objectiveId, theoryId], examId);
        var student = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Ada"));
        var started = await Json(await student.PostAsync($"/api/student/cbt/papers/{paperId}/start", null, Ct));
        var attemptId = started.GetProperty("attemptId").GetGuid();
        await Json(await ChooseAsync(student, attemptId, ItemOf(started, "Pick x"), "x"));
        await Json(await WriteAsync(student, attemptId, ItemOf(started, "Explain photosynthesis.").GetProperty("id").GetGuid(), "Plants use light."));
        var handed = await Json(await student.PostAsync($"/api/student/cbt/attempts/{attemptId}/submit", null, Ct));
        Assert.Equal(20m, handed.GetProperty("totalMarks").GetDecimal());
        Assert.True(handed.GetProperty("awaitingMarking").GetBoolean());
        Assert.Null(await ExamScoreAsync(s, examId, "Ada Obi"));
        var list = await Json(await student.GetAsync("/api/student/cbt/papers", Ct));
        Assert.True(Assert.Single(list.EnumerateArray()).GetProperty("awaitingMarking").GetBoolean());

        // The marking screen: the subject teacher and leadership; another teacher 404; the bursar 403.
        await ProblemAsync(await s.OtherTeacher.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Bursar.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct)).StatusCode);
        await Json(await s.School.Owner.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct));
        var screen = await Json(await s.Teacher.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct));
        Assert.True(screen.GetProperty("counted").GetBoolean());
        Assert.Equal(1, screen.GetProperty("pending").GetInt32());
        var question = Assert.Single(screen.GetProperty("questions").EnumerateArray());
        Assert.Equal("Light, water, CO2.", question.GetProperty("guide").GetString());
        Assert.Equal(40m, question.GetProperty("marks").GetDecimal());
        var answer = Assert.Single(question.GetProperty("answers").EnumerateArray());
        Assert.Equal("Plants use light.", answer.GetProperty("text").GetString());
        Assert.Equal("Ada Obi", answer.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("marksAwarded").ValueKind);
        var itemId = answer.GetProperty("itemId").GetGuid();

        // Marks are 0 to the item's marks, one decimal place; others are refused.
        var mark = $"/api/school/cbt/theory-answers/{itemId}";
        await ProblemAsync(await s.Teacher.PutAsJsonAsync(mark, new { marks = 41 }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Teacher.PutAsJsonAsync(mark, new { marks = -1 }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Teacher.PutAsJsonAsync(mark, new { marks = 2.25 }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Teacher.PutAsJsonAsync(mark, new { marks = 5, comment = new string('c', 1001) }, Ct), HttpStatusCode.BadRequest);
        Assert.Equal(AnswerMissing, (await ProblemAsync(await s.OtherTeacher.PutAsJsonAsync(mark, new { marks = 5 }, Ct), HttpStatusCode.NotFound)).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Bursar.PutAsJsonAsync(mark, new { marks = 5 }, Ct)).StatusCode);
        await ProblemAsync(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{Guid.NewGuid()}", new { marks = 5 }, Ct), HttpStatusCode.NotFound);
        Assert.Null(await ExamScoreAsync(s, examId, "Ada Obi"));

        var marked = await Json(await s.Teacher.PutAsJsonAsync(mark, new { marks = 30, comment = " Good, but name the gas. " }, Ct));
        Assert.True(marked.GetProperty("complete").GetBoolean());
        Assert.Equal(50m, marked.GetProperty("totalMarks").GetDecimal());
        Assert.Equal("Good, but name the gas.", marked.GetProperty("answer").GetProperty("comment").GetString());
        Assert.Equal(50m, await ExamScoreAsync(s, examId, "Ada Obi")); // (20 + 30) of 60, onto a 60-mark exam

        // A re-mark rewrites the total and the score.
        await Json(await s.Teacher.PutAsJsonAsync(mark, new { marks = 35.5 }, Ct));
        Assert.Equal(55.5m, await ExamScoreAsync(s, examId, "Ada Obi"));
        Assert.Equal(0, (await Json(await s.Teacher.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct))).GetProperty("pending").GetInt32());
        var view = await Json(await student.GetAsync($"/api/student/cbt/attempts/{attemptId}", Ct));
        Assert.False(view.GetProperty("awaitingMarking").GetBoolean());
        Assert.Equal(55.5m, view.GetProperty("totalMarks").GetDecimal());

        // An objective item is never marked by hand.
        var objectiveItem = await api.WithDbAsync(db => db.CbtAttemptItems.IgnoreQueryFilters()
            .Where(i => i.AttemptId == attemptId && i.Kind == QuestionKind.Objective).Select(i => i.Id).SingleAsync(Ct));
        await ProblemAsync(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{objectiveItem}", new { marks = 1 }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_blank_written_answer_gets_zero_at_once_and_the_score_is_written_at_hand_in()
    {
        var s = await SetupAsync("Theory Blank School");
        var examId = await ExamIdAsync(s);
        var objectiveId = await ObjectiveAsync(s, "Pick x", 30);
        var theoryId = await TheoryAsync(s, "Explain gravity.", 30);
        var paperId = await PaperAsync(s, [objectiveId, theoryId], examId);
        var student = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Ada"));
        var started = await Json(await student.PostAsync($"/api/student/cbt/papers/{paperId}/start", null, Ct));
        var attemptId = started.GetProperty("attemptId").GetGuid();
        await Json(await ChooseAsync(student, attemptId, ItemOf(started, "Pick x"), "x"));
        await Json(await WriteAsync(student, attemptId, ItemOf(started, "Explain gravity.").GetProperty("id").GetGuid(), "   "));
        var handed = await Json(await student.PostAsync($"/api/student/cbt/attempts/{attemptId}/submit", null, Ct));
        Assert.False(handed.GetProperty("awaitingMarking").GetBoolean());
        Assert.Equal(30m, await ExamScoreAsync(s, examId, "Ada Obi"));
        Assert.Equal(0, (await Json(await s.Teacher.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct))).GetProperty("pending").GetInt32());
    }

    [Fact]
    public async Task A_locked_term_refuses_marking_a_counted_paper_and_a_reopened_sitting_is_not_marked()
    {
        var s = await SetupAsync("Theory Locked School");
        var examId = await ExamIdAsync(s);
        var theoryId = await TheoryAsync(s, "Explain erosion.", 60);
        var paperId = await PaperAsync(s, [theoryId], examId);
        var ada = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Ada"));
        var bola = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Bola"));
        var items = new List<Guid>();
        var attempts = new List<Guid>();
        foreach (var student in new[] { ada, bola })
        {
            var started = await Json(await student.PostAsync($"/api/student/cbt/papers/{paperId}/start", null, Ct));
            var attemptId = started.GetProperty("attemptId").GetGuid();
            var itemId = ItemOf(started, "Explain erosion.").GetProperty("id").GetGuid();
            await Json(await WriteAsync(student, attemptId, itemId, "Wind and water wear rock."));
            await Json(await student.PostAsync($"/api/student/cbt/attempts/{attemptId}/submit", null, Ct));
            items.Add(itemId);
            attempts.Add(attemptId);
        }

        (await s.School.Owner.PostAsync($"/api/school/results/{s.ClassId}/{s.TermId}/lock", null, Ct)).EnsureSuccessStatusCode();
        var locked = await ProblemAsync(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{items[0]}", new { marks = 40 }, Ct), HttpStatusCode.Conflict);
        Assert.Equal(TermLocked, locked.GetProperty("detail").GetString());
        Assert.Equal("term_locked", locked.GetProperty("code").GetString());
        Assert.Null(await api.WithDbAsync(db => db.CbtAttemptItems.IgnoreQueryFilters().Where(i => i.Id == items[0]).Select(i => i.MarksAwarded).SingleAsync(Ct)));
        (await s.School.Owner.PostAsync($"/api/school/results/{s.ClassId}/{s.TermId}/unlock", null, Ct)).EnsureSuccessStatusCode();
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{items[0]}", new { marks = 40 }, Ct));
        Assert.Equal(40m, await ExamScoreAsync(s, examId, "Ada Obi"));

        // Bola's sitting is reopened: it leaves the marking screen and can't be marked.
        await Json(await s.Teacher.PostAsync($"/api/school/cbt/attempts/{attempts[1]}/reopen", null, Ct));
        var screen = await Json(await s.Teacher.GetAsync($"/api/school/cbt/papers/{paperId}/theory", Ct));
        Assert.Equal("Ada Obi", Assert.Single(Assert.Single(screen.GetProperty("questions").EnumerateArray()).GetProperty("answers").EnumerateArray()).GetProperty("name").GetString());
        await ProblemAsync(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{items[1]}", new { marks = 10 }, Ct), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Students_see_their_marks_and_comments_once_the_key_is_released()
    {
        var s = await SetupAsync("Theory Release School");
        var objectiveId = await ObjectiveAsync(s, "Pick x", 2);
        var theoryId = await TheoryAsync(s, "Explain rain.", 10, "Evaporation and condensation.");
        var paperId = await PaperAsync(s, [objectiveId, theoryId]);
        var student = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, s.ClassId, "Ada"));
        var started = await Json(await student.PostAsync($"/api/student/cbt/papers/{paperId}/start", null, Ct));
        var attemptId = started.GetProperty("attemptId").GetGuid();
        var itemId = ItemOf(started, "Explain rain.").GetProperty("id").GetGuid();
        await Json(await WriteAsync(student, attemptId, itemId, "Water goes up and comes down."));
        await Json(await student.PostAsync($"/api/student/cbt/attempts/{attemptId}/submit", null, Ct));
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/cbt/theory-answers/{itemId}", new { marks = 6, comment = "Name the stages." }, Ct));

        // Before release: the total only, no comment and no items.
        var hiddenRaw = await (await student.GetAsync($"/api/student/cbt/attempts/{attemptId}", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("Name the stages", hiddenRaw);
        Assert.Equal(6m, JsonDocument.Parse(hiddenRaw).RootElement.GetProperty("totalMarks").GetDecimal());

        await Json(await s.Teacher.PostAsync($"/api/school/cbt/papers/{paperId}/release", null, Ct));
        var releasedRaw = await (await student.GetAsync($"/api/student/cbt/attempts/{attemptId}", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("Evaporation", releasedRaw); // the guide stays with staff
        var released = JsonDocument.Parse(releasedRaw).RootElement;
        var item = ItemOf(released, "Explain rain.");
        Assert.Equal("Theory", item.GetProperty("kind").GetString());
        Assert.Equal(6m, item.GetProperty("marksAwarded").GetDecimal());
        Assert.Equal(10m, item.GetProperty("marks").GetDecimal());
        Assert.Equal("Name the stages.", item.GetProperty("comment").GetString());
        Assert.Equal("Water goes up and comes down.", item.GetProperty("text").GetString());
        Assert.False(item.GetProperty("pending").GetBoolean());
    }

    [Fact]
    public async Task The_question_import_takes_theory_rows()
    {
        var s = await SetupAsync("Theory Import School");
        const string header = "subject,level,question,option_a,option_b,option_c,option_d,option_e,option_f,option_g,option_h,correct,marks,type,guide";
        var csv = string.Join("\r\n",
            header,
            "Mathematics,,Explain what a prime number is.,,,,,,,,,,10,theory,Only two factors.",
            "Mathematics,,What is 2 + 2?,3,4,,,,,,,B,2,,",
            "Mathematics,,Explain zero.,1,2,,,,,,,A,5,Theory,",
            "Mathematics,,Explain one.,,,,,,,,,,5,essay,") + "\r\n";
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        var preview = await Json(await s.Teacher.PostAsync("/api/school/imports/questions/preview", new MultipartFormDataContent { { file, "file", "q.csv" } }, Ct));
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["New", "New", "Error", "Error"], rows.Select(r => r.GetProperty("status").GetString()));
        Assert.Equal("A theory question has no options or correct letter. Leave them blank.", rows[2].GetProperty("message").GetString());
        Assert.Equal("Write objective or theory, or leave the type blank.", rows[3].GetProperty("message").GetString());

        var good = string.Join("\r\n", header,
            "Mathematics,,Explain what a prime number is.,,,,,,,,,,10,theory,Only two factors.",
            "Mathematics,,What is 2 + 2?,3,4,,,,,,,B,2,,") + "\r\n";
        var goodFile = new ByteArrayContent(Encoding.UTF8.GetBytes(good));
        goodFile.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        var ok = await Json(await s.Teacher.PostAsync("/api/school/imports/questions/preview", new MultipartFormDataContent { { goodFile, "file", "q.csv" } }, Ct));
        await Json(await s.Teacher.PostAsync($"/api/school/imports/{ok.GetProperty("token").GetString()}/confirm", null, Ct));
        var bank = await api.WithDbAsync(db => db.BankQuestions.IgnoreQueryFilters().Where(q => q.TenantId == s.School.TenantId).ToListAsync(Ct));
        var prime = bank.Single(q => q.Stem == "Explain what a prime number is.");
        Assert.Equal(QuestionKind.Theory, prime.Kind);
        Assert.Empty(prime.Options);
        Assert.Equal(-1, prime.CorrectIndex);
        Assert.Equal(10m, prime.Marks);
        Assert.Equal("Only two factors.", prime.Guide);
        Assert.Equal(QuestionKind.Objective, bank.Single(q => q.Stem == "What is 2 + 2?").Kind);
    }
}
