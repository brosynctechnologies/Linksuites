using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Saas.Api.Infrastructure;

/// <summary>
/// The local uploads folder as /uploads serves it: everything except the private/ folder (ID documents, patients' results, pupils'
/// files, course media), which is only ever read through the API's signed links. The refusal is in the file provider itself, so no
/// spelling of a request path (double slashes, dot segments, case, encoded slashes) can reach a private file.
/// </summary>
public sealed class PublicUploadsFileProvider(string root) : IFileProvider, IDisposable
{
    private readonly PhysicalFileProvider inner = new(root);
    private readonly string privateRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, "private"))) + Path.DirectorySeparatorChar;

    public IFileInfo GetFileInfo(string subpath)
    {
        if (!IsPublic(subpath)) return new NotFoundFileInfo(subpath);
        var file = inner.GetFileInfo(subpath);
        return file.PhysicalPath is { } physical && IsUnderPrivate(physical) ? new NotFoundFileInfo(subpath) : file;
    }

    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    public void Dispose() => inner.Dispose();

    /// <summary>
    /// False for any path that names the private folder, however spelled (case, trailing dots or spaces Windows ignores, 8.3 short names),
    /// and for paths with empty, "." or ".." segments, backslashes or colons.
    /// </summary>
    public static bool IsPublic(string? subpath)
    {
        if (string.IsNullOrEmpty(subpath)) return false;
        if (subpath.Contains('\\') || subpath.Contains(':') || subpath.Contains('\0')) return false;
        var segments = subpath.TrimStart('/').Split('/');
        if (segments.Any(s => s.Length == 0 || s.Trim().Trim('.').Length == 0)) return false;
        var first = segments[0].TrimEnd('.', ' ');
        return !first.StartsWith("private", StringComparison.OrdinalIgnoreCase) && !first.StartsWith("privat~", StringComparison.OrdinalIgnoreCase)
            && !first.Contains('~');
    }

    private bool IsUnderPrivate(string physical)
    {
        var full = Path.GetFullPath(physical);
        return full.StartsWith(privateRoot, StringComparison.OrdinalIgnoreCase)
            || string.Equals(full + Path.DirectorySeparatorChar, privateRoot, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 404 for /uploads requests whose path isn't in its plain form: double slashes, backslashes, "." or ".." segments, or encoded slashes,
/// backslashes and dots. Real file links never look like that; refusing them keeps path tricks away from the file provider.
/// </summary>
public sealed class UploadsPathGuardMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase, out var rest)
            && (!IsPlain(rest.Value) || !IsPlainRaw(context.Features.Get<IHttpRequestFeature>()?.RawTarget)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        return next(context);
    }

    public static bool IsPlain(string? rest) => string.IsNullOrEmpty(rest) || !Suspicious(rest);

    private static bool Suspicious(string rest) =>
        rest.Contains("//", StringComparison.Ordinal) || rest.Contains('\\') || rest.Contains("%2f", StringComparison.OrdinalIgnoreCase)
        || rest.Contains("%5c", StringComparison.OrdinalIgnoreCase) || rest.Contains("%2e", StringComparison.OrdinalIgnoreCase)
        || rest.Split('/').Any(s => s is "." or "..");

    /// <summary>The request line as the client sent it (before Kestrel decoded and tidied it): same rules, query string aside.</summary>
    private static bool IsPlainRaw(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return true;
        var path = raw.Split('?', 2)[0];
        var at = path.IndexOf("/uploads", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return true;
        return !Suspicious(path[(at + "/uploads".Length)..]);
    }
}
