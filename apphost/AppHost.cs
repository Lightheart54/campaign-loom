// Describes what Fractal Stories is made of. "aspire run" starts it all and opens a dashboard with logs and health.
var builder = DistributedApplication.CreateBuilder(args);

// Only this PC can reach it: there is no sign-in yet, and campaigns hold GM secrets.
builder.AddDotnetProject("studio", "../app/FractalStories.csproj")
    .WithHttpHealthCheck("/health");

builder.Build().Run();
