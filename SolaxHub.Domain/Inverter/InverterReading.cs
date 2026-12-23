namespace SolaxHub.Domain.Inverter;

/// <summary>
/// One value of the inverter that has no property of its own on the aggregate. Unlike the value
/// records, which hold raw register units, a reading is ready to show: a number in the unit its
/// register table entry gives it, or a text. Both null: the inverter delivers the register, but
/// what it holds is not a value.
/// </summary>
public readonly record struct InverterReading(double? Number, string? Text)
{
    public static InverterReading Of(double number) => new(number, null);

    public static InverterReading Of(string? text) => new(null, text);
}
