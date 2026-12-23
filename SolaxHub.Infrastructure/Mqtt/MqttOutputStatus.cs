using Microsoft.Extensions.Options;
using SolaxHub.Application.Status;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;

namespace SolaxHub.Infrastructure.Mqtt;

/// <summary>
/// The connection to the broker, as the dashboard shows it. MQTT is on by default, so "enabled
/// without a broker host" is what a hub shows that was never given a broker: not configured, which
/// is not a lost connection.
/// </summary>
internal sealed class MqttOutputStatus : IOutputStatus
{
    private readonly MqttOptions _options;
    private readonly IMqttBrokerClient _client;

    public MqttOutputStatus(IOptions<MqttOptions> options, IMqttBrokerClient client)
    {
        _options = options.Value;
        _client = client;
    }

    public string Name => "MQTT";

    public bool Enabled => _options.Enabled;

    public bool Configured => _options.HasHost;

    public bool Connected => _options.IsActive && _client.IsConnected;

    public bool Connectionless => false;
}
