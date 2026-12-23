using SolaxHub.Domain.Inverter;

namespace SolaxHub.Infrastructure.Mqtt.State;

internal enum MqttPlatform
{
    Sensor,
    BinarySensor,
    Select,
    Number
}

/// <summary>What a value getter reads from: the aggregate as it is after a poll, plus what the hub itself holds.</summary>
/// <param name="PowerTargetWatts">The commanded power target; null until one is commanded.</param>
internal sealed record MqttStateContext(Inverter Inverter, int? PowerTargetWatts);

/// <summary>
/// One entity of the MQTT interface. <see cref="Key"/> is at once the state JSON key, the discovery
/// component key, the last part of the <c>unique_id</c> and, for a command, the <c>&lt;key&gt;</c> in
/// <c>set/&lt;key&gt;</c>.
/// </summary>
/// <param name="Value">
/// The value for the state JSON, already in the entity's unit and rounded: a whole number, a
/// <see cref="double"/>, a text, a <see cref="bool"/>, or null when the hub does not know it.
/// </param>
internal sealed record MqttEntity(
    string Key,
    MqttPlatform Platform,
    string Name,
    MqttCondition Condition,
    Func<MqttStateContext, object?> Value)
{
    public string? Unit { get; init; }
    public string? DeviceClass { get; init; }
    public string? StateClass { get; init; }

    /// <summary>A technical value: <c>entity_category: diagnostic</c>.</summary>
    public bool Diagnostic { get; init; }

    /// <summary>The texts of an enumeration sensor, or the values a select offers.</summary>
    public MqttEnumeration? Enumeration { get; init; }

    /// <summary>
    /// The key of the register catalogue this entity shows. Such an entity is announced only when
    /// the inverter delivers the register.
    /// </summary>
    public string? Reading { get; init; }

    /// <summary>True for the entities a controller can set.</summary>
    public bool IsCommand => Platform is MqttPlatform.Select or MqttPlatform.Number;
}
