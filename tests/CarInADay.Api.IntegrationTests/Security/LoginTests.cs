using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CarInADay.Api.Contracts;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;

namespace CarInADay.Api.IntegrationTests.Security;

public sealed class LoginTests(CarApiFactory factory) : IClassFixture<CarApiFactory>
{
    private async Task<HttpResponseMessage> Login(string user, string password)
    {
        using var client = factory.CreateClient();
        return await client.PostAsJsonAsync("/auth/login", new LoginRequest(user, password));
    }

    [Fact, Trait("Req", "SEC-01")]
    public async Task Login_issues_a_token_that_works_on_the_api()
    {
        await factory.CreateUserAsync("login-owner", CarRoles.Owner);
        var response = await Login("login-owner@acme.test", CarApiFactory.Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Equal([CarRoles.Owner], body.Roles);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cars")).StatusCode);
    }

    [Fact, Trait("Req", "SEC-01")]
    public async Task Wrong_password_or_unknown_user_gets_401()
    {
        await factory.CreateUserAsync("login-wrong", CarRoles.Initiator);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("login-wrong@acme.test", "not-the-password")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("nobody@acme.test", "whatever")).StatusCode);
    }

    [Fact, Trait("Req", "SEC-01")]
    public async Task Account_locks_after_five_failures()
    {
        await factory.CreateUserAsync("login-lock", CarRoles.Initiator);
        for (var i = 0; i < 5; i++) await Login("login-lock@acme.test", "wrong");

        var response = await Login("login-lock@acme.test", CarApiFactory.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("locked", await Scenario.ProblemTitle(response));
    }

    [Fact, Trait("Req", "SEC-02")]
    public async Task Signed_in_user_with_no_car_role_gets_403()
    {
        await factory.CreateUserAsync("login-norole");
        var body = (await (await Login("login-norole@acme.test", CarApiFactory.Password)).Content.ReadFromJsonAsync<LoginResponse>())!;

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/cars")).StatusCode);
    }
}
