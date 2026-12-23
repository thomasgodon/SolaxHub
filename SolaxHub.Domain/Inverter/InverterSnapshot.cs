namespace SolaxHub.Domain.Inverter;

public record InverterSnapshot(
    string SerialNumber,
    InverterStatus Status,
    InverterUseMode UseMode,
    LockState LockState,
    PowerControlMode PowerControlMode,
    BatteryState Battery,
    SolarState Solar,
    GridState Grid,
    int InverterPower,
    ushort InverterVoltage,
    string RegistrationCode,
    short InverterTemperature,
    short RadiatorTemperature,
    EpsState Eps,
    FaultState Faults,
    // Raw register values, next to the enums above (which renumber them). 0 when not read.
    ushort UseModeCode = 0,
    ushort LockStateCode = 0,
    // Which edition of the register map the firmware speaks; null when the inverter does not say.
    ushort? ModbusProtocolVersion = null,
    // Everything else the inverter delivers, by key. A key that is missing was not delivered.
    IReadOnlyDictionary<string, InverterReading>? Readings = null
);
