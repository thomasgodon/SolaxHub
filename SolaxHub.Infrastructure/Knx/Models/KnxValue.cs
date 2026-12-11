using Knx.Falcon;

namespace SolaxHub.Infrastructure.Knx.Models;

public class KnxValue
{
    public KnxValue(GroupAddress address)
    {
        Address = address;
    }

    public GroupAddress Address { get; }
    public byte[]? Value { get; internal set; }

    /// <summary>The bytes last confirmed written to the bus; null until a write succeeds.
    /// The buffer resends while <see cref="Value"/> differs from this, so a value that
    /// failed to send (e.g. bus not yet connected at startup) is retried next poll.</summary>
    public byte[]? DeliveredValue { get; internal set; }

    public override string ToString()
    {
        string value = Value is not null ? string.Join(",", Value.ToList()) : string.Empty;
        return $"{Address} - {value}";
    }
}
