using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CarInADay.Api;

/// <summary>Requests per minute. Override in configuration under RateLimits.</summary>
public sealed class RateLimitOptions
{
    public const string Section = "RateLimits";

    /// <summary>All /api calls, per signed-in user.</summary>
    public int ApiPerMinute { get; set; } = 300;
    /// <summary>File uploads, per signed-in user (on top of the API limit).</summary>
    public int UploadsPerMinute { get; set; } = 30;
    /// <summary>Sign-in attempts, per client address.</summary>
    public int LoginPerMinute { get; set; } = 20;
}

/// <summary>
/// Rate limiting for the whole API: a global per-user limit on /api, a tighter limit on uploads and
/// sign-in, and a 429 ProblemDetails with Retry-After when a limit is hit. /health, /alive, Swagger
/// and OpenAPI are not limited.
/// </summary>
public static class RateLimits
{
    public const string Login = "login";
    public const string Upload = "upload";

    public static IServiceCollection AddCarRateLimits(this IServiceCollection services, IConfiguration config)
    {
        var limits = config.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new();

        return services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Global: every /api request, partitioned by signed-in user (falls back to client address).
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                http.Request.Path.StartsWithSegments("/api")
                    ? RateLimitPartition.GetFixedWindowLimiter("api:" + Who(http), _ => PerMinute(limits.ApiPerMinute))
                    : RateLimitPartition.GetNoLimiter("unlimited"));

            o.AddPolicy(Login, http => RateLimitPartition.GetFixedWindowLimiter(
                "login:" + (http.Connection.RemoteIpAddress?.ToString() ?? "local"), _ => PerMinute(limits.LoginPerMinute)));

            o.AddPolicy(Upload, http => RateLimitPartition.GetFixedWindowLimiter(
                "upload:" + Who(http), _ => PerMinute(limits.UploadsPerMinute)));

            o.OnRejected = async (ctx, ct) =>
            {
                var http = ctx.HttpContext;
                var retryAfter = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CarInADay.RateLimit")
                    .LogWarning("Rate limit hit: {Who} on {Method} {Path}", Who(http), http.Request.Method, http.Request.Path);

                await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = $"Too many requests. Please wait {(int)Math.Ceiling(retryAfter.TotalSeconds)} seconds and try again.",
                    },
                });
            };
        });
    }

    private static string Who(HttpContext http) =>
        http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

    private static FixedWindowRateLimiterOptions PerMinute(int permits) =>
        new() { PermitLimit = Math.Max(1, permits), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };
}
