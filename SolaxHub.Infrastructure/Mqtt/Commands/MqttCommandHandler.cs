using System.Globalization;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Inverter.Commands.SetInverterUseModeCode;
using SolaxHub.Application.Inverter.Commands.SetPowerControl;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.PowerControl;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;

namespace SolaxHub.Infrastructure.Mqtt.Commands;

/// <summary>
/// Turns a message on <c>&lt;TopicPrefix&gt;/inverter/set/&lt;key&gt;</c> into a command for the inverter.
/// <para>
/// It never talks Modbus: an accepted command is put on <see cref="IInverterCommandQueue"/> and runs
/// on the poll thread after the next successful poll, so its result shows up in the state topic one
/// or two polls later.
/// </para>
/// <para>
/// Power control is a dead man's switch: every accepted power control command, also an identical
/// repeat, is one write that restarts the inverter's 90 s watchdog. The hub never repeats a command
/// by itself — when the controller stops, the inverter leaves remote control on its own. The use
/// mode is the opposite: its register is EEPROM-backed, so it is written only when it differs from
/// the value read back.
/// </para>
/// </summary>
internal sealed class MqttCommandHandler
{
    private readonly MqttTopics _topics;
    private readonly InverterOptions _inverterOptions;
    private readonly MqttSourceMonitor _sourceMonitor;
    private readonly IPowerControlStateService _powerControlState;
    private readonly IInverterCommandQueue _commandQueue;
    private readonly ISender _sender;
    private readonly ILogger<MqttCommandHandler> _logger;

    // The last use mode written, and what the inverter reported at that moment (see HandleUseMode).
    private readonly Lock _useModeLock = new();
    private int? _lastWrittenUseModeCode;
    private int _readBackWhenWritten;

    public MqttCommandHandler(
        IOptions<MqttOptions> options,
        IOptions<InverterOptions> inverterOptions,
        MqttSourceMonitor sourceMonitor,
        IPowerControlStateService powerControlState,
        IInverterCommandQueue commandQueue,
        ISender sender,
        ILogger<MqttCommandHandler> logger)
    {
        _topics = new MqttTopics(options.Value);
        _inverterOptions = inverterOptions.Value;
        _sourceMonitor = sourceMonitor;
        _powerControlState = powerControlState;
        _commandQueue = commandQueue;
        _sender = sender;
        _logger = logger;
    }

    /// <summary>
    /// Validates and applies one command. Returns true when it was accepted. Returns at once: nothing
    /// here waits for the inverter.
    /// </summary>
    public bool Handle(MqttReceivedMessage message)
    {
        if (message.Topic.StartsWith(_topics.CommandPrefix, StringComparison.Ordinal) is false)
            return false;

        var key = message.Topic[_topics.CommandPrefix.Length..];
        var payload = message.Payload.Trim();

        // A retained command would be replayed on every reconnect, long after it was meant.
        if (message.Retained)
        {
            _logger.LogWarning("Ignored a retained MQTT command on {Topic}; commands must not be retained", message.Topic);
            return false;
        }

        if (MqttEntityCatalog.Find(key) is not { IsCommand: true } entity)
        {
            _logger.LogWarning("Rejected MQTT command on {Topic}: '{Key}' is not a command", message.Topic, key);
            return false;
        }

        // Not queued: the queue is only drained after a successful poll, so commands sent while the
        // inverter is unreachable (keep-alive repeats!) would pile up and be replayed in a burst.
        var latest = _sourceMonitor.Latest;
        if (latest is null || _sourceMonitor.IsOnline is false)
        {
            _logger.LogWarning("Rejected MQTT command {Key} = '{Payload}': the inverter is offline", key, payload);
            return false;
        }

        if (latest.Capabilities.Has(entity.Condition) is false)
        {
            _logger.LogWarning("Rejected MQTT command {Key} = '{Payload}': this inverter model has no controls", key, payload);
            return false;
        }

        return key switch
        {
            MqttEntityCatalog.PowerControlMode => HandlePowerControlMode(entity, payload),
            MqttEntityCatalog.PowerControlPowerTarget => HandlePowerTarget(payload),
            MqttEntityCatalog.UseMode => HandleUseMode(entity, payload, latest),
            _ => false
        };
    }

