namespace SolaxHub.Infrastructure.Modbus.Registers;

internal static class HoldingRegisters
{
    public const ushort SeriesNumber = 0x0000;          // 7 registers, ASCII

    /// <summary>Which edition of the register map the firmware speaks; some registers exist only from 100 on.</summary>
    public const ushort ModbusProtocolVersion = 0x0082;

    /// <summary>
    /// Where the community register map puts the use-mode read-back (the Solax quick reference
    /// puts it at input 0x8B). Read next to the input register until a live test settles it.
    /// </summary>
    public const ushort SolarChargerUseMode = 0x008B;

    public const ushort RegistrationCodeLan = 0x00AF;   // 5 registers, ASCII
}
