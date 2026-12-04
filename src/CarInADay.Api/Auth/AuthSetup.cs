using CarInADay.Domain;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CarInADay.Api.Auth;

public static class CarPolicies
{
    public const string CarAny = nameof(CarAny);
    public const string CarInitiate = nameof(CarInitiate);
    public const string CarOwn = nameof(CarOwn);
    public const string CarApprove = nameof(CarApprove);
}

public static class AuthSetup
{
    /// <summary>
    /// JWT bearer validation (SEC-01) plus role policies (SEC-02, SEC-03).
    /// The default and fallback policies both need a CAR role, so any endpoint
    /// without its own policy is locked (G1). Only AllowAnonymous opts out.
    /// </summary>
    public static WebApplicationBuilder AddCarAuth(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<JwtOptions>()
            .Bind(builder.Configuration.GetSection(JwtOptions.Section))
            .Validate(o => o.KeyBytes().Length >= 32,
                "Jwt:SigningKey is missing or shorter than 256 bits. Set it with dotnet user-secrets (see README).")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Issuer) && !string.IsNullOrWhiteSpace(o.Audience),
                "Jwt:Issuer and Jwt:Audience must be set.")
            .ValidateOnStart();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(jwt.KeyBytes()),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "name",
                    RoleClaimType = "role",
                };
            });

        var carAny = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(CarRoles.All)
            .Build();

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(CarPolicies.CarAny, carAny)
            .AddPolicy(CarPolicies.CarInitiate, p => p.RequireAuthenticatedUser().RequireRole(CarRoles.All))
            .AddPolicy(CarPolicies.CarOwn, p => p.RequireAuthenticatedUser().RequireRole(CarRoles.Owner, CarRoles.Approver))
            .AddPolicy(CarPolicies.CarApprove, p => p.RequireAuthenticatedUser().RequireRole(CarRoles.Approver))
            .SetDefaultPolicy(carAny)
            .SetFallbackPolicy(carAny);

        return builder;
    }
}
