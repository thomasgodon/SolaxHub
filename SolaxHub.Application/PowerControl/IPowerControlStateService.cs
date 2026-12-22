using SolaxHub.Domain.Inverter;

namespace SolaxHub.Application.PowerControl;

/// <summary>
/// What the hub remembers about remote power control, so that mode and target are both available
/// when a controller sends only one of the two. Held in memory: after a restart nothing is known.
/// </summary>
public interface IPowerControlStateService
{
    /// <summary>The last commanded mode; <see cref="PowerControlMode.Disabled"/> until one is commanded.</summary>
    PowerControlMode ActiveMode { get; }

    /// <summary>True once a mode has been commanded since the hub started.</summary>
    bool HasActiveMode { get; }

    void SetActiveMode(PowerControlMode mode);

    /// <summary>The last commanded target in watts; 0 until one is commanded.</summary>
    int PowerTargetWatts { get; }

    /// <summary>
    /// True once a target has been commanded since the hub started. The inverter offers no read-back
    /// for the target, so before that the hub does not know it.
    /// </summary>
    bool HasPowerTarget { get; }

    void SetPowerTarget(int watts);
}
