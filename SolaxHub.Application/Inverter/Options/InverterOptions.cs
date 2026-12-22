namespace SolaxHub.Application.Inverter.Options;

/// <summary>
/// What the hub cannot read from the inverter and therefore has to be told. Section
/// <c>InverterOptions</c>. Used to announce only the values the installation really has.
/// </summary>
public class InverterOptions
{
    /// <summary>The range of the protocol's power target, in watts.</summary>
    public const int ProtocolMaxPower = 30000;

    /// <summary><c>false</c>: a hybrid running without a battery; no battery values are announced.</summary>
    public bool HasBattery { get; set; } = true;

    /// <summary>1 or 2. Cannot be detected: both strings read 0 at night.</summary>
    public int PvStrings { get; set; } = 2;

    /// <summary>
    /// The power target accepts <c>-M</c> to <c>+M</c> watts. Set it to the inverter's rating, or
    /// lower when the grid connection allows less.
    /// </summary>
    public int PowerControlMaxPower { get; set; } = ProtocolMaxPower;

    public bool HasSecondPvString => PvStrings != 1;

    public int EffectivePowerControlMaxPower => Math.Clamp(PowerControlMaxPower, 0, ProtocolMaxPower);
}
