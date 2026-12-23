using Moq;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Modbus.Registers;

namespace SolaxHub.Integration.Tests.Fixtures;

/// <summary>
/// An inverter's registers in memory, behind a mocked <see cref="ISolaxModbusClient"/>: every
/// register reads 0 unless a test sets it, a read that touches a refused address is refused as a
/// whole (as a real inverter does), and every request is recorded.
/// </summary>
internal sealed class ModbusRegisterBank
{
    private readonly Dictionary<ushort, ushort> _input = new();
    private readonly Dictionary<ushort, ushort> _holding = new();

    public ModbusRegisterBank()
    {
        Mock = new Mock<ISolaxModbusClient>();
        Mock.SetupGet(c => c.ConnectionCount).Returns(() => ConnectionCount);
        Mock.Setup(c => c.ReadInputRegistersAsync(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<CancellationToken>()))
            .Returns((ushort start, ushort count, CancellationToken _) => Read(RegisterKind.Input, start, count));
        Mock.Setup(c => c.ReadHoldingRegistersAsync(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<CancellationToken>()))
            .Returns((ushort start, ushort count, CancellationToken _) => Read(RegisterKind.Holding, start, count));
    }

    public Mock<ISolaxModbusClient> Mock { get; }
    public ISolaxModbusClient Client => Mock.Object;

    /// <summary>Raise it to play a reconnect.</summary>
    public int ConnectionCount { get; set; } = 1;

    /// <summary>Addresses this "firmware" does not have.</summary>
    public HashSet<ushort> RefusedInput { get; } = [];
    public HashSet<ushort> RefusedHolding { get; } = [];

    /// <summary>When set, every read fails this way: a time-out, a broken connection.</summary>
    public Exception? TransportFailure { get; set; }

    /// <summary>Every request, in order, the refused ones included.</summary>
    public List<RegisterField> Requests { get; } = [];

    public ModbusRegisterBank SetInput(ushort address, params ushort[] registers) => Set(_input, address, registers);

    public ModbusRegisterBank SetHolding(ushort address, params ushort[] registers) => Set(_holding, address, registers);

    /// <summary>Registers as the bytes on the wire: two per register, high byte first.</summary>
    public ModbusRegisterBank SetInputBytes(ushort address, params byte[] wireBytes)
    {
        var registers = new ushort[wireBytes.Length / 2];
        for (var i = 0; i < registers.Length; i++)
            registers[i] = (ushort)((wireBytes[2 * i] << 8) | wireBytes[2 * i + 1]);
        return SetInput(address, registers);
    }

    public ModbusRegisterBank SetHoldingText(ushort address, string text)
    {
        var registers = new ushort[(text.Length + 1) / 2];
        for (var i = 0; i < registers.Length; i++)
        {
            var low = 2 * i + 1 < text.Length ? text[2 * i + 1] : '\0';
            registers[i] = (ushort)((text[2 * i] << 8) | low);
        }

        return SetHolding(address, registers);
    }

    private ModbusRegisterBank Set(Dictionary<ushort, ushort> bank, ushort address, ushort[] registers)
    {
        for (var i = 0; i < registers.Length; i++)
            bank[(ushort)(address + i)] = registers[i];
        return this;
    }

    private Task<Memory<byte>> Read(RegisterKind kind, ushort start, ushort count)
    {
        Requests.Add(new RegisterField(kind, start, count));

        if (TransportFailure is not null)
            return Task.FromException<Memory<byte>>(TransportFailure);

        var refused = kind is RegisterKind.Input ? RefusedInput : RefusedHolding;
        if (Enumerable.Range(start, count).Any(a => refused.Contains((ushort)a)))
            return Task.FromException<Memory<byte>>(new RegisterRangeRefusedException(start, count));

        var bank = kind is RegisterKind.Input ? _input : _holding;
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var register = bank.GetValueOrDefault((ushort)(start + i));
            bytes[2 * i] = (byte)(register >> 8);
            bytes[2 * i + 1] = (byte)register;
        }

        return Task.FromResult(new Memory<byte>(bytes));
    }
}