    private bool HandlePowerControlMode(MqttEntity entity, string payload)
    {
        if (entity.Enumeration!.TryCodeOf(payload, out var code) is false)
            return RejectOption(entity, payload);

        var mode = (PowerControlMode)code;
        _powerControlState.SetActiveMode(mode);

        // Before any target was commanded this sends 0 W: in power_control mode that means "no
        // exchange with the grid" until a target arrives.
        var watts = _powerControlState.PowerTargetWatts;
        _logger.LogInformation("MQTT: setting power control mode to {Mode} ({Watts} W)", payload, watts);
        _commandQueue.Enqueue(ct => _sender.Send(new SetPowerControlCommand(mode, watts), ct));
        return true;
    }

    private bool HandlePowerTarget(string payload)
    {
        var max = _inverterOptions.EffectivePowerControlMaxPower;
        if (double.TryParse(payload, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) is false
            || double.IsFinite(value) is false)
        {
            _logger.LogWarning("Rejected MQTT command {Key} = '{Payload}': not a number",
                MqttEntityCatalog.PowerControlPowerTarget, payload);
            return false;
        }

        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (rounded < -max || rounded > max)
        {
            _logger.LogWarning("Rejected MQTT command {Key} = '{Payload}': outside {Min} to {Max} W",
                MqttEntityCatalog.PowerControlPowerTarget, payload, -max, max);
            return false;
        }

        var watts = (int)rounded;
        _powerControlState.SetPowerTarget(watts);

        // No mode commanded since the hub started: remember the target, write nothing. Writing it
        // with the default mode (disabled) would switch off a remote control that is still running
        // from before a restart.
        if (_powerControlState.HasActiveMode is false)
        {
            _logger.LogInformation("MQTT: power control target {Watts} W remembered; it is sent with the next mode command", watts);
            return true;
        }

        var mode = _powerControlState.ActiveMode;
        _logger.LogInformation("MQTT: setting power control target to {Watts} W (mode {Mode})", watts, mode);
        _commandQueue.Enqueue(ct => _sender.Send(new SetPowerControlCommand(mode, watts), ct));
        return true;
    }

    private bool HandleUseMode(MqttEntity entity, string payload, MqttInverterState latest)
    {
        if (entity.Enumeration!.TryCodeOf(payload, out var code) is false)
            return RejectOption(entity, payload);

        // The register is stored in EEPROM (about 100,000 write cycles): no write when the inverter
        // already is in this mode.
        if (latest.UseModeCode == code)
        {
            _logger.LogDebug("MQTT: use mode is already {Mode}; nothing written", payload);
            return true;
        }

        lock (_useModeLock)
        {
            // Second guard: this very mode was written already and the read-back has not moved
            // since — either the write is still on its way or the inverter refuses it. Writing it
            // again on every repeat would wear the EEPROM for nothing.
            if (_lastWrittenUseModeCode == code && _readBackWhenWritten == latest.UseModeCode)
            {
                _logger.LogWarning("MQTT: use mode {Mode} was already written and the inverter still reports {Code}; " +
                                   "not written again", payload, latest.UseModeCode);
                return true;
            }

            _lastWrittenUseModeCode = code;
            _readBackWhenWritten = latest.UseModeCode;
        }

        _logger.LogInformation("MQTT: setting use mode to {Mode}", payload);
        _commandQueue.Enqueue(ct => _sender.Send(new SetInverterUseModeCodeCommand((ushort)code), ct));
        return true;
    }

    private bool RejectOption(MqttEntity entity, string payload)
    {
        _logger.LogWarning("Rejected MQTT command {Key} = '{Payload}': not one of {Options}",
            entity.Key, payload, string.Join(", ", entity.Enumeration!.Options));
        return false;
    }
}
