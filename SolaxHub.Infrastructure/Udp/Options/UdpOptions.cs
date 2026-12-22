namespace SolaxHub.Infrastructure.Udp.Options;

internal class UdpOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = default!;

    // Empty by default, so the hub runs with the UdpOptions section absent (UDP disabled).
    public Dictionary<string, int> PortMapping { get; set; } = new();
}
