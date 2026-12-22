using SolaxHub.Infrastructure.Mqtt.State;

namespace SolaxHub.Infrastructure.Mqtt.Services;

/// <summary>
/// One poll's worth of inverter state, built on the poll thread and handed to the MQTT worker.
/// Immutable: the worker never touches the live inverter aggregate.
/// </summary>
/// <param name="StateJson">The flat JSON object for the state topic.</param>
/// <param name="Device">Serial and model, known only after the first poll; discovery waits for them.</param>
/// <param name="Capabilities">Which entities this installation has.</param>
/// <param name="UseModeCode">The use mode read back from the inverter, to compare a use-mode command with.</param>
internal sealed record MqttInverterState(
    string StateJson,
    MqttDeviceInfo Device,
    MqttCapabilities Capabilities,
    int UseModeCode);

/// <param name="Model">Null for a model the hub does not recognise.</param>
internal sealed record MqttDeviceInfo(string SerialNumber, string? Model);
