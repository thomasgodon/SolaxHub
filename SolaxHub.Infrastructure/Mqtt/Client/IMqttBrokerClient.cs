using System.Security.Cryptography.X509Certificates;

namespace SolaxHub.Infrastructure.Mqtt.Client;

/// <summary>
/// The hub's own view of an MQTT broker connection. Nothing outside the implementation references
/// the MQTT library, and tests mock this interface instead of running a broker.
/// </summary>
public interface IMqttBrokerClient
{
    bool IsConnected { get; }

    /// <summary>Connects with the given settings. Throws when the broker cannot be reached or refuses.</summary>
    Task ConnectAsync(MqttConnectionSettings settings, CancellationToken cancellationToken);

    Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken);

    Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken);

    /// <summary>Called for every message on a subscribed topic, with its retain flag.</summary>
    void SetMessageHandler(Func<MqttReceivedMessage, Task>? handler);

    Task DisconnectAsync(CancellationToken cancellationToken);
}

public enum MqttQos
{
    AtMostOnce = 0,
    AtLeastOnce = 1
}

/// <summary>A message received from the broker.</summary>
/// <param name="Retained">True when the broker replayed a retained message on subscribing.</param>
public sealed record MqttReceivedMessage(string Topic, string Payload, bool Retained);

/// <summary>Everything one connection attempt needs. The password is never part of <see cref="ToString"/>.</summary>
public sealed class MqttConnectionSettings
{
    public required string Host { get; init; }
    public required int Port { get; init; }
    public required string ClientId { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }

    /// <summary>Always true for this hub: a command sent while the hub was offline is not delivered later.</summary>
    public bool CleanSession { get; init; } = true;

    public bool UseTls { get; init; }

    /// <summary>Where <see cref="CaCertificates"/> was loaded from; informational.</summary>
    public string? CaCertificatePath { get; init; }

    /// <summary>A private CA that is trusted in addition to the system's trusted CAs.</summary>
    public X509Certificate2Collection? CaCertificates { get; init; }

    /// <summary>Skip the certificate check altogether.</summary>
    public bool AllowUntrustedCertificates { get; init; }

    public required string WillTopic { get; init; }
    public required string WillPayload { get; init; }
    public MqttQos WillQos { get; init; } = MqttQos.AtLeastOnce;
    public bool WillRetain { get; init; } = true;

    public override string ToString()
        => $"{Host}:{Port} (client id '{ClientId}', user '{Username}', TLS {(UseTls ? "on" : "off")})";
}
