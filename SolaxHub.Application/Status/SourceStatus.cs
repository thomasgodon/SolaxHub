namespace SolaxHub.Application.Status;

/// <summary>Written by the poll loop, read by the dashboard's status endpoint.</summary>
internal sealed class SourceStatus : ISourceStatus
{
    private volatile bool _connected;

    public string Name => "Modbus";

    public bool Connected => _connected;

    public void ReportPoll(bool answered) => _connected = answered;
}
