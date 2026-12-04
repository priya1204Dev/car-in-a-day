using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CarInADay.Api;

/// <summary>
/// Last line of the exception-handling middleware (app.UseExceptionHandler): catches anything the
/// DomainExceptionHandler did not map. It logs the full exception (console and the daily log file)
/// and returns a 500 ProblemDetails with a trace id the user can quote. Outside Development the
/// response never contains exception text or a stack trace.
/// </summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problems,
    IHostEnvironment env,
    ILogger<GlobalExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        // The caller went away: nothing to answer and nothing wrong with the server.
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            log.LogInformation("Request cancelled by the client: {Method} {Path}", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = 499;
            return true;
        }

        // Malformed requests (bad JSON, wrong content type) are the caller's mistake, not a server error.
        if (exception is BadHttpRequestException bad)
        {
            log.LogWarning("Bad request {Method} {Path}: {Message}", context.Request.Method, context.Request.Path, bad.Message);
            return await Write(context, exception, bad.StatusCode, "The request could not be read. Check the body and try again.", null);
        }

        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        log.LogError(exception, "Unhandled error on {Method} {Path} (trace {TraceId})", context.Request.Method, context.Request.Path, traceId);

        return await Write(context, exception, StatusCodes.Status500InternalServerError,
            "Something went wrong on the server. Please try again; if it keeps happening, quote the trace id.",
            env.IsDevelopment() ? exception.Message : null);
    }

    private async Task<bool> Write(HttpContext context, Exception exception, int status, string title, string? detail)
    {
        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = detail },
        });
    }
}
