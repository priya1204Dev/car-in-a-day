using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;

namespace CarInADay.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Test host with a fresh SQLite file and attachment folder per factory, a controllable clock,
/// and fake email and Teams senders that record calls. No test ever sends anything live.
/// The signing key is random per run, so no key is stored in the repo (SEC-05).
/// </summary>
public class CarApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "car-in-a-day-local";
    public const string Audience = "car-in-a-day-local";
    public const string TestMailbox = "test-mailbox@acme.test";
    public const string Password = "Synthetic-Pa55word!";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "car-tests", Guid.NewGuid().ToString("N"));

    public byte[] SigningKey { get; } = RandomNumberGenerator.GetBytes(32);
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public FakeEmailSender Email { get; } = new();
    public FakeTeamsSender Teams { get; } = new();
    public string AttachmentFolder => Path.Combine(_folder, "attachments");

    protected virtual void ExtraSettings(IWebHostBuilder builder) { }

    /// <summary>False keeps the app's real email transport (e.g. SMTP to a pickup folder).</summary>
    protected virtual bool UseFakeEmail => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_folder);
        builder.UseEnvironment("Development");
        builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(SigningKey));
        builder.UseSetting("ConnectionStrings:Cars", $"Data Source={Path.Combine(_folder, "cars.db")};Pooling=False");
        builder.UseSetting("Attachments:Path", AttachmentFolder);
        builder.UseSetting("Notifications:TestMailbox", TestMailbox);
        builder.UseSetting("Notifications:RunBackgroundJobs", "false");
        builder.UseSetting("Logging:File:Path", Path.Combine(_folder, "logs"));
        ExtraSettings(builder);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            if (UseFakeEmail) services.AddKeyedSingleton<IEmailSender>(NotificationSetup.Transport, Email);
            services.AddSingleton<ITeamsSender>(Teams);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Create a synthetic user with roles and return its id.</summary>
    public async Task<string> CreateUserAsync(string alias, params string[] roles)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var email = $"{alias}@acme.test";
        var user = new AppUser { UserName = email, Email = email };
        var result = await users.CreateAsync(user, Password);
        if (!result.Succeeded) throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        foreach (var role in roles) await users.AddToRoleAsync(user, role);
        return user.Id;
    }

    /// <summary>A client that sends a real JWT for the given user.</summary>
    public HttpClient ClientFor(string userId, params string[] roles)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(roles, userId));
        return client;
    }

    /// <summary>Mint a real JWT for a synthetic user with the given roles.</summary>
    public string Token(
        string[] roles,
        string userId = "test-user",
        string? issuer = null,
        string? audience = null,
        DateTime? expiresUtc = null,
        byte[]? key = null)
    {
        var claims = new List<Claim>
        {
            new("sub", userId),
            new("name", $"{userId}@acme.test"),
            new("email", $"{userId}@acme.test"),
            new("jti", Guid.NewGuid().ToString()),
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var expires = expiresUtc ?? DateTime.UtcNow.AddMinutes(15);
        var token = new JwtSecurityToken(
            issuer ?? Issuer,
            audience ?? Audience,
            claims,
            notBefore: expires.AddMinutes(-30),
            expires: expires,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(key ?? SigningKey), SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public sealed class FakeEmailSender : IEmailSender
{
    public List<EmailMessage> Sent { get; } = [];
    public Exception? FailWith { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (FailWith is not null) throw FailWith;
        lock (Sent) Sent.Add(message);
        return Task.CompletedTask;
    }
}

public sealed class FakeTeamsSender : ITeamsSender
{
    public List<string> Sent { get; } = [];

    public Task SendAsync(string cardJson, CancellationToken ct)
    {
        lock (Sent) Sent.Add(cardJson);
        return Task.CompletedTask;
    }
}
