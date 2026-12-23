using Microsoft.Extensions.Options;
using SolaxHub.Application.Status;
using SolaxHub.Infrastructure.Udp.Options;

namespace SolaxHub.Infrastructure.Udp;

/// <summary>
/// The UDP output, as the dashboard shows it. UDP has no connection: a packet is sent and nothing
/// says whether it arrived. So the output is "on" when it is enabled and has a host to send to.
/// </summary>
internal sealed class UdpOutputStatus : IOutputStatus
{
    private readonly UdpOptions _options;

    public UdpOutputStatus(IOptions<UdpOptions> options)
    {
        _options = options.Value;
    }

    public string Name => "UDP";

    public bool Enabled => _options.Enabled;

    public bool Configured => string.IsNullOrWhiteSpace(_options.Host) is false;

    public bool Connected => Enabled && Configured;

    public bool Connectionless => true;
}
