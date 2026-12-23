using System.Globalization;
using SolaxHub.Domain.Inverter;

namespace SolaxHub.Infrastructure.Modbus.Registers;

/// <summary>How a value sits in its register or registers.</summary>
internal enum RegisterEncoding
{
    U16,
    S16,

    /// <summary>Two registers, low word first.</summary>
    U32,

    /// <summary>Two registers, low word first.</summary>
    S32,

    /// <summary>The high byte of a register that two values share.</summary>
    HighByte,

    /// <summary>The low byte of a register that two values share.</summary>
    LowByte,

    /// <summary>A time of day, minute * 256 + hour; shown as <c>HH:MM</c>.</summary>
    Time,

    /// <summary>ASCII text, two characters a register.</summary>
    Text,

    /// <summary>
    /// The inverter's clock: six registers (second, minute, hour, day, month, two-digit year),
    /// shown to the minute as <c>YYYY-MM-DD HH:MM</c> so that it does not change every poll.
    /// </summary>
    Clock
}

/// <summary>What a number measures. The outputs derive unit and presentation from it.</summary>
internal enum Quantity
{
    /// <summary>A plain number, a text or a time.</summary>
    None,
    Power,
    ApparentPower,
    ReactivePower,
    Voltage,
    Current,
    Frequency,
    Temperature,

    /// <summary>A counter in kWh that only grows (a "today" counter falls back to 0 at midnight).</summary>
    Energy,

    /// <summary>What a battery holds, in Wh.</summary>
    StoredEnergy,
    Percent,
    PowerFactor,

    /// <summary>A running-hours counter.</summary>
    Hours,
    Seconds,
    Minutes
}

internal enum PhaseScope
{
    Any,
    SinglePhase,
    ThreePhase
}

/// <summary>
/// One value of the register catalogue: where it sits, how it is decoded and what it is called.
/// <see cref="Key"/> is the MQTT key and with that a public interface.
/// </summary>
internal sealed record RegisterValue(
    string Key,
    string Name,
    RegisterKind Kind,
    ushort Address,
    RegisterEncoding Encoding = RegisterEncoding.U16)
{
    public Quantity Quantity { get; init; }

    /// <summary>Register value times this is the value in the unit of <see cref="Quantity"/>.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>The scale on a three-phase inverter, where it differs.</summary>
    public double? ThreePhaseScale { get; init; }

    /// <summary>The number of registers of a <see cref="RegisterEncoding.Text"/>.</summary>
    public ushort TextRegisters { get; init; } = 1;

    /// <summary>The names of an enumeration. A register value without a name is shown as its number.</summary>
    public IReadOnlyDictionary<int, string>? Texts { get; init; }

    public PhaseScope Phases { get; init; }

    /// <summary>Only meaningful with a battery (<c>InverterOptions:HasBattery</c>).</summary>
    public bool Battery { get; init; }

    /// <summary>A technical value or a setting, not something to put on a dashboard first.</summary>
    public bool Diagnostic { get; init; }

    /// <summary>Something the owner sets, shown read-only: no statistics are kept of it.</summary>
    public bool Setting { get; init; }

    /// <summary>The Modbus protocol versions (holding 0x82) this register exists in.</summary>
    public ushort MinProtocol { get; init; }

    public ushort MaxProtocol { get; init; } = ushort.MaxValue;

    public ushort Width => Encoding switch
    {
        RegisterEncoding.U32 or RegisterEncoding.S32 => 2,
        RegisterEncoding.Text => TextRegisters,
        RegisterEncoding.Clock => 6,
        _ => 1
    };

    public RegisterField Field => new(Kind, Address, Width);

    /// <summary>True when the value is a text in the state: an enumeration, a time or ASCII.</summary>
    public bool IsText => Texts is not null
                          || Encoding is RegisterEncoding.Time or RegisterEncoding.Text or RegisterEncoding.Clock;

    public bool AppliesTo(bool threePhase, ushort protocolVersion)
        => Phases switch
           {
               PhaseScope.SinglePhase => threePhase is false,
               PhaseScope.ThreePhase => threePhase,
               _ => true
           }
           && protocolVersion >= MinProtocol
           && protocolVersion <= MaxProtocol;

    /// <summary>The value out of a poll's registers. The registers must have been delivered.</summary>
    public InverterReading Decode(RegisterImage image, bool threePhase)
    {
        if (Encoding is RegisterEncoding.Text)
        {
            // Registers the inverter leaves blank are no text: null, not "".
            var text = image.Ascii(Kind, Address, TextRegisters).Trim('\0', ' ');
            return InverterReading.Of(text.Length > 0 ? text : null);
        }

        if (Encoding is RegisterEncoding.Clock)
            return InverterReading.Of(ClockOf(image));

        long raw = Encoding switch
        {
            RegisterEncoding.S16 => image.S16(Kind, Address),
            RegisterEncoding.U32 => image.U32(Kind, Address),
            RegisterEncoding.S32 => image.S32(Kind, Address),
            RegisterEncoding.HighByte => image.U16(Kind, Address) >> 8,
            RegisterEncoding.LowByte => image.U16(Kind, Address) & 0xFF,
            _ => image.U16(Kind, Address)
        };

        if (Encoding is RegisterEncoding.Time)
            return InverterReading.Of(TimeOf(raw));

        if (Texts is not null)
            return InverterReading.Of(Texts.TryGetValue((int)raw, out var text) ? text : raw.ToString(CultureInfo.InvariantCulture));

        var scale = threePhase && ThreePhaseScale is { } other ? other : Scale;
        return InverterReading.Of(Math.Round(raw * scale, Decimals(scale)));
    }

    /// <summary><c>HH:MM</c>; null when the register does not hold a time of day.</summary>
    private static string? TimeOf(long raw)
    {
        var hour = raw & 0xFF;
        var minute = raw >> 8;
        return hour < 24 && minute < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{hour:00}:{minute:00}")
            : null;
    }

    /// <summary>Null when the registers do not hold a date and a time.</summary>
    private string? ClockOf(RegisterImage image)
    {
        ushort At(int offset) => image.U16(Kind, (ushort)(Address + offset));

        var (minute, hour, day, month, year) = (At(1), At(2), At(3), At(4), At(5));
        return minute < 60 && hour < 24 && day is >= 1 and <= 31 && month is >= 1 and <= 12 && year < 100
            ? string.Create(CultureInfo.InvariantCulture, $"20{year:00}-{month:00}-{day:00} {hour:00}:{minute:00}")
            : null;
    }

    private static int Decimals(double scale) => scale switch
    {
        >= 1 => 0,
        >= 0.1 => 1,
        >= 0.01 => 2,
        _ => 3
    };
}
