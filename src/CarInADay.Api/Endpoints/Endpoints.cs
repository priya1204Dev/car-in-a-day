using CarInADay.Api.Auth;

namespace CarInADay.Api.Endpoints;

/// <summary>
/// Route map for the whole API. Every /api route sits in a group that needs a CAR role (G1);
/// ownership checks happen in the domain (SEC-04). Only /auth/*, /health and /alive are anonymous.
/// </summary>
public static class Endpoints
{
    public static WebApplication MapCarInADayEndpoints(this WebApplication app)
    {
        app.MapAuthEndpoints();

        var api = app.MapGroup("/api").RequireAuthorization(CarPolicies.CarAny);
        api.MapCarEndpoints();
        api.MapAttachmentEndpoints();

        if (app.Environment.IsDevelopment())
        {
            api.MapDevEndpoints();
        }

        return app;
    }

    public const string ReloadMessage = "This CAR was changed by someone else. Reload to see the latest version.";

    public static IResult Problem(int status, string title, string? detail = null) =>
        TypedResults.Problem(statusCode: status, title: title, detail: detail);
}
