using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Notifications;

/// <summary>
/// SMTP sender, checked through .NET's pickup-folder delivery: the message is written as an .eml file
/// exactly as it would be sent, so no SMTP server is needed and nothing leaves the machine.
/// </summary>
public sealed class SmtpEmailTests : IDisposable
{
    private readonly string _pickup = Path.Combine(Path.GetTempPath(), "car-tests", "smtp-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_pickup, recursive: true); } catch (IOException) { }
    }

    private string[] Emails() => Directory.Exists(_pickup)
        ? Directory.GetFiles(_pickup, "*.eml").Select(File.ReadAllText).ToArray()
        : [];

    [Fact, Trait("Req", "NOT-01")]
    public async Task Smtp_sender_writes_an_html_email_from_the_sender_address()
    {
        var sender = new SmtpEmailSender(new SmtpOptions { PickupDirectory = _pickup }, "car-noreply@acme.test");
        await sender.SendAsync(new EmailMessage("owner-1@acme.test", "CAR-2026-0021 CAR opened: Weld porosity", "<p>Open the CAR</p>"), default);

        var eml = Assert.Single(Emails());
        Assert.Contains("To: owner-1@acme.test", eml);
        Assert.Contains("From: car-noreply@acme.test", eml);
        Assert.Contains("Subject: CAR-2026-0021 CAR opened: Weld porosity", eml);
        Assert.Contains("text/html", eml);
    }

    private sealed class SmtpFactory(string pickup) : CarApiFactory
    {
        protected override bool UseFakeEmail => false;

        protected override void ExtraSettings(IWebHostBuilder builder) =>
            builder.UseSetting("Notifications:Smtp:PickupDirectory", pickup);
    }

    [Fact, Trait("Req", "NOT-06")]
    public async Task Opening_a_car_sends_smtp_email_only_to_the_test_mailbox()
    {
        using var factory = new SmtpFactory(_pickup);
        var s = await Scenario.CreateAsync(factory, "smtp");
        await s.CarAtAsync(CarStatus.Open);

        await factory.Services.GetRequiredService<OutboxDispatcher>().DispatchOnceAsync();

        var emails = Emails();
        Assert.Equal(2, emails.Length);
        Assert.All(emails, e => Assert.Contains($"To: {CarApiFactory.TestMailbox}", e));
        Assert.Contains(emails, e => e.Contains("[to owner-smtp@acme.test]"));
        Assert.Contains(emails, e => e.Contains("[to approver-smtp@acme.test]"));
        Assert.DoesNotContain(emails, e => e.Contains("To: owner-smtp@acme.test"));
    }
}
