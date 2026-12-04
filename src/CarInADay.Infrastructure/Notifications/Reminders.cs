using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInADay.Infrastructure.Notifications;

public sealed record ReminderResult(int DueSoon, int Overdue, bool Digest);

/// <summary>
/// Due-soon reminder once, 3 days before the due date, to the owner (NOT-07).
/// Overdue reminder daily from 07:00 plant time to the owner, plus the approver for High or Critical,
/// and one Teams digest a day (NOT-08). Dedup keys make every run safe to repeat.
/// </summary>
public sealed class ReminderJob(IServiceScopeFactory scopes, PlantClock clock, IOptions<NotificationOptions> options)
{
    public static readonly TimeOnly OverdueTime = new(7, 0);

    /// <param name="plantNow">Plant-local time to run as; defaults to now.</param>
    public async Task<ReminderResult> RunAsync(DateTime? plantNow = null, CancellationToken ct = default)
    {
        var local = plantNow ?? clock.LocalNow;
        var today = DateOnly.FromDateTime(local);
        var baseUrl = options.Value.AppBaseUrl;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CarDbContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<OutboxWriter>();

        var active = (await db.Cars.AsNoTracking()
                .Where(c => c.Status != CarStatus.Draft && c.Status != CarStatus.Closed && c.Status != CarStatus.Cancelled)
                .ToListAsync(ct))
            .Where(c => c.DueDate is not null)
            .ToList();
        var emails = await db.Users.Where(u => u.Email != null).ToDictionaryAsync(u => u.Id, u => u.Email!, ct);
        string? EmailOf(string? id) => id is not null && emails.TryGetValue(id, out var e) ? e : null;

        int dueSoon = 0, overdue = 0;
        var digest = false;

        foreach (var car in active.Where(c => c.DueDate >= today && c.DueDate <= today.AddDays(3)))
        {
            if (EmailOf(car.OwnerId) is not { } to) continue;
            var payload = Templates.Serialize(NotificationPayload.From(car, $"Due soon ({car.DueDate:yyyy-MM-dd})", baseUrl));
            if (await outbox.TryAddAsync($"{car.Id}:duesoon:{car.DueDate:yyyy-MM-dd}:{to}", OutboxChannel.Email, to, "duesoon", payload, ct))
                dueSoon++;
        }

        if (TimeOnly.FromDateTime(local) >= OverdueTime)
        {
            var late = active.Where(c => c.IsOverdue(today)).OrderBy(c => c.DueDate).ToList();
            foreach (var car in late)
            {
                var payload = Templates.Serialize(NotificationPayload.From(car, "Overdue", baseUrl));
                var recipients = new List<string?> { EmailOf(car.OwnerId) };
                if (car.Severity is Severity.High or Severity.Critical) recipients.Add(EmailOf(car.ApproverId));

                foreach (var to in recipients.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (await outbox.TryAddAsync($"{car.Id}:overdue:{today:yyyy-MM-dd}:{to}", OutboxChannel.Email, to, "overdue", payload, ct))
                        overdue++;
                }
            }

            if (late.Count > 0)
            {
                var items = late.Select(c => NotificationPayload.From(c, "Overdue", baseUrl)).ToList();
                var payload = Templates.Serialize(new NotificationPayload(
                    "", "", "", "", today.ToString("yyyy-MM-dd"), $"Overdue CARs on {today:yyyy-MM-dd}: {late.Count}", baseUrl, items));
                digest = await outbox.TryAddAsync($"digest:{today:yyyy-MM-dd}", OutboxChannel.Teams, OutboxWriter.TeamsRecipient, "digest", payload, ct);
            }
        }

        await db.SaveChangesAsync(ct);
        return new ReminderResult(dueSoon, overdue, digest);
    }
}

/// <summary>Ticks every minute. If the app was off at 07:00, the first tick after start-up catches up for today.</summary>
public sealed class ReminderWorker(ReminderJob job, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await job.RunAsync(ct: stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Reminder run failed"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
