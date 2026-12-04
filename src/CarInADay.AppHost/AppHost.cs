var builder = DistributedApplication.CreateBuilder(args);

var api = builder.AddDotnetProject("api", "../CarInADay.Api/CarInADay.Api.csproj");

// The Angular app (web/) on https://localhost:4200; its dev proxy sends /api and /auth to the API.
builder.AddExecutable("web", OperatingSystem.IsWindows() ? "npm.cmd" : "npm", "../../web", "start")
    .WaitFor(api);

builder.Build().Run();
