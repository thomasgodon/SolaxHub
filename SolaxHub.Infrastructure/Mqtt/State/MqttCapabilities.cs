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

/// <summary>What this installation has, from the options and from the model.</summary>
internal sealed record MqttCapabilities(bool HasBattery, bool HasSecondPvString, bool IsThreePhase, bool ControlAllowed)
{
    public static MqttCapabilities From(Inverter inverter, InverterOptions options) => new(
        HasBattery: options.HasBattery,
        HasSecondPvString: options.HasSecondPvString,
        IsThreePhase: inverter.IsThreePhase,
        ControlAllowed: inverter.IsRecognisedModel);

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
