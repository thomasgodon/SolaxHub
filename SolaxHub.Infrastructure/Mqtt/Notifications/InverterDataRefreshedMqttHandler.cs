using MediatR;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;

namespace SolaxHub.Infrastructure.Mqtt.Notifications;

/// <summary>
/// The MQTT output's share of a poll cycle: build an immutable state from the aggregate and leave
/// it in the outbox. No broker is touched here, so MQTT can never delay or fail a poll.
/// </summary>
internal sealed class InverterDataRefreshedMqttHandler : INotificationHandler<InverterDataRefreshed>
{
    private readonly MqttOptions _options;
    private readonly MqttStateBuilder _stateBuilder;
    private readonly MqttSourceMonitor _sourceMonitor;
    private readonly IMqttOutbox _outbox;

    public InverterDataRefreshedMqttHandler(
        IOptions<MqttOptions> options,
        MqttStateBuilder stateBuilder,
        MqttSourceMonitor sourceMonitor,
        IMqttOutbox outbox)
    {
        _options = options.Value;
        _stateBuilder = stateBuilder;
        _sourceMonitor = sourceMonitor;
        _outbox = outbox;
    }

    public Task Handle(InverterDataRefreshed notification, CancellationToken cancellationToken)
    {
        // Off, or on without a broker host: no worker will ever take the state, so none is built.
        if (_options.IsActive is false)
            return Task.CompletedTask;

        var state = _stateBuilder.Build(notification.Inverter);

        // "A poll succeeded now" — this is what keeps the inverter's availability online.
        _sourceMonitor.ReportPoll(state);
        _outbox.Put(state);

        return Task.CompletedTask;
    }
}
