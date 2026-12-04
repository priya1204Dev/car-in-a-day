using System.Text;
using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Logging;

namespace CarInADay.Infrastructure.Notifications;

public sealed record EmailMessage(string To, string Subject, string HtmlBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

public interface ITeamsSender
{
    /// <summary>Posts a card to the one configured channel. There is no per-person Teams message.</summary>
    Task SendAsync(string cardJson, CancellationToken ct);
}

/// <summary>
/// Outside Production every email goes to the test mailbox, with the intended
/// recipient shown in the subject (NOT-06, gate G5).
/// </summary>
public sealed class RedirectingEmailSender(IEmailSender inner, string testMailbox) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct) =>
        inner.SendAsync(message with { To = testMailbox, Subject = $"[to {message.To}] {message.Subject}" }, ct);
}

/// <summary>Azure Communication Services Email.</summary>
public sealed class AcsEmailSender(string connectionString, string senderAddress) : IEmailSender
{
    private readonly EmailClient _client = new(connectionString);

    public async Task SendAsync(EmailMessage message, CancellationToken ct) =>
        await _client.SendAsync(WaitUntil.Started, senderAddress, message.To, message.Subject, message.HtmlBody, cancellationToken: ct);
}

public sealed class SmtpOptions
{
    /// <summary>SMTP server, e.g. localhost (Mailpit), smtp.gmail.com, smtp.office365.com. Empty turns SMTP off.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; } = 25;
    /// <summary>STARTTLS/TLS. Turn on for real servers (port 587); off for Mailpit (port 1025).</summary>
    public bool EnableSsl { get; set; }
    /// <summary>Optional. The password goes in user-secrets or an environment variable, never in the repo.</summary>
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>Optional: write .eml files to this folder instead of connecting to a server (used by tests).</summary>
    public string PickupDirectory { get; set; } = "";
}

/// <summary>Plain SMTP: Mailpit locally, or any SMTP relay. Wrapped by the test-mailbox redirect outside Production.</summary>
public sealed class SmtpEmailSender(SmtpOptions smtp, string senderAddress) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        using var mail = new System.Net.Mail.MailMessage(senderAddress, message.To, message.Subject, message.HtmlBody)
        {
            IsBodyHtml = true,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8,
        };

        using var client = new System.Net.Mail.SmtpClient();
        if (!string.IsNullOrWhiteSpace(smtp.PickupDirectory))
        {
            Directory.CreateDirectory(smtp.PickupDirectory);
            client.DeliveryMethod = System.Net.Mail.SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = smtp.PickupDirectory;
        }
        else
        {
            client.Host = smtp.Host;
            client.Port = smtp.Port;
            client.EnableSsl = smtp.EnableSsl;
            if (!string.IsNullOrWhiteSpace(smtp.UserName))
                client.Credentials = new System.Net.NetworkCredential(smtp.UserName, smtp.Password);
        }

        await client.SendMailAsync(mail, ct);
    }
}

/// <summary>Used when neither ACS nor SMTP is configured: the email is written to the log only.</summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> log) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        log.LogInformation("Email (not sent, no ACS or SMTP configured) to {To}: {Subject}", message.To, message.Subject);
        return Task.CompletedTask;
    }
}

/// <summary>Posts to the test channel's Workflows webhook.</summary>
public sealed class WebhookTeamsSender(HttpClient http, string webhookUrl) : ITeamsSender
{
    public async Task SendAsync(string cardJson, CancellationToken ct)
    {
        using var content = new StringContent(cardJson, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(webhookUrl, content, ct);
        response.EnsureSuccessStatusCode();
    }
}

public sealed class LoggingTeamsSender(ILogger<LoggingTeamsSender> log) : ITeamsSender
{
    public Task SendAsync(string cardJson, CancellationToken ct)
    {
        log.LogInformation("Teams card (not posted, no webhook configured): {Length} bytes", cardJson.Length);
        return Task.CompletedTask;
    }
}
