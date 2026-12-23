using SolaxHub.Application.Dashboard.Options;
using SolaxHub.Dashboard;
using SolaxHub.Extensions;
using SolaxHub.Health;

var builder = WebApplication.CreateBuilder(args);

var dashboardEnabled = builder.Configuration.GetSection(nameof(DashboardOptions)).Get<DashboardOptions>()?.Enabled is true;
var dashboardPort = builder.Configuration.GetSection(nameof(DashboardOptions)).Get<DashboardOptions>()?.Port ?? 8080;

// The image's health check: ask the hub that already runs, and start nothing.
if (HealthProbe.IsRequested(args))
{
    return await HealthProbe.RunAsync(dashboardEnabled, dashboardPort);
}

builder.Services
    .AddSolaxHub(builder.Configuration)
    .AddSolaxHubObservability(builder.Configuration);

builder.Logging.AddSolaxHubLogging(builder.Configuration);

// Bind Kestrel to the dashboard port when enabled; otherwise bind no endpoints so the host
// behaves like the original worker service (no listening port).
builder.WebHost.UseUrls(dashboardEnabled ? $"http://*:{dashboardPort}" : string.Empty);

var app = builder.Build();

if (dashboardEnabled)
{
    app.MapDashboard();
    app.MapHealth();
}

await app.RunAsync();
return 0;
