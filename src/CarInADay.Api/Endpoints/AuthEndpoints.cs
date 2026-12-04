using CarInADay.Api.Auth;
using CarInADay.Api.Contracts;
using CarInADay.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;

namespace CarInADay.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        // Sign-in sits outside /api (SEC-01). No self-registration: users come from the car-admin CLI.
        app.MapPost("/auth/login", Login)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Login)
            .WithTags("Auth");
    }

    private static async Task<IResult> Login(LoginRequest request, UserManager<AppUser> users, TokenService tokens, ILoggerFactory logs)
    {
        var log = logs.CreateLogger("CarInADay.Auth");
        var invalid = Endpoints.Problem(StatusCodes.Status401Unauthorized, "Invalid user name or password.");
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password)) return invalid;

        var user = await users.FindByNameAsync(request.UserName) ?? await users.FindByEmailAsync(request.UserName);
        if (user is null)
        {
            log.LogWarning("Sign-in failed: unknown user {UserName}", request.UserName);
            return invalid;
        }

        if (await users.IsLockedOutAsync(user))
        {
            log.LogWarning("Sign-in refused: {UserName} is locked out", request.UserName);
            return Endpoints.Problem(StatusCodes.Status401Unauthorized, "Account locked after too many attempts. Try again in a few minutes.");
        }

        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            log.LogWarning("Sign-in failed: wrong password for {UserName}", request.UserName);
            return invalid;
        }

        await users.ResetAccessFailedCountAsync(user);
        var roles = (await users.GetRolesAsync(user)).ToArray();
        var (token, expires) = tokens.Create(user, roles);
        log.LogInformation("Signed in: {Email} with roles {Roles}", user.Email, string.Join(",", roles));
        return TypedResults.Ok(new LoginResponse(token, expires, user.Id, user.Email ?? "", roles));
    }
}
