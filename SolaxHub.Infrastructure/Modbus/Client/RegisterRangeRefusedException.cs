namespace SolaxHub.Infrastructure.Modbus.Client;

/// <summary>
/// The inverter answered a read with a Modbus exception that says "not this range" (illegal
/// function, address or value). The connection is fine; the range is not readable as asked.
/// Anything else (time-out, broken connection, device busy) stays the original exception.
/// </summary>
public sealed class RegisterRangeRefusedException : Exception
{
    public RegisterRangeRefusedException(ushort startingAddress, ushort quantity, Exception? innerException = null)
        : base($"The inverter refused to read {quantity} register(s) from 0x{startingAddress:X4}", innerException)
    {
        StartingAddress = startingAddress;
        Quantity = quantity;
    }

    public ushort StartingAddress { get; }
    public ushort Quantity { get; }
}
