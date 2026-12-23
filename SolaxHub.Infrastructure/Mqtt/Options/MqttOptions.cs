namespace SolaxHub.Infrastructure.Mqtt.Options;

/// <summary>
/// The MQTT output. Section <c>MqttOptions</c>; the keys, their defaults and their meaning are the
/// same in every hub of the shared MQTT contract and are documented in the README.
/// </summary>
internal class MqttOptions
{
    public const string DefaultTopicPrefix = "solaxhub";
    public const string DefaultDiscoveryPrefix = "homeassistant";

    /// <summary>Switch for the whole MQTT output. On by default: MQTT is the hub's main output.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Broker host. Without it the hub logs one warning and runs without MQTT (see <see cref="IsActive"/>).</summary>
    public string? Host { get; set; }

    /// <summary>Broker port. Not set: 1883, or 8883 when <see cref="UseTls"/> is on.</summary>
    public int? Port { get; set; }

    public string? Username { get; set; }

    /// <summary>Never logged.</summary>
    public string? Password { get; set; }

    /// <summary>Encrypt the connection. The broker's certificate is always checked.</summary>
    public bool UseTls { get; set; }

    /// <summary>A private CA to trust in addition to the system's, for a broker with a self-signed certificate.</summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>Last resort: still encrypts, but no longer proves who the broker is.</summary>
    public bool AllowUntrustedCertificates { get; set; }

    /// <summary>Must be unique on the broker. Not set: the topic prefix.</summary>
    public string? ClientId { get; set; }

    /// <summary>First part of every topic and of the device id. One per inverter.</summary>
    public string TopicPrefix { get; set; } = DefaultTopicPrefix;

    /// <summary>Publish Home Assistant discovery.</summary>
    public bool DiscoveryEnabled { get; set; } = true;

    public string DiscoveryPrefix { get; set; } = DefaultDiscoveryPrefix;

    /// <summary>Never publish state more often than this.</summary>
    public TimeSpan MinPublishInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Publish state at least this often, also when nothing changed.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(1);

    public bool HasHost => string.IsNullOrWhiteSpace(Host) is false;

    /// <summary>
    /// MQTT is on and has a broker to go to. On without a host (the state of a hub that was never
    /// given a broker, since MQTT is on by default) nothing is built, queued or connected.
    /// </summary>
    public bool IsActive => Enabled && HasHost;

    public bool HasPassword => string.IsNullOrEmpty(Password) is false;

    /// <summary>An explicit <see cref="Port"/> always wins; otherwise the default for plain or TLS.</summary>
    public int EffectivePort => Port ?? (UseTls ? 8883 : 1883);

    public string EffectiveTopicPrefix => Normalize(TopicPrefix, DefaultTopicPrefix);

    public string EffectiveDiscoveryPrefix => Normalize(DiscoveryPrefix, DefaultDiscoveryPrefix);

    public string EffectiveClientId => string.IsNullOrWhiteSpace(ClientId) ? EffectiveTopicPrefix : ClientId.Trim();

    private static string Normalize(string? prefix, string fallback)
    {
        var trimmed = prefix?.Trim().Trim('/');
        return string.IsNullOrEmpty(trimmed) ? fallback : trimmed;
    }
}
