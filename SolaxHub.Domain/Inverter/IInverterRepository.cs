namespace SolaxHub.Domain.Inverter;

public interface IInverterRepository
{
    Task<InverterSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task SetLockStateAsync(LockState state, CancellationToken cancellationToken);
    Task SetUseModeAsync(InverterUseMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the use-mode register with the inverter's own value (Gen4: 0 self use, 1 feed-in
    /// priority, 2 backup, 3 manual), the same numbering <see cref="InverterSnapshot.UseModeCode"/>
    /// reads back. The register is EEPROM-backed: write it only when it has to change.
    /// </summary>
    Task SetUseModeCodeAsync(ushort code, CancellationToken cancellationToken);
    Task SetPowerControlAsync(PowerControlMode mode, int chargeDischargePower, CancellationToken cancellationToken);
    Task SetBatteryMaxDischargeCurrentAsync(double amps, CancellationToken cancellationToken);
}
