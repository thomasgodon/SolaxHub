namespace SolaxHub.Infrastructure.Modbus.Client;

public interface ISolaxModbusClient
{
    bool IsConnected { get; }

    /// <summary>How often a connection was made; changes on every reconnect.</summary>
    int ConnectionCount { get; }

    Task ConnectAsync(CancellationToken cancellationToken);

    /// <exception cref="RegisterRangeRefusedException">The inverter does not want this range read.</exception>
    Task<Memory<byte>> ReadHoldingRegistersAsync(ushort startingAddress, ushort quantity, CancellationToken cancellationToken);

    /// <exception cref="RegisterRangeRefusedException">The inverter does not want this range read.</exception>
    Task<Memory<byte>> ReadInputRegistersAsync(ushort startingAddress, ushort quantity, CancellationToken cancellationToken);
    Task WriteSingleRegisterAsync(ushort startingAddress, byte[] value, CancellationToken cancellationToken);
    Task WriteMultipleRegistersAsync(ushort startingAddress, ushort[] registers, CancellationToken cancellationToken);
}
