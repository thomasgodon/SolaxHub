namespace SolaxHub.Infrastructure.Mqtt.Services;

/// <summary>
/// Knows whether the inverter is delivering data. A failed poll publishes no notification at all,
/// so "offline" cannot be signalled by the poll loop: it is the absence of a successful poll for
/// <see cref="OfflineAfter"/>, measured here.
/// </summary>
internal sealed class MqttSourceMonitor
{
    /// <summary>The source is offline when it has delivered nothing for this long.</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private MqttInverterState? _latest;
    private long _lastPollAt;

    public MqttSourceMonitor(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Called on the poll thread after every successful poll.</summary>
    public void ReportPoll(MqttInverterState state)
    {
        lock (_lock)
        {
            _latest = state;
            _lastPollAt = _timeProvider.GetTimestamp();
        }
    }

    /// <summary>The state of the last successful poll; null before the first one.</summary>
    public MqttInverterState? Latest
    {
        get
        {
            lock (_lock)
                return _latest;
        }
    }

    /// <summary>True from the first successful poll on, until <see cref="OfflineAfter"/> passes without one.</summary>
    public bool IsOnline
    {
        get
        {
            lock (_lock)
                return _latest is not null && _timeProvider.GetElapsedTime(_lastPollAt) < OfflineAfter;
        }
    }
}
