using Microsoft.Extensions.Options;
using SolaxHub.Application.Status;
using SolaxHub.Infrastructure.Knx.Client;
using SolaxHub.Infrastructure.Knx.Options;

namespace SolaxHub.Infrastructure.Knx;

/// <summary>The KNX tunnel, as the dashboard shows it.</summary>
internal sealed class KnxOutputStatus : IOutputStatus
{
    private readonly KnxOptions _options;
    private readonly IKnxClient _client;

    public KnxOutputStatus(IOptions<KnxOptions> options, IKnxClient client)
    {
        _options = options.Value;
        _client = client;
    }

    public string Name => "KNX";

    public bool Enabled => _options.Enabled;

    // KNX has no "on without a host" state of its own: enabled, the connection worker tries to
    // connect, and an unreachable or missing interface is a tunnel that is not up.
    public bool Configured => true;

    public bool Connected => _options.Enabled && _client.IsConnected;

    public bool Connectionless => false;
}
