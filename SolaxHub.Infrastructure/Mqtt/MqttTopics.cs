using System.Text.RegularExpressions;
using SolaxHub.Infrastructure.Mqtt.Options;

namespace SolaxHub.Infrastructure.Mqtt;

/// <summary>
/// Every topic and id of the MQTT contract, derived from the options. These names are a public
/// interface: people build automations on them, so renaming one needs a major version.
/// </summary>
internal sealed partial class MqttTopics
{
    /// <summary>The device part <c>D</c> of the contract's <c>P/D/...</c> topics.</summary>
    public const string Device = "inverter";

    public const string Online = "online";
    public const string Offline = "offline";

    public MqttTopics(MqttOptions options)
    {
        Prefix = options.EffectiveTopicPrefix;
        DeviceId = IdUnsafeCharacters().Replace($"{Prefix}_{Device}", "_");
        Status = $"{Prefix}/status";
        Availability = $"{Prefix}/{Device}/availability";
        State = $"{Prefix}/{Device}/state";
        CommandPrefix = $"{Prefix}/{Device}/set/";
        CommandFilter = CommandPrefix + "+";
        DiscoveryStatus = $"{options.EffectiveDiscoveryPrefix}/status";
        DiscoveryConfig = $"{options.EffectiveDiscoveryPrefix}/device/{DeviceId}/config";
    }

    public string Prefix { get; }

    /// <summary><c>&lt;TopicPrefix&gt;_inverter</c>. Contains no serial number, so replacing the inverter keeps the entities.</summary>
    public string DeviceId { get; }

    /// <summary>The hub itself: <c>online</c> / <c>offline</c>; <c>offline</c> is also the last will.</summary>
    public string Status { get; }

    /// <summary><c>online</c> while the inverter delivers data.</summary>
    public string Availability { get; }

    /// <summary>One flat JSON object with every value.</summary>
    public string State { get; }

    public string CommandPrefix { get; }

    /// <summary>Subscription filter for all commands: <c>P/inverter/set/+</c>.</summary>
    public string CommandFilter { get; }

    /// <summary>Home Assistant's birth topic.</summary>
    public string DiscoveryStatus { get; }

    public string DiscoveryConfig { get; }

    public string Command(string key) => CommandPrefix + key;

    public string UniqueId(string key) => $"{DeviceId}_{key}";

    // Home Assistant accepts only these characters in a discovery object id.
    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex IdUnsafeCharacters();
}
