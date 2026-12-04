using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Security;

/// <summary>
/// G1 proof. Routes are read from the app's endpoint data source, so a new /api endpoint
/// is covered automatically without editing this test.
/// </summary>
public sealed class EndpointSecurityTests(CarApiFactory factory) : IClassFixture<CarApiFactory>
{
    public static TheoryData<string, string> ApiRoutes()
    {
        using var f = new CarApiFactory();
        var data = new TheoryData<string, string>();
        foreach (var (method, path) in Enumerate(f))
        {
            data.Add(method, path);
        }
        return data;
    }

    private static IEnumerable<(string Method, string Path)> Enumerate(CarApiFactory f)
    {
        var sources = f.Services.GetServices<EndpointDataSource>();
        foreach (var endpoint in sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>())
        {
            var pattern = endpoint.RoutePattern.RawText ?? "";
            if (!pattern.TrimStart('/').StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            foreach (var method in methods)
            {
                yield return (method, ToConcretePath(pattern));
            }
        }
    }

    private static string ToConcretePath(string pattern)
    {
        var path = "/" + pattern.TrimStart('/');
        path = System.Text.RegularExpressions.Regex.Replace(path, @"\{(\w+):guid\}", Guid.Empty.ToString());
        path = System.Text.RegularExpressions.Regex.Replace(path, @"\{\w+(:\w+)?\}", "1");
        return path;
    }

    [Fact, Trait("Req", "SEC-01")]
    public void Api_has_routes_to_check()
    {
        Assert.NotEmpty(Enumerate(factory));
    }

    [Theory, Trait("Req", "SEC-01")]
    [MemberData(nameof(ApiRoutes))]
    public async Task Anonymous_call_gets_401(string method, string path)
    {
        var response = await Send(method, path, token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory, Trait("Req", "SEC-02")]
    [MemberData(nameof(ApiRoutes))]
    public async Task Signed_in_with_no_car_role_gets_403(string method, string path)
    {
        var response = await Send(method, path, factory.Token(roles: []));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory, Trait("Req", "SEC-03")]
    [MemberData(nameof(ApiRoutes))]
    public async Task Approver_passes_the_role_check(string method, string path)
    {
        var response = await Send(method, path, factory.Token([CarRoles.Approver]));
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    public static TheoryData<string> BadTokenKinds() =>
        ["expired", "wrong-issuer", "wrong-audience", "wrong-key", "tampered", "alg-none", "garbage"];

    [Theory, Trait("Req", "SEC-01")]
    [MemberData(nameof(BadTokenKinds))]
    public async Task Invalid_token_gets_401(string kind)
    {
        string[] roles = [CarRoles.Approver];
        var token = kind switch
        {
            "expired" => factory.Token(roles, expiresUtc: DateTime.UtcNow.AddMinutes(-5)),
            "wrong-issuer" => factory.Token(roles, issuer: "someone-else"),
            "wrong-audience" => factory.Token(roles, audience: "someone-else"),
            "wrong-key" => factory.Token(roles, key: RandomNumberGenerator.GetBytes(32)),
            "tampered" => Tamper(factory.Token(roles)),
            "alg-none" => AlgNone(),
            _ => "not-a-jwt",
        };

        var response = await Send("GET", "/api/cars", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory, Trait("Req", "OPS-01")]
    [InlineData("/health")]
    [InlineData("/alive")]
    public async Task Health_answers_without_sign_in(string path)
    {
        var response = await Send("GET", path, token: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpResponseMessage> Send(string method, string path, string? token)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }
        return await client.SendAsync(request);
    }

    // Swap the payload for one that claims different roles, keeping the original signature.
    private static string Tamper(string jwt)
    {
        var parts = jwt.Split('.');
        var payload = Base64Url("""{"sub":"x","role":"Car.Approver","iss":"car-in-a-day-local","aud":"car-in-a-day-local","exp":4102444800}""");
        return $"{parts[0]}.{payload}.{parts[2]}";
    }

    private static string AlgNone()
    {
        var header = Base64Url("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64Url("""{"sub":"x","role":"Car.Approver","iss":"car-in-a-day-local","aud":"car-in-a-day-local","exp":4102444800}""");
        return $"{header}.{payload}.";
    }

    private static string Base64Url(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
