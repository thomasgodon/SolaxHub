using Knx.Falcon;
using Knx.Falcon.Configuration;
using Knx.Falcon.Sdk;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SolaxHub.Infrastructure.Knx.Models;
using SolaxHub.Infrastructure.Knx.Options;
using SolaxHub.Infrastructure.Knx.Requests;
using System.Diagnostics;

namespace SolaxHub.Infrastructure.Knx.Client;

internal class KnxClient : IKnxClient
{
    private static readonly ActivitySource ActivitySource = new(nameof(KnxClient));
    private readonly ILogger<KnxClient> _logger;
    private readonly ISender _sender;
    private readonly KnxOptions _options;
    private KnxBus? _bus;
    private CancellationToken _cancellationToken;
    private readonly Dictionary<GroupAddress, byte[]> _lastWriteValues = new();
    private readonly Lock _lastWriteLock = new();

    public KnxClient(ILogger<KnxClient> logger, IOptions<KnxOptions> options, ISender sender)
    {
        _logger = logger;
        _sender = sender;
        _options = options.Value;
    }

    public bool IsConnected => _bus?.ConnectionState == BusConnectionState.Connected;

    public async Task SendValuesAsync(IEnumerable<KnxValue> values, CancellationToken cancellationToken)
    {
        using (ActivitySource.StartActivity())
        {
            if (_bus?.ConnectionState != BusConnectionState.Connected)
            {
                _logger.LogWarning("Not connected to '{address}' at port: {port}", _options.Host, _options.Port);
                return;
            }

            foreach (KnxValue knxValue in values)
            {
                if (knxValue.Value is null)
                {
                    _logger.LogError("'{value}' was null for address {address}", nameof(KnxValue.Value), knxValue.Address);
                    continue;
                }

                byte[] sent = knxValue.Value;
                using var writeCts = new CancellationTokenSource();
                var writeTask = _bus.WriteGroupValueAsync(knxValue.Address,
                    new GroupValue(sent.Reverse().ToArray()), MessagePriority.Low, writeCts.Token);
                var finished = await Task.WhenAny(writeTask, Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken));
                await writeCts.CancelAsync();

                // Retry only on a definite failure (fault or negative confirmation). A write still
                // pending after 100 ms is treated as sent, as before, so a slow bus is not flooded.
                bool failed = finished == writeTask && (!writeTask.IsCompletedSuccessfully || !await writeTask);
                if (failed)
                    _logger.LogWarning("Write to {address} failed; will retry on next poll", knxValue.Address);
                else
                    knxValue.DeliveredValue = sent;
            }
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        using (ActivitySource.StartActivity())
        {
            if (_bus?.ConnectionState == BusConnectionState.Connected)
            {
                _logger.LogTrace("Still connected to '{address}' at port: {port}", _options.Host, _options.Port);
                return;
            }

            if (_bus is not null)
            {
                _bus.GroupMessageReceived -= OnGroupMessageReceived;
                await _bus.DisposeAsync();
                _bus = null;
            }

            _cancellationToken = cancellationToken;
            _bus = new KnxBus(new IpTunnelingConnectorParameters(_options.Host, _options.Port));
            _bus.GroupMessageReceived += OnGroupMessageReceived;
            await _bus.ConnectAsync(cancellationToken);

            if (_bus.ConnectionState == BusConnectionState.Connected)
                _logger.LogInformation("Connected to {host} at port: {port}", _options.Host, _options.Port);
            else
            {
                _logger.LogError("Something went wrong when trying to connect to {host} at port: {port}", _options.Host, _options.Port);
                _bus.GroupMessageReceived -= OnGroupMessageReceived;
                await _bus.DisposeAsync();
                _bus = null;
            }
        }
    }

    private async void OnGroupMessageReceived(object? sender, GroupEventArgs e)
        => await ProcessGroupMessageReceivedAsync(e, _cancellationToken);

    private async Task ProcessGroupMessageReceivedAsync(GroupEventArgs e, CancellationToken cancellationToken)
    {
        using (ActivitySource.StartActivity())
        {
            switch (e.EventType)
            {
                case GroupEventType.ValueRead:
                    var readValue = await _sender.Send(new KnxReadValueRequest { GroupAddress = e.DestinationAddress }, cancellationToken);
                    if (readValue is not null)
                        await SendValuesAsync([readValue], cancellationToken);
                    return;

                case GroupEventType.ValueWrite:
                    // KNX delivers repeated/echoed telegrams; drop a write whose bytes match the
                    // last one seen on the same group address so it is neither logged nor re-enqueued.
                    if (IsDuplicateWrite(e.DestinationAddress, e.Value.Value))
                        break;
                    await _sender.Send(new KnxWriteValueRequest { GroupAddress = e.DestinationAddress, Value = e.Value.Value }, cancellationToken);
                    break;

                default:
                    _logger.LogTrace("Message type '{type}' not implemented", e.EventType);
                    break;
            }
        }
    }

    private bool IsDuplicateWrite(GroupAddress address, byte[] value)
    {
        lock (_lastWriteLock)
        {
            if (_lastWriteValues.TryGetValue(address, out var previous) && previous.SequenceEqual(value))
                return true;

            _lastWriteValues[address] = value;
            return false;
        }
    }
}
