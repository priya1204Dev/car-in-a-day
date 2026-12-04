using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CarInADay.Api.Auth;

/// <summary>Issues HS256 access tokens: sub, name, email, one role claim per CAR role, jti, iat, exp.</summary>
public sealed class TokenService(IOptions<JwtOptions> options, TimeProvider time)
{
    public (string Token, DateTime ExpiresUtc) Create(AppUser user, IEnumerable<string> roles)
    {
        var jwt = options.Value;
        var now = time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(jwt.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new("sub", user.Id),
            new("name", user.UserName ?? user.Id),
            new("email", user.Email ?? ""),
            new("jti", Guid.NewGuid().ToString()),
            new("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };
        claims.AddRange(roles.Where(r => CarRoles.All.Contains(r)).Select(r => new Claim("role", r)));

        var token = new JwtSecurityToken(
            jwt.Issuer,
            jwt.Audience,
            claims,
            notBefore: now,
            expires: expires,
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(jwt.KeyBytes()), SecurityAlgorithms.HmacSha256));

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

/// <summary>The signed-in user, read from the validated token only.</summary>
public sealed class HttpCurrentActor(IHttpContextAccessor http) : ICurrentActor
{
    public string? UserId => http.HttpContext?.User.FindFirst("sub")?.Value;
}

public static class ClaimsExtensions
{
    public static CarActor ToActor(this ClaimsPrincipal user) => new(
        user.FindFirst("sub")?.Value ?? throw new UnauthorizedAccessException(),
        user.FindAll("role").Select(c => c.Value).ToArray());
}
