using System.Net;

namespace SolaxHub.Infrastructure.Mqtt.Client;

internal static class MqttHostRules
{
    /// <summary>
    /// True when <paramref name="host"/> is the hub's own machine: <c>localhost</c>, a loopback
    /// address or <c>host.docker.internal</c>. Nothing else counts, because the hub cannot know
    /// more — a broker reached by its compose service name is on the same machine too, but looks
    /// like any other host from here. The rule is the same in every hub of the shared contract.
    /// </summary>
    public static bool IsOwnMachine(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var trimmed = host.Trim();
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase))
            return true;

        return IPAddress.TryParse(trimmed, out var address) && IPAddress.IsLoopback(address);
    }
}
