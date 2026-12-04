using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInADay.Infrastructure.Notifications;

public static class NotificationSetup
{
    /// <summary>Keyed service name of the real email sender, which the redirect wraps. Tests replace it with a fake.</summary>
    public const string Transport = "transport";

    public static IServiceCollection AddCarNotifications(this IServiceCollection services, IConfiguration config, bool isProduction)
    {
        var options = config.GetSection(NotificationOptions.Section).Get<NotificationOptions>() ?? new();
        if (string.IsNullOrWhiteSpace(options.SenderAddress)) options.SenderAddress = new NotificationOptions().SenderAddress;

        // Fail safe (G5): outside Production the app refuses to start without a test mailbox.
        if (!isProduction && string.IsNullOrWhiteSpace(options.TestMailbox))
        {
            throw new InvalidOperationException(
                "Notifications:TestMailbox must be set outside Production so no real person receives email. See README.");
        }

        services.Configure<NotificationOptions>(config.GetSection(NotificationOptions.Section));

        // Real sender: ACS if configured, else SMTP if configured, else the log.
        services.AddKeyedSingleton<IEmailSender>(Transport, (sp, _) =>
            !string.IsNullOrWhiteSpace(options.AcsConnectionString)
                ? new AcsEmailSender(options.AcsConnectionString, options.SenderAddress)
            : !string.IsNullOrWhiteSpace(options.Smtp.Host) || !string.IsNullOrWhiteSpace(options.Smtp.PickupDirectory)
                ? new SmtpEmailSender(options.Smtp, options.SenderAddress)
            : ActivatorUtilities.CreateInstance<LoggingEmailSender>(sp));

        services.AddSingleton<IEmailSender>(sp =>
        {
            var transport = sp.GetRequiredKeyedService<IEmailSender>(Transport);
            return isProduction ? transport : new RedirectingEmailSender(transport, options.TestMailbox);
        });

        services.AddHttpClient(nameof(WebhookTeamsSender));
        services.AddSingleton<ITeamsSender>(sp =>
            string.IsNullOrWhiteSpace(options.TeamsWebhookUrl)
                ? ActivatorUtilities.CreateInstance<LoggingTeamsSender>(sp)
                : new WebhookTeamsSender(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(WebhookTeamsSender)),
                    options.TeamsWebhookUrl));

        services.AddScoped<OutboxWriter>();
        services.AddSingleton<OutboxDispatcher>();
        services.AddSingleton<ReminderJob>();

        if (options.RunBackgroundJobs)
        {
            services.AddHostedService<OutboxWorker>();
            services.AddHostedService<ReminderWorker>();
        }

        return services;
    }
}
