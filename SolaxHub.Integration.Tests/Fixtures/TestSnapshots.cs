using SolaxHub.Domain.Inverter;
using DomainInverter = SolaxHub.Domain.Inverter.Inverter;

namespace SolaxHub.Integration.Tests.Fixtures;

/// <summary>Hand-made inverter snapshots for tests. Values are raw register units, as the domain stores them.</summary>
internal static class TestSnapshots
{
    public const string X1Serial = "H450000000000A";
    public const string X3Serial = "H34A0000000000";
    public const string UnknownSerial = "XYZ00000000000";

    /// <summary>A single-phase Gen4 hybrid with a battery, two PV strings and no backup output.</summary>
    public static InverterSnapshot Create(string serialNumber = X1Serial) => new(
        SerialNumber: serialNumber,
        Status: InverterStatus.NormalMode,
        UseMode: InverterUseMode.SelfUse,
        LockState: LockState.UnlockedAdvanced,
        PowerControlMode: PowerControlMode.Disabled,
        Battery: new BatteryState(Power: -1234, Capacity: 87, OutputToday: 1.2, InputToday: 3.4, OutputTotal: 6525.4, InputTotal: 7612.9,
            Voltage: 1108, Current: -111, Temperature: 253),
        Solar: new SolarState(Voltage1: 3600, Current1: 123, Power1: 2500, EnergyToday: 12.3, EnergyTotal: 10738.7,
            Voltage2: 3200, Current2: 45, Power2: 1500),
        Grid: new GridState(FeedInPower: -250, FeedInEnergy: 100.25, ConsumeEnergy: 1000.5, Frequency: 5001, Current: 87),
        InverterPower: 3000,
        InverterVoltage: 234,
        RegistrationCode: "SXTEST0000",
        InverterTemperature: 41,
        RadiatorTemperature: 38,
        Eps: new EpsState(0, 0, 0, 0),
        Faults: new FaultState(0, 0, 0, 0),
        UseModeCode: 0,
        LockStateCode: 2);

    /// <summary>An <see cref="DomainInverter"/> refreshed once from <paramref name="snapshot"/>.</summary>
    public static DomainInverter ToInverter(this InverterSnapshot snapshot)
    {
        var inverter = DomainInverter.Create();
        inverter.Refresh(snapshot);
        inverter.ClearDomainEvents();
        return inverter;
    }
}
