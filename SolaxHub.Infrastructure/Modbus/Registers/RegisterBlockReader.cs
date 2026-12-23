using Microsoft.Extensions.Logging;
using SolaxHub.Infrastructure.Modbus.Client;

namespace SolaxHub.Infrastructure.Modbus.Registers;

/// <summary>
/// Reads many registers in few requests: fields that lie close together go out as one block.
/// <para>
/// When the inverter refuses a block, the block is split until the refused part is found. That
/// part is remembered and left out of every later block, so a register this firmware does not
/// have costs a few extra requests once, not a failed poll every second. What is remembered is
/// forgotten when the connection is made again.
/// </para>
/// </summary>
internal sealed class RegisterBlockReader
{
    /// <summary>The Modbus limit is 125 registers per request; Solax advises 100.</summary>
    public const int MaxBlockSize = 100;

    /// <summary>Unused addresses between two fields that a block may still span.</summary>
    public const int MaxGap = 16;

    private readonly ISolaxModbusClient _client;
    private readonly ILogger _logger;

    // The smallest ranges the inverter refused. No block contains one of them.
    private readonly List<RegisterField> _refused = [];
    private int _connectionCount = -1;

    public RegisterBlockReader(ISolaxModbusClient client, ILogger logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>Requests sent since the reader was made, failed ones included.</summary>
    public long RequestCount { get; private set; }

    /// <summary>
    /// Reads the wanted fields into the image. A field the inverter refuses is simply absent
    /// afterwards. A time-out or a broken connection is thrown on: that poll has failed.
    /// </summary>
    public async Task ReadAsync(
        RegisterImage image, RegisterKind kind, IEnumerable<RegisterField> wanted, CancellationToken cancellationToken)
    {
        ForgetWhenReconnected();
        var before = _refused.ToList();

        foreach (var block in Plan(kind, wanted))
            await ReadBlockAsync(image, kind, block, cancellationToken);

        foreach (var span in _refused.Except(before))
            _logger.LogWarning(
                "The inverter refuses to read {Range} in one request; it is left out or read in parts from now on", span);
    }

    /// <summary>The blocks one read sends, in address order. Each block is the fields it carries.</summary>
    internal List<List<RegisterField>> Plan(RegisterKind kind, IEnumerable<RegisterField> wanted)
    {
        var blocks = new List<List<RegisterField>>();
        List<RegisterField>? current = null;

        foreach (var field in Units(kind, wanted))
        {
            if (current is not null)
            {
                var start = current[0].Address;
                var gap = field.Address - current[^1].End;
                var block = new RegisterField(kind, start, (ushort)(field.End - start));
                if (block.Count <= MaxBlockSize && gap <= MaxGap && IsRefused(block) is false)
                {
                    current.Add(field);
                    continue;
                }
            }

            current = [field];
            blocks.Add(current);
        }

        return blocks;
    }

    /// <summary>The wanted fields in address order, overlapping ones merged, refused ones left out.</summary>
    private IEnumerable<RegisterField> Units(RegisterKind kind, IEnumerable<RegisterField> wanted)
    {
        RegisterField? unit = null;
        foreach (var field in wanted.Where(f => f.Kind == kind).OrderBy(f => f.Address).ThenBy(f => f.Count))
        {
            if (unit is { } open && field.Address < open.End)
            {
                unit = open with { Count = (ushort)(Math.Max(open.End, field.End) - open.Address) };
                continue;
            }

            if (unit is { } done && IsRefused(done) is false)
                yield return done;
            unit = field;
        }

        if (unit is { } last && IsRefused(last) is false)
            yield return last;
    }

    private async Task ReadBlockAsync(
        RegisterImage image, RegisterKind kind, IReadOnlyList<RegisterField> fields, CancellationToken cancellationToken)
    {
        var start = fields[0].Address;
        var count = (ushort)(fields[^1].End - start);

        try
        {
            RequestCount++;
            var data = kind is RegisterKind.Input
                ? await _client.ReadInputRegistersAsync(start, count, cancellationToken)
                : await _client.ReadHoldingRegistersAsync(start, count, cancellationToken);
            image.Store(kind, start, count, data.Span);
        }
        catch (RegisterRangeRefusedException)
        {
            Refuse(new RegisterField(kind, start, count));
            if (fields.Count == 1)
                return;

            // Somewhere in here is what the inverter does not want: look in both halves.
            var half = fields.Count / 2;
            await ReadBlockAsync(image, kind, fields.Take(half).ToList(), cancellationToken);
            await ReadBlockAsync(image, kind, fields.Skip(half).ToList(), cancellationToken);
        }
    }

    private bool IsRefused(RegisterField range) => _refused.Any(range.Contains);

    /// <summary>Keeps only the smallest refused ranges: a larger one around a new one says nothing more.</summary>
    private void Refuse(RegisterField range)
    {
        _refused.RemoveAll(known => known.Contains(range));
        _refused.Add(range);
    }

    private void ForgetWhenReconnected()
    {
        if (_client.ConnectionCount == _connectionCount)
            return;

        _connectionCount = _client.ConnectionCount;
        _refused.Clear();
    }
}
