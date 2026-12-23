using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SolaxHub.Application.Common;
using SolaxHub.Application.Dashboard;
using SolaxHub.Application.Dashboard.Options;
using SolaxHub.Application.Health;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.PowerControl;
using SolaxHub.Application.Status;

namespace SolaxHub.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMediatR(m => m.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        // One failing output must never stop another. Replace (not TryAdd) so this publisher wins
        // whichever AddMediatR call ran first.
        services.Replace(ServiceDescriptor.Singleton<INotificationPublisher, IsolatingNotificationPublisher>());

        services.AddSingleton<IInverterStateService, InverterStateService>();
        services.AddSingleton<IPowerControlStateService, PowerControlStateService>();
        services.Configure<InverterOptions>(configuration.GetSection(nameof(InverterOptions)));

        // Dashboard
        services.Configure<DashboardOptions>(configuration.GetSection(nameof(DashboardOptions)));
        services.AddSingleton<IInverterSnapshotBroadcaster, InverterSnapshotBroadcaster>();

        // What the poll loop last found out about the inverter; the outputs register their own status.
        services.AddSingleton<ISourceStatus, SourceStatus>();

        // Whether the poll loop itself still moves (GET /health).
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<HubHeartbeat>();

        return services;
    }
}
