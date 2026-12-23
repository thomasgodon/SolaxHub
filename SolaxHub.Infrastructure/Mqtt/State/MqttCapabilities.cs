using SolaxHub.Application.Inverter.Options;
using SolaxHub.Domain.Inverter;

namespace SolaxHub.Infrastructure.Mqtt.State;

/// <summary>When an entity is announced: the hub offers no entity for a value the inverter does not deliver.</summary>
internal enum MqttCondition
{
    Always,

    /// <summary>Option <c>InverterOptions:HasBattery</c>.</summary>
    Battery,

    /// <summary>Option <c>InverterOptions:PvStrings</c> = 2.</summary>
    SecondPvString,

    /// <summary>Not a three-phase model: the single-phase grid registers mean something.</summary>
    SinglePhase,

    /// <summary>A three-phase model, known from the serial number.</summary>
    ThreePhase,

    /// <summary>A recognised Gen4 model: only there the hub knows what it writes.</summary>
    Control
}

/// <summary>What this installation has, from the options, from the model and from what the inverter delivers.</summary>
internal sealed record MqttCapabilities(bool HasBattery, bool HasSecondPvString, bool IsThreePhase, bool ControlAllowed)
{
    /// <summary>The keys of the register catalogue this inverter delivers.</summary>
    public MqttReadingKeys Readings { get; init; } = MqttReadingKeys.None;

    public static MqttCapabilities From(Inverter inverter, InverterOptions options) => new(
        HasBattery: options.HasBattery,
        HasSecondPvString: options.HasSecondPvString,
        IsThreePhase: inverter.IsThreePhase,
        ControlAllowed: inverter.IsRecognisedModel)
    {
        Readings = MqttReadingKeys.Of(inverter.Readings)
    };

    /// <summary>True when this installation has the entity: its condition holds and its register is delivered.</summary>
    public bool Offers(MqttEntity entity)
        => Has(entity.Condition) && (entity.Reading is null || Readings.Contains(entity.Reading));

    public bool Has(MqttCondition condition) => condition switch
    {
        MqttCondition.Always => true,
        MqttCondition.Battery => HasBattery,
        MqttCondition.SecondPvString => HasSecondPvString,
        MqttCondition.SinglePhase => IsThreePhase is false,
        MqttCondition.ThreePhase => IsThreePhase,
        MqttCondition.Control => ControlAllowed,
        _ => false
    };
}

/// <summary>
/// A set of reading keys that compares by content, so that the capabilities of two polls are equal
/// when the inverter delivered the same registers and discovery is sent again only when it did not.
/// </summary>
internal sealed class MqttReadingKeys : IEquatable<MqttReadingKeys>
{
    public static readonly MqttReadingKeys None = new(new HashSet<string>(StringComparer.Ordinal));

    private readonly HashSet<string> _keys;

    private MqttReadingKeys(HashSet<string> keys) => _keys = keys;

    public static MqttReadingKeys Of(IReadOnlyDictionary<string, InverterReading> readings)
        => readings.Count == 0 ? None : new MqttReadingKeys(new HashSet<string>(readings.Keys, StringComparer.Ordinal));

    public static MqttReadingKeys Of(IEnumerable<string> keys) => new(new HashSet<string>(keys, StringComparer.Ordinal));

    public int Count => _keys.Count;

    public bool Contains(string key) => _keys.Contains(key);

    public bool Equals(MqttReadingKeys? other) => other is not null && _keys.SetEquals(other._keys);

    public override bool Equals(object? obj) => Equals(obj as MqttReadingKeys);

    public override int GetHashCode() => _keys.Count;
}
