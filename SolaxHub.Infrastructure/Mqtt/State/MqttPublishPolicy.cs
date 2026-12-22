namespace SolaxHub.Infrastructure.Mqtt.State;

/// <summary>
/// When the state topic is published: when the JSON differs from the last one sent, at most once
/// per <c>MinPublishInterval</c>, and at least once per <c>HeartbeatInterval</c>.
/// </summary>
internal sealed class MqttPublishPolicy
{
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _heartbeatInterval;

    private string? _lastJson;
    private long _lastPublishedAt;

    public MqttPublishPolicy(TimeProvider timeProvider, TimeSpan minInterval, TimeSpan heartbeatInterval)
    {
        _timeProvider = timeProvider;
        _minInterval = minInterval < TimeSpan.Zero ? TimeSpan.Zero : minInterval;
        _heartbeatInterval = heartbeatInterval < _minInterval ? _minInterval : heartbeatInterval;
    }

    /// <summary>True when <paramref name="json"/> should go out now.</summary>
    public bool IsDue(string json)
    {
        if (_lastJson is null)
            return true;

        var sinceLast = _timeProvider.GetElapsedTime(_lastPublishedAt);
        if (sinceLast < _minInterval)
            return false;

        return sinceLast >= _heartbeatInterval || string.Equals(json, _lastJson, StringComparison.Ordinal) is false;
    }

    public void MarkPublished(string json)
    {
        _lastJson = json;
        _lastPublishedAt = _timeProvider.GetTimestamp();
    }

    /// <summary>Forget what was sent, so the next state goes out at once (after a reconnect or a discovery).</summary>
    public void Reset() => _lastJson = null;
}
