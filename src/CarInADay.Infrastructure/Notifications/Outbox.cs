using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInADay.Infrastructure.Notifications;

public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>Every non-production email goes here (NOT-06). Required outside Production.</summary>
    public string TestMailbox { get; set; } = "";
    public string AcsConnectionString { get; set; } = "";
    /// <summary>From address for ACS or SMTP.</summary>
    public string SenderAddress { get; set; } = "car-noreply@acme.test";
    /// <summary>Used when AcsConnectionString is empty and Smtp:Host is set.</summary>
    public SmtpOptions Smtp { get; set; } = new();
    /// <summary>The test channel's Workflows webhook. Only this channel is ever configured.</summary>
    public string TeamsWebhookUrl { get; set; } = "";
    /// <summary>Base URL of the web app, for links in emails and cards.</summary>
    public string AppBaseUrl { get; set; } = "https://localhost:4200";
    /// <summary>Tests turn this off and drive the dispatcher and reminders directly.</summary>
    public bool RunBackgroundJobs { get; set; } = true;
}

/// <summary>Turns CAR events into outbox rows. Called before SaveChanges, so rows commit with the action (NOT-04).</summary>
public sealed class OutboxWriter(CarDbContext db, PlantClock clock, IOptions<NotificationOptions> options)
{
    public const string TeamsRecipient = "test-channel";

    private enum To { Initiator, Owner, Approver }

    private static (string Template, string WhatChanged, To[] Email, bool Teams)? Route(CarEvent ev) =>
        (ev.Action, ev.Transition) switch
        {
            ("Transition", TransitionCode.T1) => ("opened", "CAR opened", [To.Owner, To.Approver], true),
            ("Transition", TransitionCode.T5) => ("verification", "Sent to verification", [To.Approver], false),
            ("Transition", TransitionCode.T7) => ("rejected", "Rejected, back to corrective action", [To.Owner], false),
            ("Transition", TransitionCode.T6) => ("closed", "CAR closed", [To.Initiator, To.Owner], true),
            ("Transition", TransitionCode.T8) => ("cancelled", "CAR cancelled", [To.Initiator, To.Owner], true),
            ("Reassigned", _) => ("reassigned", "Owner reassigned to you", [To.Owner], false),
            _ => null,
        };

    public async Task EnqueueAsync(Car car, CancellationToken ct = default)
    {
        foreach (var ev in car.Events)
        {
            if (Route(ev) is not { } route) continue;

            var ids = route.Email
                .Select(t => t switch { To.Initiator => car.InitiatorId, To.Owner => car.OwnerId, _ => car.ApproverId })
                .OfType<string>()
                .Distinct()
                .ToList();
            var emails = await db.Users.Where(u => ids.Contains(u.Id) && u.Email != null)
                .Select(u => u.Email!).ToListAsync(ct);

            var payload = Templates.Serialize(NotificationPayload.From(car, route.WhatChanged, options.Value.AppBaseUrl));

            // One logical notification per event and recipient (NOT-05): someone who is both owner and approver gets one email.
            foreach (var email in emails.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Add($"{car.Id}:{route.Template}:{ev.Id}:{OutboxChannel.Email}:{email}", OutboxChannel.Email, email, route.Template, payload);
            }
            if (route.Teams)
            {
                Add($"{car.Id}:{route.Template}:{ev.Id}:{OutboxChannel.Teams}:{TeamsRecipient}", OutboxChannel.Teams, TeamsRecipient, route.Template, payload);
            }
        }
    }

    /// <summary>Adds a row unless one with the same dedup key already exists.</summary>
    public async Task<bool> TryAddAsync(string key, OutboxChannel channel, string recipient, string template, string payload, CancellationToken ct)
    {
        if (await db.Outbox.AnyAsync(o => o.DedupKey == key, ct)) return false;
        Add(key, channel, recipient, template, payload);
        return true;
    }

    private void Add(string key, OutboxChannel channel, string recipient, string template, string payload) =>
        db.Outbox.Add(new OutboxMessage
        {
            DedupKey = key,
            Channel = channel,
            Recipient = recipient,
            Template = template,
            PayloadJson = payload,
            Status = OutboxStatus.Pending,
            CreatedUtc = clock.UtcNow,
            NextAttemptUtc = clock.UtcNow,
        });
}

/// <summary>
/// Sends pending outbox rows. A failed send never touches the user's action; it is retried with
/// backoff (30 s, 2 min, 10 min, 1 h) and marked Failed after 5 attempts. Delivery is at least once.
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IEmailSender email,
    ITeamsSender teams,
    PlantClock clock,
    ILogger<OutboxDispatcher> log)
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1)];

    public async Task<int> DispatchOnceAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CarDbContext>();
        var now = clock.UtcNow;

        var due = await db.Outbox
            .Where(o => o.Status == OutboxStatus.Pending && o.NextAttemptUtc <= now)
            .OrderBy(o => o.Id)
            .Take(20)
            .ToListAsync(ct);

        foreach (var row in due)
        {
            try
            {
                var payload = Templates.Deserialize(row.PayloadJson);
                if (row.Channel == OutboxChannel.Email)
                    await email.SendAsync(Templates.Email(row.Recipient, payload), ct);
                else
                    await teams.SendAsync(Templates.TeamsCard(payload), ct);

                row.Status = OutboxStatus.Sent;
                row.SentUtc = clock.UtcNow;
                row.LastError = null;
                log.LogInformation("Notification sent: {Channel} {Template} for {Recipient}", row.Channel, row.Template, row.Recipient);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                row.Attempts++;
                // Include the inner cause (e.g. "connection was closed") so the Notifications page explains the failure.
                var error = ex.InnerException is { } inner ? $"{ex.Message} {inner.Message}" : ex.Message;
                row.LastError = error.Length > 500 ? error[..500] : error;
                if (row.Attempts >= MaxAttempts)
                {
                    row.Status = OutboxStatus.Failed;
                    log.LogError(ex, "Notification {Id} ({Key}) failed after {Attempts} attempts", row.Id, row.DedupKey, row.Attempts);
                }
                else
                {
                    row.NextAttemptUtc = clock.UtcNow + Backoff[row.Attempts - 1];
                    log.LogWarning(ex, "Notification {Id} failed, attempt {Attempts}; retrying", row.Id, row.Attempts);
                }
            }
            await db.SaveChangesAsync(ct);
        }

        return due.Count;
    }
}

public sealed class OutboxWorker(OutboxDispatcher dispatcher, ILogger<OutboxWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await dispatcher.DispatchOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Outbox dispatch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
