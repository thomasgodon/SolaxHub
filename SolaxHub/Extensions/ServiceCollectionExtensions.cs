using SolaxHub.Application;
using SolaxHub.Application.Common;
using SolaxHub.Infrastructure;
using SolaxHub.Workers;

namespace SolaxHub.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSolaxHub(this IServiceCollection services, IConfiguration configuration)
        => services
            // The version the build stamped into this (the host) assembly.
            .AddSingleton(HubVersion.FromAssembly(typeof(ServiceCollectionExtensions).Assembly))
            .AddApplication(configuration)
            .AddInfrastructure(configuration)
            .AddHostedService<InverterPollingWorker>()
            .AddHostedService<ConsoleCommandWorker>();
}
