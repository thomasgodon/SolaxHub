namespace SolaxHub.Infrastructure.Mqtt.Client;

/// <summary>Reconnect delays: 1, 2, 4, 8, 16, 30, 30, … seconds, back to 1 after a successful connect.</summary>
internal sealed class MqttBackoff
{
    public static readonly TimeSpan Minimum = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Maximum = TimeSpan.FromSeconds(30);

    private TimeSpan _next = Minimum;

    public TimeSpan Next()
    {
        var current = _next;
        var doubled = current + current;
        _next = doubled > Maximum ? Maximum : doubled;
        return current;
    }

    public void Reset() => _next = Minimum;
}
