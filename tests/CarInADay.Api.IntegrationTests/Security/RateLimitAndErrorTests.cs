using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CarInADay.Api.Contracts;
using CarInADay.Api.IntegrationTests.Attachments;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using CarInADay.Infrastructure.Attachments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Security;

public sealed class RateLimitTests
{
    private sealed class TightLimits : CarApiFactory
    {
        protected override void ExtraSettings(IWebHostBuilder builder)
        {
            builder.UseSetting("RateLimits:ApiPerMinute", "3");
            builder.UseSetting("RateLimits:LoginPerMinute", "2");
        }
    }

    [Fact, Trait("Req", "SEC-01")]
    public async Task Api_calls_over_the_limit_get_429_with_retry_after()
    {
        using var factory = new TightLimits();
        using var client = factory.ClientFor("rate-user", CarRoles.Approver);

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cars")).StatusCode);

        var limited = await client.GetAsync("/api/cars");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Contains("Too many requests", await Scenario.ProblemTitle(limited));

        // The limit is per user: someone else is not affected, and health is never limited.
        using var other = factory.ClientFor("rate-user-2", CarRoles.Approver);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/cars")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact, Trait("Req", "SEC-01")]
    public async Task Sign_in_attempts_are_limited()
    {
        using var factory = new TightLimits();
        using var client = factory.CreateClient();
        var body = new LoginRequest("nobody@acme.test", "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/login", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/login", body)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/auth/login", body)).StatusCode);
    }
}

public sealed class GlobalErrorTests
{
    /// <summary>A store that fails on read, to cause an unexpected server error on download.</summary>
    private sealed class BrokenStore(IAttachmentStore inner) : IAttachmentStore
    {
        public Task<string> SaveAsync(Stream content, CancellationToken ct) => inner.SaveAsync(content, ct);
        public Stream OpenRead(string storedName) => throw new InvalidOperationException("disk unavailable");
        public void Delete(string storedName) => inner.Delete(storedName);
    }

    private sealed class BrokenStoreFactory : CarApiFactory
    {
        protected override void ExtraSettings(IWebHostBuilder builder) =>
            builder.ConfigureTestServices(s => s.AddSingleton<IAttachmentStore>(sp =>
                new BrokenStore(ActivatorUtilities.CreateInstance<LocalAttachmentStore>(sp))));
    }

    [Fact, Trait("Req", "OPS-01")]
    public async Task Unexpected_errors_become_a_500_problem_with_a_trace_id_and_are_logged()
    {
        using var factory = new BrokenStoreFactory();
        var s = await Scenario.CreateAsync(factory, "err");
        var car = await s.CarAtAsync(CarStatus.Open);
        var info = (await (await AttachmentApiTests.Upload(s.Owner, car.Id, "a.png", AttachmentApiTests.Png()))
            .Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json))!;

        var response = await s.Owner.GetAsync($"/api/cars/{car.Id}/attachments/{info.Id}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.StartsWith("Something went wrong", problem.GetProperty("title").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
        Assert.DoesNotContain("   at ", problem.GetRawText()); // no stack trace in the response

        var logs = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(factory.AttachmentFolder)!, "logs"), "*.log");
        var text = string.Concat(logs.Select(File.ReadAllText));
        Assert.Contains("Unhandled error on GET", text);
        Assert.Contains("disk unavailable", text);
    }

    [Fact, Trait("Req", "OPS-01")]
    public async Task Every_audited_change_is_written_to_the_log_file()
    {
        using var factory = new CarApiFactory();
        var s = await Scenario.CreateAsync(factory, "log");
        var car = await s.CarAtAsync(CarStatus.Open);

        var folder = Path.Combine(Path.GetDirectoryName(factory.AttachmentFolder)!, "logs");
        var text = string.Concat(Directory.GetFiles(folder, "*.log").Select(File.ReadAllText));
        Assert.Contains($"CAR {car.Number} Transition Draft -> Open", text);
        Assert.DoesNotContain(CarApiFactory.Password, text); // never log passwords
    }
}
