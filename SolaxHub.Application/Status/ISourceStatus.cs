namespace SolaxHub.Application.Status;

/// <summary>
/// Whether the hub is talking to the inverter. "Connected" means that the most recent poll was
/// answered; it is not the Modbus library's own flag, which can stay set on a connection that no
/// longer answers.
/// </summary>
public interface ISourceStatus
{
    /// <summary>What a person calls the source: "Modbus".</summary>
    string Name { get; }

    /// <summary>The most recent poll was answered. False until the first answer.</summary>
    bool Connected { get; }

    /// <summary>Called by the poll loop after every cycle: the inverter answered, or it did not.</summary>
    void ReportPoll(bool answered);
}
