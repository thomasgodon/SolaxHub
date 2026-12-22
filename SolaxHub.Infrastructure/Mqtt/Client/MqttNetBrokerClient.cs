using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace SolaxHub.Infrastructure.Mqtt.Client;

/// <summary>
/// <see cref="IMqttBrokerClient"/> on MQTTnet 5. The only class that references the library.
/// MQTTnet 5 ships no managed client, so reconnecting is the worker's job.
/// </summary>
internal sealed class MqttNetBrokerClient : IMqttBrokerClient, IAsyncDisposable
{
    private readonly IMqttClient _client;
    private readonly ILogger<MqttNetBrokerClient> _logger;
    private Func<MqttReceivedMessage, Task>? _messageHandler;

    public MqttNetBrokerClient(ILogger<MqttNetBrokerClient> logger)
    {
        _logger = logger;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnApplicationMessageReceivedAsync;
    }

    public bool IsConnected => _client.IsConnected;

    public async Task ConnectAsync(MqttConnectionSettings settings, CancellationToken cancellationToken)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(settings.Host, settings.Port)
            .WithClientId(settings.ClientId)
            .WithCleanSession(settings.CleanSession)
            .WithWillTopic(settings.WillTopic)
            .WithWillPayload(settings.WillPayload)
            .WithWillQualityOfServiceLevel(ToLibrary(settings.WillQos))
            .WithWillRetain(settings.WillRetain);

        if (string.IsNullOrEmpty(settings.Username) is false)
            builder.WithCredentials(settings.Username, settings.Password);

        if (settings.UseTls)
        {
            builder.WithTlsOptions(tls => tls
                .UseTls()
                .WithTargetHost(settings.Host)
                .WithCertificateValidationHandler(args =>
                {
                    var accepted = MqttCertificateValidator.IsAccepted(
                        args.Certificate, args.Chain, args.SslPolicyErrors,
                        settings.CaCertificates, settings.AllowUntrustedCertificates, out var reason);

                    if (accepted is false)
                        _logger.LogWarning("MQTT broker certificate of {Host} refused: {Reason}", settings.Host, reason);

                    return accepted;
                }));
        }

        await _client.ConnectAsync(builder.Build(), cancellationToken);
    }

    public async Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken)
    {
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithQualityOfServiceLevel(ToLibrary(qos))
            .WithRetainFlag(retain)
            .Build();

        var result = await _client.PublishAsync(message, cancellationToken);
        if (result.IsSuccess is false)
            throw new InvalidOperationException($"The broker refused a publish to '{topic}': {result.ReasonCode}");
    }

    public async Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken)
    {
        var options = new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(filter => filter.WithTopic(topicFilter).WithQualityOfServiceLevel(ToLibrary(qos)))
            .Build();

        await _client.SubscribeAsync(options, cancellationToken);
    }

    public void SetMessageHandler(Func<MqttReceivedMessage, Task>? handler) => _messageHandler = handler;

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        if (_client.IsConnected is false)
            return;

        await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _client.ApplicationMessageReceivedAsync -= OnApplicationMessageReceivedAsync;
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task OnApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        var handler = _messageHandler;
        if (handler is null)
            return;

        var message = args.ApplicationMessage;
        try
        {
            await handler(new MqttReceivedMessage(message.Topic, message.ConvertPayloadToString() ?? string.Empty, message.Retain));
        }
        catch (Exception ex)
        {
            // Never let a handler failure reach the library's receive loop.
            _logger.LogError(ex, "Handling an MQTT message on {Topic} failed", message.Topic);
        }
    }

    private static MqttQualityOfServiceLevel ToLibrary(MqttQos qos) => qos switch
    {
        MqttQos.AtLeastOnce => MqttQualityOfServiceLevel.AtLeastOnce,
        _ => MqttQualityOfServiceLevel.AtMostOnce
    };
}
