using System.Text;

namespace SolaxHub.Infrastructure.Modbus.Registers;

/// <summary>
/// The registers one poll delivered, by address. The block reader fills it; the repository decodes
/// values out of it. A register the inverter did not deliver is absent, never 0.
/// <para>
/// 32-bit values are two registers with the low word first, as Solax sends them.
/// </para>
/// </summary>
internal sealed class RegisterImage
{
    private const int Size = 0x400;

    private readonly ushort[] _input = new ushort[Size];
    private readonly bool[] _hasInput = new bool[Size];
    private readonly ushort[] _holding = new ushort[Size];
    private readonly bool[] _hasHolding = new bool[Size];

    /// <summary>Stores a response: <paramref name="count"/> registers, two bytes each, high byte first.</summary>
    public void Store(RegisterKind kind, ushort start, ushort count, ReadOnlySpan<byte> bytes)
    {
        var (values, has) = Bank(kind);
        var delivered = Math.Min(count, bytes.Length / 2);
        for (var i = 0; i < delivered && start + i < Size; i++)
        {
            values[start + i] = (ushort)((bytes[2 * i] << 8) | bytes[2 * i + 1]);
            has[start + i] = true;
        }
    }

    public bool Has(RegisterKind kind, ushort address, int count = 1)
    {
        var has = Bank(kind).Has;
        if (address + count > Size)
            return false;

        for (var i = 0; i < count; i++)
        {
            if (has[address + i] is false)
                return false;
        }

        return true;
    }

    public bool Has(RegisterField field) => Has(field.Kind, field.Address, field.Count);

    /// <exception cref="RegisterUnavailableException">The inverter did not deliver the register.</exception>
    public ushort U16(RegisterKind kind, ushort address)
        => Has(kind, address) ? Bank(kind).Values[address] : throw new RegisterUnavailableException(kind, address);

    public short S16(RegisterKind kind, ushort address) => unchecked((short)U16(kind, address));

    /// <summary>Two registers, low word first.</summary>
    public uint U32(RegisterKind kind, ushort address)
        => U16(kind, address) | ((uint)U16(kind, (ushort)(address + 1)) << 16);

    public int S32(RegisterKind kind, ushort address) => unchecked((int)U32(kind, address));

    /// <summary>ASCII text, two characters per register, exactly as the inverter sends it (padding included).</summary>
    public string Ascii(RegisterKind kind, ushort address, int count)
    {
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var register = U16(kind, (ushort)(address + i));
            bytes[2 * i] = (byte)(register >> 8);
            bytes[2 * i + 1] = (byte)register;
        }

        return Encoding.ASCII.GetString(bytes);
    }

    /// <summary>
    /// Everything delivered, as hexadecimal words: one line per run of neighbouring registers, at
    /// most 16 to a line, each line starting with the address of its first register. A register
    /// <paramref name="isPrivate"/> names is not shown when it holds text.
    /// </summary>
    public IEnumerable<string> Dump(RegisterKind kind, Func<ushort, bool> isPrivate)
    {
        const int perLine = 16;
        var (values, has) = Bank(kind);
        var line = new StringBuilder();
        var count = 0;

        for (var address = 0; address < Size; address++)
        {
            if (has[address] is false || count == perLine)
            {
                if (count > 0)
                    yield return line.ToString();
                line.Clear();
                count = 0;
            }

            if (has[address] is false)
                continue;

            if (count == 0)
                line.Append("0x").Append(address.ToString("X4")).Append(':');

            var hidden = isPrivate((ushort)address) && IsText(values[address]);
            line.Append(' ').Append(hidden ? "...." : values[address].ToString("X4"));
            count++;
        }

        if (count > 0)
            yield return line.ToString();
    }

    private static bool IsText(ushort register)
        => IsPrintable((byte)(register >> 8)) && IsPrintable((byte)register);

    private static bool IsPrintable(byte value) => value is >= 0x20 and <= 0x7E;

    private (ushort[] Values, bool[] Has) Bank(RegisterKind kind)
        => kind is RegisterKind.Input ? (_input, _hasInput) : (_holding, _hasHolding);
}

/// <summary>A value the hub cannot do without was not delivered: this poll fails.</summary>
internal sealed class RegisterUnavailableException(RegisterKind kind, ushort address)
    : Exception($"The inverter did not deliver {kind.ToString().ToLowerInvariant()} register 0x{address:X4}");
