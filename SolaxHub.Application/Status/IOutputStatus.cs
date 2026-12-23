namespace SolaxHub.Application.Status;

/// <summary>
/// What an output (KNX, UDP, MQTT) says about itself to the rest of the hub; the dashboard shows
/// it. Read from any thread, at any moment: it does not depend on a reading having arrived.
/// </summary>
public interface IOutputStatus
{
    /// <summary>What a person calls the output: "MQTT".</summary>
    string Name { get; }

    /// <summary>Switched on in the configuration. An output that is not enabled is not shown at all.</summary>
    bool Enabled { get; }

    /// <summary>Given what it cannot do without (a host). Enabled without it is "not configured", not a lost connection.</summary>
    bool Configured { get; }

    /// <summary>Its connection is up right now. For a connectionless output: it is on and has somewhere to send to.</summary>
    bool Connected { get; }

    /// <summary>The output has no connection to be up or down (UDP): it is shown as "on", not as "connected".</summary>
    bool Connectionless { get; }
}
