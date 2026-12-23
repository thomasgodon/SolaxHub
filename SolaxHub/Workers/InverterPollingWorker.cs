using MediatR;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Inverter.Commands.RefreshInverterData;
using SolaxHub.Application.Inverter.Commands.SetInverterLockState;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.Status;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Modbus.Options;
using System.Diagnostics;

namespace SolaxHub.Workers;

internal class InverterPollingWorker : BackgroundService
{
    private static readonly ActivitySource ActivitySource = new(nameof(InverterPollingWorker));
    private readonly ISolaxModbusClient _modbusClient;
    private readonly ISender _sender;
    private readonly IInverterCommandQueue _commandQueue;
    private readonly ISourceStatus _sourceStatus;
    private readonly ModbusOptions _options;
    private readonly ILogger<InverterPollingWorker> _logger;

    public InverterPollingWorker(
        ISolaxModbusClient modbusClient,
        ISender sender,
        IInverterCommandQueue commandQueue,
        ISourceStatus sourceStatus,
        IOptions<ModbusOptions> options,
        ILogger<InverterPollingWorker> logger)
    {
        _modbusClient = modbusClient;
        _sender = sender;
        _commandQueue = commandQueue;
        _sourceStatus = sourceStatus;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        while (cancellationToken.IsCancellationRequested is false)
        {
            await PollOnceAsync(cancellationToken);

            await Task.Delay(_options.PollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// One polling cycle: connect when needed, read the inverter, run the queued commands. It never
    /// throws for a failed cycle (only on cancellation), and it tells <see cref="ISourceStatus"/>
    /// whether the inverter answered, which is what the dashboard shows as "Modbus connected".
    /// </summary>
    internal async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        var answered = false;

        try
        {
            if (_modbusClient.IsConnected is false)
                await ConnectAndUnlockAsync(cancellationToken);

            using (ActivitySource.StartActivity())
                await _sender.Send(new RefreshInverterDataCommand(), cancellationToken);

            answered = true;
            _sourceStatus.ReportPoll(answered: true);

            await DrainCommandQueueAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A command that fails after the read does not make the poll unanswered: the next
            // cycle's read decides.
            if (answered is false)
                _sourceStatus.ReportPoll(answered: false);

            _logger.LogWarning("Polling cycle failed ({Message}), retrying in {PollInterval}", ex.Message, _options.PollInterval);
        }
    }

    private async Task DrainCommandQueueAsync(CancellationToken cancellationToken)
    {
        while (_commandQueue.TryDequeue(out var command))
            await command!(cancellationToken);
    }

    private async Task ConnectAndUnlockAsync(CancellationToken cancellationToken)
    {
        await _modbusClient.ConnectAsync(cancellationToken);
        await _sender.Send(new SetInverterLockStateCommand(LockState.UnlockedAdvanced), cancellationToken);
    }
}
