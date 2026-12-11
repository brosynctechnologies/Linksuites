namespace Saas.Application.Common;

/// <summary>Business errors; the API turns each into a ProblemDetails response.</summary>
public abstract class AppException(string message, int statusCode, string? code = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string? Code { get; } = code;
    /// <summary>Extra ProblemDetails members (for example the list a 409 refers to). Never clinical text.</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; init; }
}

public sealed class NotFoundException(string what) : AppException($"{what} was not found.", 404, "not_found");

public sealed class ConflictException(string message, string? code = null) : AppException(message, 409, code ?? "conflict");

public sealed class ForbiddenException(string message = "You do not have access to this.") : AppException(message, 403, "forbidden");

/// <summary>
/// A request scoped to one business that reached another business's data (the tenant was already set to a different one). Still an
/// InvalidOperationException for background code that catches that; the API answers 403, not a server error.
/// </summary>
public sealed class TenantMismatchException() : InvalidOperationException("The tenant for this request is already set to a different tenant.");

public sealed class PlanLimitException(string message) : AppException(message, 402, "plan_limit");

public sealed class BadRequestException(string message, IDictionary<string, string[]>? errors = null)
    : AppException(message, 400, "bad_request")
{
    public IDictionary<string, string[]>? Errors { get; } = errors;

    public static BadRequestException Field(string field, string message) =>
        new(message, new Dictionary<string, string[]> { [field] = [message] });
}

public sealed class ServiceUnavailableException(string message) : AppException(message, 503, "unavailable");

/// <summary>A limit across the platform was reached (security pass: the daily cap on platform-paid texts).</summary>
public sealed class TooManyRequestsException(string message) : AppException(message, 429, "too_many_requests");

/// <summary>
/// A refund the provider definitely did not take: it refused it, or it was never sent (provider not set up, payment not paid there).
/// Anything else a gateway throws from a refund (timeout, 5xx, network) is ambiguous: the refund may have gone through.
/// </summary>
public sealed class RefundRefusedException(string message) : AppException(message, 503, "unavailable");
