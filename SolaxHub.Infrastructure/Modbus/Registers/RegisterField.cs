namespace SolaxHub.Infrastructure.Modbus.Registers;

internal enum RegisterKind
{
    /// <summary>Read-only measurements (function code 04).</summary>
    Input,

    /// <summary>Settings and identity (function code 03).</summary>
    Holding
}

/// <summary>
/// One value in the inverter's register map: <paramref name="Count"/> consecutive registers that
/// belong together (a 32-bit number is 2, the serial number is 7). A field is always read whole.
/// </summary>
internal readonly record struct RegisterField(RegisterKind Kind, ushort Address, ushort Count = 1)
{
    /// <summary>The first address after the field.</summary>
    public int End => Address + Count;

    public bool Contains(RegisterField other)
        => Kind == other.Kind && Address <= other.Address && other.End <= End;

    public override string ToString() => Count == 1
        ? $"{Kind} 0x{Address:X4}"
        : $"{Kind} 0x{Address:X4}-0x{End - 1:X4}";
}
