namespace SolaxHub.Infrastructure.Mqtt.Services;

/// <summary>
/// One poll's worth of inverter state, built on the poll thread and handed to the MQTT worker.
/// Immutable: the worker never touches the live inverter aggregate.
/// </summary>
/// <param name="StateJson">The flat JSON object for the state topic.</param>
internal sealed record MqttInverterState(string StateJson);
