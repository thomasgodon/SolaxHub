using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;

namespace SolaxHub.Infrastructure.Mqtt.Workers;

/// <summary>
/// Owns the broker connection: connects, says the hub is alive, and reconnects by itself with a
/// back-off. Runs entirely apart from the poll loop, which only fills the <see cref="IMqttOutbox"/>.
/// </summary>
internal sealed class MqttWorker : BackgroundService
{
    /// <summary>How often the worker looks at its timers while connected and nothing arrives.</summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private static readonly ActivitySource ActivitySource = new(nameof(MqttWorker));

    private readonly IMqttBrokerClient _client;
    private readonly IMqttOutbox _outbox;
    private readonly MqttOptions _options;
    private readonly MqttTopics _topics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttWorker> _logger;
    private readonly MqttBackoff _backoff = new();

    private bool? _prepared;
    private MqttConnectionSettings? _settings;
    private bool _sessionOpen;

    public MqttWorker(
        IMqttBrokerClient client,
        IMqttOutbox outbox,
        IOptions<MqttOptions> options,
        TimeProvider timeProvider,
        ILogger<MqttWorker> logger)
    {
        _client = client;
        _outbox = outbox;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (Prepare() is false)
            return;

        try
        {
            while (cancellationToken.IsCancellationRequested is false)
            {
                var delay = await RunOnceAsync(cancellationToken);

                // Connected: wake up early when the poll loop hands over a new state.
                // Not connected: the delay is the back-off and must be waited out in full.
                if (_sessionOpen)
                    await _outbox.WaitAsync(delay, cancellationToken);
                else
                    await Task.Delay(delay, _timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            await ShutdownAsync();
        }
    }

    /// <summary>
    /// Checks the configuration once and logs what the user must know at start. Returns false when
    /// MQTT cannot run; the hub then carries on without it.
    /// </summary>
    internal bool Prepare()
    {
        if (_prepared is { } known)
            return known;

        _prepared = TryBuildSettings(out _settings);
        return _prepared.Value;
    }

    /// <summary>
    /// One turn of the worker loop: connect when needed, then do the work that is due. Never throws
    /// (except on cancellation). Returns how long to wait before the next turn.
    /// </summary>
    internal async Task<TimeSpan> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (Prepare() is false)
            return Timeout.InfiniteTimeSpan;

        try
        {
            if (_sessionOpen is false || _client.IsConnected is false)
            {
                _sessionOpen = false;
                using (ActivitySource.StartActivity())
                    await ConnectAsync(cancellationToken);

                _sessionOpen = true;
                _backoff.Reset();
            }

            return TickInterval;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _sessionOpen = false;
            var delay = _backoff.Next();
            _logger.LogWarning("MQTT broker {Host}:{Port} failed ({Message}); retrying in {Delay}",
                _settings!.Host, _settings.Port, ex.Message, delay);
            await DisconnectQuietlyAsync();
            return delay;
        }
    }

    /// <summary>Says goodbye: publishes <c>offline</c> itself (the last will only covers a crash) and disconnects.</summary>
    internal async Task ShutdownAsync()
    {
        if (_sessionOpen is false || _client.IsConnected is false)
            return;

        _sessionOpen = false;
        using var timeout = new CancellationTokenSource(ShutdownTimeout);
        try
        {
            await _client.PublishAsync(_topics.Status, MqttTopics.Offline, MqttQos.AtLeastOnce, retain: true, timeout.Token);
            await _client.DisconnectAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not say goodbye to the MQTT broker ({Message})", ex.Message);
        }
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _client.ConnectAsync(_settings!, cancellationToken);
        _logger.LogInformation("Connected to MQTT broker {Host}:{Port} as '{ClientId}'",
            _settings!.Host, _settings.Port, _settings.ClientId);

        await _client.PublishAsync(_topics.Status, MqttTopics.Online, MqttQos.AtLeastOnce, retain: true, cancellationToken);
    }

    private async Task DisconnectQuietlyAsync()
    {
        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Disconnecting from the MQTT broker failed ({Message})", ex.Message);
        }
    }

    private bool TryBuildSettings(out MqttConnectionSettings? settings)
    {
        settings = null;

        if (_options.HasHost is false)
        {
            _logger.LogError("MqttOptions:Enabled is true but MqttOptions:Host is not set; running without MQTT");
            return false;
        }

        var host = _options.Host!.Trim();
        var caPath = string.IsNullOrWhiteSpace(_options.CaCertificatePath) ? null : _options.CaCertificatePath.Trim();
        System.Security.Cryptography.X509Certificates.X509Certificate2Collection? caCertificates = null;

        if (_options.UseTls && caPath is not null)
        {
            try
            {
                caCertificates = MqttCertificateValidator.LoadCaCertificates(caPath);
            }
            catch (Exception ex)
            {
                _logger.LogError("MqttOptions:CaCertificatePath '{Path}' cannot be read ({Message}); running without MQTT",
                    caPath, ex.Message);
                return false;
            }
        }

        if (_options.UseTls && _options.AllowUntrustedCertificates)
        {
            _logger.LogWarning("MqttOptions:AllowUntrustedCertificates is on: the connection to {Host} is encrypted, " +
                               "but the broker's identity is not verified", host);
        }

        if (_options.UseTls is false && _options.HasPassword && MqttHostRules.IsOwnMachine(host) is false)
        {
            _logger.LogWarning("The MQTT password is sent to {Host} without encryption. Set MqttOptions:UseTls, " +
                               "or ignore this when the broker runs on the same machine", host);
        }

        settings = new MqttConnectionSettings
        {
            Host = host,
            Port = _options.EffectivePort,
            ClientId = _options.EffectiveClientId,
            Username = string.IsNullOrWhiteSpace(_options.Username) ? null : _options.Username,
            Password = _options.HasPassword ? _options.Password : null,
            CleanSession = true,
            UseTls = _options.UseTls,
            CaCertificatePath = _options.UseTls ? caPath : null,
            CaCertificates = caCertificates,
            AllowUntrustedCertificates = _options.UseTls && _options.AllowUntrustedCertificates,
            WillTopic = _topics.Status,
            WillPayload = MqttTopics.Offline,
            WillQos = MqttQos.AtLeastOnce,
            WillRetain = true
        };
        return true;
    }
}
