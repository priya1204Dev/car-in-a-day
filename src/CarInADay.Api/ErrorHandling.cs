using CarInADay.Api.Endpoints;
using CarInADay.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace CarInADay.Api;

/// <summary>
/// Maps domain rule failures to ProblemDetails: missing field 400 (naming the field),
/// wrong actor 403, transition not allowed 409, concurrent save 409 "Reload" (WF-08).
/// Anything else falls through to the default handler, with no stack trace outside Development.
/// </summary>
public sealed class DomainExceptionHandler(IProblemDetailsService problems, ILogger<DomainExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        (int Status, string Title, string? Field)? mapped = exception switch
        {
            DomainException { Kind: DomainError.Validation } e => (400, e.Message, e.Field),
            DomainException { Kind: DomainError.Forbidden } e => (403, e.Message, null),
            DomainException { Kind: DomainError.NotAllowed } e => (409, e.Message, null),
            DbUpdateConcurrencyException => (409, Endpoints.Endpoints.ReloadMessage, null),
            BadHttpRequestException { StatusCode: 413 } => (413, AttachmentEndpoints.TooLarge, null),
            _ => null,
        };
        if (mapped is not { } m) return false;

        log.LogWarning("Rejected {Method} {Path}: {Status} {Title}", context.Request.Method, context.Request.Path, m.Status, m.Title);

        context.Response.StatusCode = m.Status;
        var details = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = m.Status, Title = m.Title };
        if (m.Field is not null) details.Extensions["field"] = m.Field;

        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = details, Exception = exception });
    }
}
