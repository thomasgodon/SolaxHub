using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.Status;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Knx;
using SolaxHub.Infrastructure.Knx.Client;
using SolaxHub.Infrastructure.Knx.Options;
using SolaxHub.Infrastructure.Knx.Services;
using SolaxHub.Infrastructure.Knx.Workers;
using SolaxHub.Infrastructure.Modbus;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Modbus.Options;
using SolaxHub.Infrastructure.Mqtt;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Commands;
using SolaxHub.Infrastructure.Mqtt.Discovery;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Infrastructure.Mqtt.Workers;
using SolaxHub.Infrastructure.Udp;
using SolaxHub.Infrastructure.Udp.Options;

namespace SolaxHub.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMediatR(m => m.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        // Modbus / Inverter
        services.Configure<ModbusOptions>(configuration.GetSection("ModbusOptions"));
        services.AddSingleton<ISolaxModbusClient, SolaxModbusClient>();
        services.AddSingleton<IInverterRepository, InverterRepository>();
        services.AddSingleton<IInverterCommandQueue, InverterCommandQueue>();

        // KNX
        services.Configure<KnxOptions>(configuration.GetSection(nameof(KnxOptions)));
        services.AddSingleton<IKnxClient, KnxClient>();
        services.AddSingleton<IKnxValueBufferService, KnxValueBufferService>();
        // The order of the IOutputStatus registrations (KNX, UDP, MQTT) is the order of the dashboard's pills.
        services.AddSingleton<IOutputStatus, KnxOutputStatus>();

        // Only run the connection worker when KNX is enabled; otherwise an unset Host crashes the host.
        var knxOptions = configuration.GetSection(nameof(KnxOptions)).Get<KnxOptions>();
        if (knxOptions?.Enabled is true)
        {
            services.AddHostedService<KnxConnectionWorker>();
        }

        // UDP
        services.Configure<UdpOptions>(configuration.GetSection(nameof(UdpOptions)));
        services.AddSingleton<IOutputStatus, UdpOutputStatus>();

        // MQTT
        services.Configure<MqttOptions>(configuration.GetSection(nameof(MqttOptions)));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IMqttBrokerClient, MqttNetBrokerClient>();
        services.AddSingleton<IOutputStatus, MqttOutputStatus>();
        services.AddSingleton<IMqttOutbox, MqttOutbox>();
        services.AddSingleton<MqttSourceMonitor>();
        services.AddSingleton<MqttStateBuilder>();
        services.AddSingleton<MqttDiscoveryBuilder>();
        services.AddSingleton<MqttCommandHandler>();

        // Only run the worker when MQTT is enabled: no connection attempt, no log line otherwise.
        // MQTT is on by default, so a missing section means enabled: the worker then says, once,
        // that it has no broker host.
        var mqttOptions = configuration.GetSection(nameof(MqttOptions)).Get<MqttOptions>() ?? new MqttOptions();
        if (mqttOptions.Enabled)
        {
            services.AddHostedService<MqttWorker>();
        }

        return services;
    }
}
