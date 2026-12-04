using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using CarInADay.Api;
using CarInADay.Api.Auth;
using CarInADay.Api.Endpoints;
using CarInADay.Infrastructure;
using CarInADay.Infrastructure.Attachments;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<BearerSchemeTransformer>());
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = AttachmentRules.MaxRequestBytes);

builder.AddCarAuth();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentActor, HttpCurrentActor>();
builder.Services.AddSingleton<TokenService>();

builder.Services.AddCarData(builder.Configuration);
builder.Services.AddCarNotifications(builder.Configuration, builder.Environment.IsProduction());
builder.Services.AddSingleton<IAttachmentStore, LocalAttachmentStore>();

// Login is rate-limited per client address.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.LoginRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

await DataSetup.InitializeDatabaseAsync(app.Services);

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();

if (app.Environment.IsDevelopment())
{
    // Swagger UI at /swagger (Development only). The page itself is public; every /api call it makes
    // still needs a bearer token from POST /auth/login, entered with the Authorize button.
    app.UseSwaggerUI(o =>
    {
        o.SwaggerEndpoint("/openapi/v1.json", "CAR in a Day API");
        o.DocumentTitle = "CAR in a Day API";
        o.EnablePersistAuthorization();
    });
}
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapDefaultEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}
app.MapCarInADayEndpoints();

app.Run();

public partial class Program;
