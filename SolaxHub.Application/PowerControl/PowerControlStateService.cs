using SolaxHub.Domain.Inverter;

namespace SolaxHub.Application.PowerControl;

internal sealed class PowerControlStateService : IPowerControlStateService
{
    private int _activeMode;
    private int _powerTargetWatts;
    private int _hasActiveMode;
    private int _hasPowerTarget;

    public PowerControlMode ActiveMode => (PowerControlMode)Volatile.Read(ref _activeMode);

    public bool HasActiveMode => Volatile.Read(ref _hasActiveMode) == 1;

    public void SetActiveMode(PowerControlMode mode)
    {
        Interlocked.Exchange(ref _activeMode, (int)mode);
        Interlocked.Exchange(ref _hasActiveMode, 1);
    }

    public int PowerTargetWatts => Volatile.Read(ref _powerTargetWatts);

    public bool HasPowerTarget => Volatile.Read(ref _hasPowerTarget) == 1;

    public void SetPowerTarget(int watts)
    {
        Interlocked.Exchange(ref _powerTargetWatts, watts);
        Interlocked.Exchange(ref _hasPowerTarget, 1);
    }
}
