using System.Net;
using System.Net.Http.Json;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Notifications;

/// <summary>Each test class gets its own database, so outbox counts are exact.</summary>
public sealed class NotificationTests : IDisposable
{
    private readonly CarApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<List<OutboxMessage>> Outbox()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CarDbContext>().Outbox.AsNoTracking().OrderBy(o => o.Id).ToListAsync();
    }

    private Task<int> Dispatch() => _factory.Services.GetRequiredService<OutboxDispatcher>().DispatchOnceAsync();

    private Task<ReminderResult> Reminders(DateTime plantNow) => _factory.Services.GetRequiredService<ReminderJob>().RunAsync(plantNow);

    [Fact, Trait("Req", "NOT-01"), Trait("Req", "NOT-02")]
    public async Task Opening_emails_owner_and_approver_and_posts_a_teams_card()
    {
        var s = await Scenario.CreateAsync(_factory, "a");
        var car = await s.CarAtAsync(CarStatus.Open);

        var rows = await Outbox();
        Assert.Equal(["approver-a@acme.test", "owner-a@acme.test"], rows.Where(r => r.Channel == OutboxChannel.Email).Select(r => r.Recipient).Order());
        Assert.Single(rows, r => r.Channel == OutboxChannel.Teams);
        Assert.All(rows, r => Assert.Equal("opened", r.Template));
        Assert.Contains(car.Number, rows[0].PayloadJson);
    }

    [Fact, Trait("Req", "NOT-01"), Trait("Req", "NOT-02")]
    public async Task Each_event_goes_to_the_right_people()
    {
        var s = await Scenario.CreateAsync(_factory, "b");
        var car = await s.CarAtAsync(CarStatus.Verification);
        car = await s.MoveOkAsync(s.Approver, car, TransitionCode.T7, comment: "Need more evidence");
        car = await s.MoveOkAsync(s.Owner, car, TransitionCode.T5);
        await s.MoveOkAsync(s.Approver, car, TransitionCode.T6);

        var rows = await Outbox();
        string[] To(string template, OutboxChannel channel = OutboxChannel.Email) =>
            rows.Where(r => r.Template == template && r.Channel == channel).Select(r => r.Recipient).Order().ToArray();

        Assert.Equal(["approver-b@acme.test", "approver-b@acme.test"], To("verification"));
        Assert.Equal(["owner-b@acme.test"], To("rejected"));
        Assert.Equal(["initiator-b@acme.test", "owner-b@acme.test"], To("closed"));
        Assert.Single(To("closed", OutboxChannel.Teams));
        Assert.Empty(To("rejected", OutboxChannel.Teams));
        Assert.Empty(To("verification", OutboxChannel.Teams));
    }

    [Fact, Trait("Req", "NOT-01")]
    public async Task Cancel_and_reassign_notify_the_right_people()
    {
        var s = await Scenario.CreateAsync(_factory, "c");
        var car = await s.CarAtAsync(CarStatus.Open);
        var other = await _factory.CreateUserAsync("owner-c2", CarRoles.Owner);
        var r = await s.Approver.PostAsJsonAsync($"/api/cars/{car.Id}/reassign", new Contracts.ReassignRequest(car.Version, other, null), Scenario.Json);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        await s.MoveOkAsync(s.Approver, await s.GetAsync(s.Approver, car.Id), TransitionCode.T8, comment: "Duplicate");

        var rows = await Outbox();
        Assert.Equal(["owner-c2@acme.test"], rows.Where(x => x.Template == "reassigned").Select(x => x.Recipient));
        Assert.Equal(["initiator-c@acme.test", "owner-c2@acme.test"],
            rows.Where(x => x.Template == "cancelled" && x.Channel == OutboxChannel.Email).Select(x => x.Recipient).Order());
        Assert.Single(rows, x => x.Template == "cancelled" && x.Channel == OutboxChannel.Teams);
    }

    [Fact, Trait("Req", "NOT-05")]
    public async Task Owner_who_is_also_approver_gets_one_email()
    {
        var s = await Scenario.CreateAsync(_factory, "d");
        var car = await s.CarAtAsync(CarStatus.Open, s.NewCar() with { OwnerId = s.ApproverId });

        var emails = (await Outbox()).Where(r => r.Channel == OutboxChannel.Email).ToList();
        Assert.Single(emails);
        Assert.Equal("approver-d@acme.test", emails[0].Recipient);
    }

    [Fact, Trait("Req", "NOT-05")]
    public async Task Same_reminder_run_twice_writes_one_row()
    {
        var s = await Scenario.CreateAsync(_factory, "e");
        await s.CarAtAsync(CarStatus.Open, s.NewCar(due: s.Today.AddDays(3)));

        await Reminders(s.Today.ToDateTime(new TimeOnly(9, 0)));
        await Reminders(s.Today.ToDateTime(new TimeOnly(10, 0)));

        Assert.Single(await Outbox(), r => r.Template == "duesoon");
    }

    [Fact, Trait("Req", "NOT-06")]
    public async Task Every_email_is_redirected_to_the_test_mailbox()
    {
        var s = await Scenario.CreateAsync(_factory, "f");
        await s.CarAtAsync(CarStatus.Open);
        await Dispatch();

        Assert.Equal(2, _factory.Email.Sent.Count);
        Assert.All(_factory.Email.Sent, m => Assert.Equal(CarApiFactory.TestMailbox, m.To));
        Assert.Contains(_factory.Email.Sent, m => m.Subject.StartsWith("[to owner-f@acme.test]"));
        Assert.Contains(_factory.Email.Sent, m => m.Subject.StartsWith("[to approver-f@acme.test]"));
        Assert.Single(_factory.Teams.Sent);
        Assert.All(await Outbox(), r => Assert.Equal(OutboxStatus.Sent, r.Status));
    }

    [Fact, Trait("Req", "NOT-03")]
    public async Task Long_text_never_appears_in_any_payload_email_or_card()
    {
        var s = await Scenario.CreateAsync(_factory, "g");
        var secret = "SECRET-DESCRIPTION-" + new string('x', 3980);
        var car = await s.CarAtAsync(CarStatus.Verification, s.NewCar(description: secret));
        await s.MoveOkAsync(s.Approver, car, TransitionCode.T7, comment: "SECRET-COMMENT " + new string('y', 3000));
        await Dispatch();

        var everything = string.Join("\n", (await Outbox()).Select(r => r.PayloadJson)
            .Concat(_factory.Email.Sent.Select(m => m.Subject + m.HtmlBody))
            .Concat(_factory.Teams.Sent));
        Assert.DoesNotContain("SECRET-DESCRIPTION", everything);
        Assert.DoesNotContain("SECRET-COMMENT", everything);
        Assert.DoesNotContain("Wire feed speed drift", everything); // root cause
        Assert.Contains(car.Number, everything);
    }

    [Fact, Trait("Req", "NOT-03")]
    public void Titles_are_html_encoded_and_json_escaped()
    {
        var p = new NotificationPayload("CAR-2026-0021", "<script>alert(1)</script> \"quoted\"", "High", "Open", "2026-12-20", "CAR opened", "https://localhost/cars/1");
        var email = Templates.Email("owner-1@acme.test", p);
        Assert.DoesNotContain("<script>", email.HtmlBody);
        Assert.Contains("&lt;script&gt;", email.HtmlBody);

        // The card is valid JSON and the title comes back exactly as typed, so it was escaped, not injected.
        var card = System.Text.Json.JsonDocument.Parse(Templates.TeamsCard(p));
        Assert.Contains(p.Title, Strings(card.RootElement));
    }

    private static IEnumerable<string> Strings(System.Text.Json.JsonElement e) => e.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => [e.GetString()!],
        System.Text.Json.JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value)),
        System.Text.Json.JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings),
        _ => [],
    };

    [Fact, Trait("Req", "NOT-04")]
    public async Task A_failing_sender_never_blocks_the_action_and_is_retried_then_failed()
    {
        var s = await Scenario.CreateAsync(_factory, "h");
        _factory.Email.FailWith = new InvalidOperationException("mail server down");

        var car = await s.CarAtAsync(CarStatus.Open); // the action still succeeds
        Assert.Equal(CarStatus.Open, car.Status);

        await Dispatch();
        var row = (await Outbox()).First(r => r.Channel == OutboxChannel.Email);
        Assert.Equal(1, row.Attempts);
        Assert.Equal(OutboxStatus.Pending, row.Status);
        Assert.Equal("mail server down", row.LastError);

        // Not retried before the backoff time.
        await Dispatch();
        Assert.Equal(1, (await Outbox()).First(r => r.Id == row.Id).Attempts);

        foreach (var wait in new[] { 30, 120, 600, 3600 })
        {
            _factory.Clock.Advance(TimeSpan.FromSeconds(wait));
            await Dispatch();
        }

        row = (await Outbox()).First(r => r.Id == row.Id);
        Assert.Equal(OutboxDispatcher.MaxAttempts, row.Attempts);
        Assert.Equal(OutboxStatus.Failed, row.Status);
        Assert.Single(_factory.Teams.Sent); // Teams was unaffected
    }

    [Fact, Trait("Req", "NOT-07")]
    public async Task Due_soon_reminder_goes_to_the_owner_three_days_before()
    {
        var s = await Scenario.CreateAsync(_factory, "i");
        var due = s.Today.AddDays(5);
        await s.CarAtAsync(CarStatus.Open, s.NewCar(due: due));

        await Reminders(due.AddDays(-4).ToDateTime(new TimeOnly(9, 0)));
        Assert.DoesNotContain(await Outbox(), r => r.Template == "duesoon");

        await Reminders(due.AddDays(-3).ToDateTime(new TimeOnly(9, 0)));
        await Reminders(due.AddDays(-2).ToDateTime(new TimeOnly(9, 0)));
        var reminder = Assert.Single(await Outbox(), r => r.Template == "duesoon");
        Assert.Equal("owner-i@acme.test", reminder.Recipient);
    }

    [Fact, Trait("Req", "NOT-08")]
    public async Task Overdue_reminder_starts_at_0700_plant_time_the_day_after_the_due_date()
    {
        var s = await Scenario.CreateAsync(_factory, "j");
        var due = s.Today;
        await s.CarAtAsync(CarStatus.Open, s.NewCar(due: due, severity: Severity.Low));

        await Reminders(due.ToDateTime(new TimeOnly(23, 0)));            // due today: not overdue
        await Reminders(due.AddDays(1).ToDateTime(new TimeOnly(6, 59))); // next day, before 07:00
        Assert.DoesNotContain(await Outbox(), r => r.Template is "overdue" or "digest");

        var result = await Reminders(due.AddDays(1).ToDateTime(new TimeOnly(7, 0)));
        Assert.Equal(1, result.Overdue);
        Assert.True(result.Digest);
        var rows = await Outbox();
        Assert.Equal(["owner-j@acme.test"], rows.Where(r => r.Template == "overdue").Select(r => r.Recipient)); // Low: owner only
        Assert.Single(rows, r => r.Template == "digest" && r.Channel == OutboxChannel.Teams);

        // Later the same day: nothing new. Next day: a new reminder and a new digest.
        await Reminders(due.AddDays(1).ToDateTime(new TimeOnly(15, 0)));
        Assert.Single(await Outbox(), r => r.Template == "digest");
        await Reminders(due.AddDays(2).ToDateTime(new TimeOnly(7, 0)));
        Assert.Equal(2, (await Outbox()).Count(r => r.Template == "digest"));
    }

    [Fact, Trait("Req", "NOT-08")]
    public async Task Overdue_high_or_critical_also_goes_to_the_approver()
    {
        var s = await Scenario.CreateAsync(_factory, "k");
        await s.CarAtAsync(CarStatus.Open, s.NewCar(due: s.Today, severity: Severity.Critical));

        await Reminders(s.Today.AddDays(1).ToDateTime(new TimeOnly(7, 30)));

        Assert.Equal(["approver-k@acme.test", "owner-k@acme.test"],
            (await Outbox()).Where(r => r.Template == "overdue").Select(r => r.Recipient).Order());
    }
}

/// <summary>Fail safe (G5): outside Production the app refuses to start without a test mailbox.</summary>
public sealed class RedirectStartupTests
{
    private sealed class NoMailboxFactory : CarApiFactory
    {
        protected override void ExtraSettings(IWebHostBuilder builder) =>
            builder.UseSetting("Notifications:TestMailbox", "");
    }

    [Fact, Trait("Req", "NOT-06")]
    public void Startup_fails_without_a_redirect_address()
    {
        using var factory = new NoMailboxFactory();
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("TestMailbox", ex.ToString());
    }

    [Fact, Trait("Req", "NOT-06")]
    public async Task Redirect_replaces_the_recipient_and_names_it_in_the_subject()
    {
        var inner = new FakeEmailSender();
        var sender = new RedirectingEmailSender(inner, "test-mailbox@acme.test");
        await sender.SendAsync(new EmailMessage("owner-1@acme.test", "CAR opened", "<p>x</p>"), default);

        var sent = Assert.Single(inner.Sent);
        Assert.Equal("test-mailbox@acme.test", sent.To);
        Assert.Equal("[to owner-1@acme.test] CAR opened", sent.Subject);
    }
}
