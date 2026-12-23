namespace SolaxHub.Infrastructure.Modbus.Registers;

internal static class HoldingRegisters
{
    public const ushort SeriesNumber = 0x0000;          // 7 registers, ASCII

    /// <summary>Which edition of the register map the firmware speaks; some registers exist only from 100 on.</summary>
    public const ushort ModbusProtocolVersion = 0x0082;

    /// <summary>
    /// The use mode as the inverter holds it; written through <see cref="WriteRegisters.SolarChargerUseMode"/>.
    /// Checked on an X1-Hybrid-G4 (2026-12-23): this register follows a mode change, input 0x8B
    /// (where one reference puts the read-back) stays 0.
    /// </summary>
    public const ushort SolarChargerUseMode = 0x008B;

    public const ushort RegistrationCodeLan = 0x00AF;   // 5 registers, ASCII
}
