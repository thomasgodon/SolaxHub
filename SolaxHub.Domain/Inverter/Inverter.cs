using SolaxHub.Domain.Common;
using SolaxHub.Domain.Inverter.Events;

namespace SolaxHub.Domain.Inverter;

public sealed class Inverter : AggregateRoot
{
    private static readonly IReadOnlyDictionary<string, InverterReading> NoReadings =
        new Dictionary<string, InverterReading>();

    private Inverter() { }

    public static Inverter Create() => new();

    public string SerialNumber { get; private set; } = string.Empty;
    public InverterType Type { get; private set; } = InverterType.Unknown;
    public InverterStatus Status { get; private set; } = InverterStatus.WaitMode;
    public InverterUseMode UseMode { get; private set; } = InverterUseMode.Unknown;
    public LockState LockState { get; private set; } = LockState.Locked;
    public PowerControlMode PowerControlMode { get; private set; } = PowerControlMode.Disabled;
    public BatteryState Battery { get; private set; } = new(0, 0, 0, 0, 0, 0);
    public SolarState Solar { get; private set; } = new(0, 0, 0, 0, 0);
    public GridState Grid { get; private set; } = new(0, 0, 0);
    public int InverterPower { get; private set; }
    public ushort InverterVoltage { get; private set; }
    public string RegistrationCode { get; private set; } = string.Empty;
    public short InverterTemperature { get; private set; }
    public short RadiatorTemperature { get; private set; }
    public EpsState Eps { get; private set; } = new(0, 0, 0, 0);
    public FaultState Faults { get; private set; } = new(0, 0, 0, 0);

    /// <summary>The use-mode register as the inverter reports it (Gen4: 0 self use, 1 feed-in priority, 2 backup, 3 manual).</summary>
    public ushort UseModeCode { get; private set; }

    /// <summary>The lock-state register as the inverter reports it (0 locked, 1 unlocked, 2 unlocked advanced).</summary>
    public ushort LockStateCode { get; private set; }

    /// <summary>The edition of the register map the firmware speaks; null when the inverter does not say.</summary>
    public ushort? ModbusProtocolVersion { get; private set; }

    /// <summary>
    /// Every other value the inverter delivers, by key: measurements and settings that have no
    /// property of their own. A key that is missing was not delivered by this inverter.
    /// </summary>
    public IReadOnlyDictionary<string, InverterReading> Readings { get; private set; } = NoReadings;

    /// <summary>The run-mode register as the inverter reports it (0 to 13); <see cref="Status"/> holds it plus 100.</summary>
    public int StatusCode => (int)Status - 100;

    /// <summary>True for the Gen4 hybrids the hub has been written for; only these get controls.</summary>
    public bool IsRecognisedModel => Type is InverterType.X1HybridG4 or InverterType.X3HybridG4;

    public int HouseLoad => InverterPower - Grid.FeedInPower;

    /// <summary>True for three-phase (X3) inverters; gates per-phase grid data.</summary>
    public bool IsThreePhase => Type is InverterType.X3HybridG4 or InverterType.X3HybiydFit;

    public void Refresh(InverterSnapshot snapshot)
    {
        SerialNumber = snapshot.SerialNumber;
        Type = ResolveType(snapshot.SerialNumber);
        Status = snapshot.Status;
        UseMode = snapshot.UseMode;
        LockState = snapshot.LockState;
        PowerControlMode = snapshot.PowerControlMode;
        Battery = snapshot.Battery;
        Solar = snapshot.Solar;
        Grid = snapshot.Grid;
        InverterPower = snapshot.InverterPower;
        InverterVoltage = snapshot.InverterVoltage;
        RegistrationCode = snapshot.RegistrationCode;
        InverterTemperature = snapshot.InverterTemperature;
        RadiatorTemperature = snapshot.RadiatorTemperature;
        Eps = snapshot.Eps;
        Faults = snapshot.Faults;
        UseModeCode = snapshot.UseModeCode;
        LockStateCode = snapshot.LockStateCode;
        ModbusProtocolVersion = snapshot.ModbusProtocolVersion;
        Readings = snapshot.Readings ?? NoReadings;

        AddDomainEvent(new InverterDataRefreshed(this));
    }

    private static InverterType ResolveType(string serialNumber) =>
        serialNumber switch
        {
            not null when serialNumber.StartsWith("H34") => InverterType.X3HybridG4,
            not null when serialNumber.StartsWith("H43")
                       || serialNumber.StartsWith("H450")
                       || serialNumber.StartsWith("H460")
                       || serialNumber.StartsWith("H475") => InverterType.X1HybridG4,
            _ => InverterType.Unknown
        };
}
