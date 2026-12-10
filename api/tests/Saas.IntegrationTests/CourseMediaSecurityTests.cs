using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Common;
using Saas.Application.Courses;

namespace Saas.IntegrationTests;

/// <summary>Security pass item 2: course videos and lesson files are private, reached only through signed links.</summary>
[Collection(nameof(ApiCollection))]
public sealed class CourseMediaSecurityTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private static Task<HttpResponseMessage> UploadResourceAsync(HttpClient tutor, Guid lesson, byte[] bytes, string name, string contentType)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        var form = new MultipartFormDataContent { { file, "file", name } };
        return tutor.PostAsync($"/api/studio/lessons/{lesson}/resources", form, Ct);
    }

    private async Task<HttpStatusCode> UploadsStatusAsync(string key) =>
        (await api.CreateClient().GetAsync($"/uploads/{key}", Ct)).StatusCode;

    [Fact]
    public async Task Videos_and_lesson_files_are_stored_privately_and_served_only_through_signed_links()
    {
        var flow = new CourseFlowTests(api);
        var (tutor, _) = await flow.TutorAsync("PrivateMedia");
        var course = await flow.CreateCourseAsync(tutor, "Private media", 0, isFree: true);
        var (videoLesson, textLesson, _, _) = await flow.BuildCurriculumAsync(tutor, course);

        // The video's files sit under private/, so /uploads never serves them, whoever learns the video's id.
        var video = await api.WithDbAsync(db => db.Videos.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.LessonId == videoLesson, Ct));
        Assert.StartsWith("private/", video.SourceKey);
        Assert.StartsWith("private/", video.PlaybackKey);
        Assert.Equal(HttpStatusCode.NotFound, await UploadsStatusAsync(video.SourceKey));
        Assert.Equal(HttpStatusCode.NotFound, await UploadsStatusAsync(video.SourceKey["private/".Length..]));

        // An HTML page renamed .pdf, or an .html file, is refused; a real PDF is accepted whatever Content-Type the browser sent.
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResourceAsync(tutor, textLesson, "<html><script>alert(1)</script></html>"u8.ToArray(), "notes.pdf", "application/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResourceAsync(tutor, textLesson, "<html><script>alert(1)</script></html>"u8.ToArray(), "page.html", "text/html")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadResourceAsync(tutor, textLesson, [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0], "setup.exe", "application/octet-stream")).StatusCode);
        var studio = await Json(await UploadResourceAsync(tutor, textLesson, Pdf, "Week 1 notes.pdf", "text/html"));
        var studioResource = studio.GetProperty("resources")[0];

        var stored = await api.WithDbAsync(db => db.LessonResources.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.LessonId == textLesson, Ct));
        Assert.StartsWith("private/", stored.StorageKey);
        Assert.EndsWith(".pdf", stored.StorageKey);
        Assert.Equal(HttpStatusCode.NotFound, await UploadsStatusAsync(stored.StorageKey));
        Assert.DoesNotContain("/uploads/", stored.Url);

        // The studio gets a signed link; it downloads as an attachment with the sniffed type.
        var studioUrl = new Uri(studioResource.GetProperty("url").GetString()!);
        Assert.Contains("/api/course-files/", studioUrl.AbsolutePath);
        var download = await api.CreateClient().GetAsync(studioUrl.PathAndQuery, Ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);

        // A tampered signature, or another file's id under the same signature, is refused.
        var parts = studioUrl.AbsolutePath.Split('/');
        var tampered = (string[])parts.Clone();
        tampered[6] = new string('A', tampered[6].Length);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.CreateClient().GetAsync(string.Join('/', tampered), Ct)).StatusCode);
        var otherFile = (string[])parts.Clone();
        otherFile[3] = Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.CreateClient().GetAsync(string.Join('/', otherFile), Ct)).StatusCode);

        // An enrolled learner gets their own signed link; the video still plays through its signed link.
        await flow.PublishAsync(tutor, course);
        var learner = await flow.LearnerAsync("PrivateMediaLearner");
        Assert.True((await Json(await learner.PostAsJsonAsync("/api/learn/checkout", new { courseId = course }, Ct))).GetProperty("enrolled").GetBoolean());
        var lesson = await Json(await learner.GetAsync($"/api/learn/lessons/{textLesson}", Ct));
        var learnerUrl = new Uri(lesson.GetProperty("resources")[0].GetProperty("url").GetString()!);
        Assert.Contains("/api/course-files/", learnerUrl.AbsolutePath);
        Assert.Equal(Pdf, await (await api.CreateClient().GetAsync(learnerUrl.PathAndQuery, Ct)).Content.ReadAsByteArrayAsync(Ct));
        var watch = await Json(await learner.GetAsync($"/api/learn/lessons/{videoLesson}", Ct));
        var media = await api.CreateClient().GetAsync(new Uri(watch.GetProperty("video").GetProperty("url").GetString()!).PathAndQuery, Ct);
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);
    }

    [Theory]
    [InlineData(".mp4", "video/mp4")]
    [InlineData(".mov", "video/quicktime")]
    [InlineData(".webm", "video/webm")]
    [InlineData(".mkv", "video/x-matroska")]
    public void A_videos_stored_type_comes_from_its_extension_not_the_browser(string ext, string expected) =>
        Assert.Equal(expected, CourseFiles.VideoContentType(ext));

    [Fact]
    public void Lesson_files_are_sniffed_against_an_allow_list()
    {
        Assert.Equal((".pdf", "application/pdf"), CourseFiles.Sniff(Pdf, "a.pdf"));
        Assert.Equal((".pdf", "application/pdf"), CourseFiles.Sniff(Pdf, "renamed.txt")); // the bytes decide
        Assert.Equal((".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"), CourseFiles.Sniff([0x50, 0x4B, 3, 4, 0, 0], "a.docx"));
        Assert.Equal((".zip", "application/zip"), CourseFiles.Sniff([0x50, 0x4B, 3, 4, 0, 0], "a.zip"));
        Assert.Null(CourseFiles.Sniff([0x50, 0x4B, 3, 4, 0, 0], "a.html"));
        Assert.Equal((".txt", "text/plain"), CourseFiles.Sniff("plain words"u8.ToArray(), "a.txt"));
        Assert.Equal((".csv", "text/csv"), CourseFiles.Sniff("a,b\n1,2"u8.ToArray(), "a.csv"));
        Assert.Null(CourseFiles.Sniff("<svg onload=alert(1)>"u8.ToArray(), "a.svg"));
        Assert.Null(CourseFiles.Sniff("<!doctype html><script>"u8.ToArray(), "a.html"));
        Assert.Null(CourseFiles.Sniff([0x4D, 0x5A, 0x90, 0], "a.exe"));
        Assert.Null(CourseFiles.Sniff([0, 1, 2, 0, 0], "a.txt")); // binary posing as text
    }
}
