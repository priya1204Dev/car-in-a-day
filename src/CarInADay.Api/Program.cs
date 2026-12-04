using System.Text.Json.Serialization;
using CarInADay.Api;
using CarInADay.Api.Auth;
using CarInADay.Api.Endpoints;
using CarInADay.Infrastructure;
using CarInADay.Infrastructure.Attachments;
using CarInADay.Infrastructure.Data;
using CarInADay.Infrastructure.Logging;
using CarInADay.Infrastructure.Notifications;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Logging.AddCarFileLog(builder.Configuration, builder.Environment.ContentRootPath); // daily file in <repo>/logs
builder.Services.AddProblemDetails();
// Exception-handling middleware (app.UseExceptionHandler) runs these in order:
// known rule failures become 400/403/409/413, anything else is logged and becomes a safe 500.
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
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

// Rate limits: per user on /api, tighter on uploads and sign-in (see RateLimits.cs).
builder.Services.AddCarRateLimits(builder.Configuration);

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
