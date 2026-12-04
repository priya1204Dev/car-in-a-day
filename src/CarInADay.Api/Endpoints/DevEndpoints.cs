using CarInADay.Api.Auth;
using CarInADay.Api.Contracts;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;

namespace CarInADay.Api.Endpoints;

/// <summary>
/// Development-only helpers for the demo and tests, documented in the README.
/// They run the same code as the background jobs and change no behaviour.
/// </summary>
public static class DevEndpoints
{
    public static void MapDevEndpoints(this RouteGroupBuilder api)
    {
        var dev = api.MapGroup("/dev").WithTags("Development").RequireAuthorization(CarPolicies.CarApprove);

        // Run the reminder job now, optionally as if it were a given plant-local time (e.g. 2026-12-20T07:00).
        dev.MapPost("/reminders/run", async (DateTime? at, ReminderJob job, OutboxDispatcher dispatcher) =>
        {
            var result = await job.RunAsync(at);
            await dispatcher.DispatchOnceAsync();
            return TypedResults.Ok(result);
        });

        // See what the outbox holds and whether it was sent.
        dev.MapGet("/outbox", async (CarDbContext db) =>
            TypedResults.Ok(await db.Outbox.AsNoTracking().OrderByDescending(o => o.Id).Take(100)
                .Select(o => new OutboxEntry(o.Id, o.Channel.ToString(), o.Recipient, o.Template, o.Status.ToString(),
                    o.Attempts, o.LastError, o.CreatedUtc, o.SentUtc))
                .ToListAsync()));
    }
}
