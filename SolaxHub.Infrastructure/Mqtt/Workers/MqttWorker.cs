using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Commands;
using SolaxHub.Infrastructure.Mqtt.Discovery;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;

namespace SolaxHub.Infrastructure.Mqtt.Workers;

/// <summary>
/// Owns the broker connection: connects, says the hub is alive, publishes the inverter's
/// availability and state, and reconnects by itself with a back-off. Runs entirely apart from the
/// poll loop, which only fills the <see cref="IMqttOutbox"/>.
/// </summary>
internal sealed class MqttWorker : BackgroundService
{
    /// <summary>How often the worker looks at its timers while connected and nothing arrives.</summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How long to wait after Home Assistant's birth message before sending discovery: a random 1 to
    /// 5 s, so that every device on the broker does not answer in the same instant.
    /// </summary>
    internal Func<TimeSpan> BirthDelay { get; set; } = () => TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001));

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private static readonly ActivitySource ActivitySource = new(nameof(MqttWorker));

    private readonly IMqttBrokerClient _client;
    private readonly IMqttOutbox _outbox;
    private readonly MqttSourceMonitor _sourceMonitor;
    private readonly MqttDiscoveryBuilder _discoveryBuilder;
    private readonly MqttCommandHandler _commandHandler;
    private readonly MqttOptions _options;
    private readonly MqttTopics _topics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttWorker> _logger;
    private readonly MqttBackoff _backoff = new();
    private readonly MqttPublishPolicy _publishPolicy;

    private bool? _prepared;
    private MqttConnectionSettings? _settings;
    private bool _sessionOpen;

    /// <summary>The newest state taken from the outbox; what the state topic should show.</summary>
    private MqttInverterState? _current;

    /// <summary>What the availability topic says on the broker; null when it must be (re)published.</summary>
    private bool? _publishedOnline;

    // Discovery is requested from two threads (this worker on connect, the client's receive loop on
    // Home Assistant's birth message), so the request is kept under a lock.
    private readonly Lock _discoveryLock = new();
    private bool _discoveryRequested;
    private long _discoveryRequestedAt;
    private TimeSpan _discoveryDelay;

    /// <summary>The device and entity set of the last discovery message; a change means a new one is due.</summary>
    private (MqttDeviceInfo Device, MqttCapabilities Capabilities)? _announced;

    public MqttWorker(
        IMqttBrokerClient client,
        IMqttOutbox outbox,
        MqttSourceMonitor sourceMonitor,
        MqttDiscoveryBuilder discoveryBuilder,
        MqttCommandHandler commandHandler,
        IOptions<MqttOptions> options,
        TimeProvider timeProvider,
        ILogger<MqttWorker> logger)
    {
        _client = client;
        _outbox = outbox;
        _sourceMonitor = sourceMonitor;
        _discoveryBuilder = discoveryBuilder;
        _commandHandler = commandHandler;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _timeProvider = timeProvider;
        _logger = logger;
        _publishPolicy = new MqttPublishPolicy(timeProvider, _options.MinPublishInterval, _options.HeartbeatInterval);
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
        if (_prepared.Value)
            _client.SetMessageHandler(OnMessageAsync);

        return _prepared.Value;
    }

    /// <summary>A message on a subscribed topic. Runs on the client's receive loop: decide, never block.</summary>
    internal Task OnMessageAsync(MqttReceivedMessage message)
    {
        if (message.Topic == _topics.DiscoveryStatus)
        {
            // Home Assistant (re)started and says so: announce the device again, a little later.
            if (message.Payload == MqttTopics.Online)
                RequestDiscovery(BirthDelay());
        }
        else if (message.Topic.StartsWith(_topics.CommandPrefix, StringComparison.Ordinal))
        {
            // Validates and queues; the Modbus write happens later, on the poll thread.
            _commandHandler.Handle(message);
        }

        return Task.CompletedTask;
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

            await StepAsync(cancellationToken);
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

        // A new session: the broker may have lost or never seen what was published before.
        _publishedOnline = null;
        _publishPolicy.Reset();

        // Clean session: subscriptions do not survive, so subscribe after every connect. For the
        // same reason a command sent while the hub was away is not delivered later.
        await _client.SubscribeAsync(_topics.CommandFilter, MqttQos.AtLeastOnce, cancellationToken);

        if (_options.DiscoveryEnabled)
        {
            await _client.SubscribeAsync(_topics.DiscoveryStatus, MqttQos.AtLeastOnce, cancellationToken);
            RequestDiscovery(TimeSpan.Zero);
        }
    }

    private void RequestDiscovery(TimeSpan delay)
    {
        lock (_discoveryLock)
        {
            _discoveryRequested = true;
            _discoveryRequestedAt = _timeProvider.GetTimestamp();
            _discoveryDelay = delay;
        }
    }

    /// <summary>
    /// True when a discovery message must go out now: one was requested and its delay has passed, or
    /// the device or its entity set is no longer what was announced (the model became known).
    /// </summary>
    private bool IsDiscoveryDue(MqttInverterState latest)
    {
        lock (_discoveryLock)
        {
            if (_discoveryRequested)
                return _timeProvider.GetElapsedTime(_discoveryRequestedAt) >= _discoveryDelay;
        }

        return _announced is not { } announced
               || announced.Device != latest.Device
               || announced.Capabilities != latest.Capabilities;
    }

    /// <summary>
    /// Announces the device to Home Assistant. Not retained: Home Assistant's documentation prefers
    /// its birth message over retained discovery, which brings deleted entities back.
    /// </summary>
    private async Task PublishDiscoveryAsync(MqttInverterState latest, CancellationToken cancellationToken)
    {
        lock (_discoveryLock)
            _discoveryRequested = false;

        var payload = _discoveryBuilder.Build(latest.Device, latest.Capabilities);
        await _client.PublishAsync(_topics.DiscoveryConfig, payload, MqttQos.AtLeastOnce, retain: false, cancellationToken);
        _announced = (latest.Device, latest.Capabilities);
        _logger.LogInformation("Published Home Assistant discovery for device '{DeviceId}'", _topics.DeviceId);

        // After every discovery: status, availability and state again, so new entities get values.
        await _client.PublishAsync(_topics.Status, MqttTopics.Online, MqttQos.AtLeastOnce, retain: true, cancellationToken);
        _publishedOnline = null;
        _publishPolicy.Reset();
    }

    /// <summary>The work that is due while connected: discovery, then availability, then state.</summary>
    private async Task StepAsync(CancellationToken cancellationToken)
    {
        if (_outbox.TryTake(out var taken))
            _current = taken;

        // Serial and model are known only after the first successful poll, so discovery waits for it.
        if (_options.DiscoveryEnabled && _sourceMonitor.Latest is { } latest && IsDiscoveryDue(latest))
            await PublishDiscoveryAsync(latest, cancellationToken);

        var online = _sourceMonitor.IsOnline;
        if (_publishedOnline != online)
        {
            var wasOnline = _publishedOnline is true;
            await _client.PublishAsync(_topics.Availability, online ? MqttTopics.Online : MqttTopics.Offline,
                MqttQos.AtLeastOnce, retain: true, cancellationToken);
            _publishedOnline = online;

            if (wasOnline)
                _logger.LogWarning("The inverter has delivered no data for {Timeout}; its MQTT entities are unavailable",
                    MqttSourceMonitor.OfflineAfter);
        }

        // Nothing goes to the state topic before the first successful poll or while the source is
        // offline: the retained state stays, and the availability topic says it is stale.
        if (online is false || _current is null)
            return;

        if (_publishPolicy.IsDue(_current.StateJson))
        {
            await _client.PublishAsync(_topics.State, _current.StateJson, MqttQos.AtMostOnce, retain: true, cancellationToken);
            _publishPolicy.MarkPublished(_current.StateJson);
        }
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
            // MQTT is on by default, so this is also what a hub that does not use MQTT says: a
            // warning that tells what to do, not an error.
            _logger.LogWarning("MQTT is on, but MqttOptions:Host is not set; running without MQTT. " +
                               "Set MqttOptions__Host to your broker, or MqttOptions__Enabled=false if you do not use MQTT");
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
