using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.PowerControl;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Mqtt.Services;

namespace SolaxHub.Infrastructure.Mqtt.State;

/// <summary>
/// Turns the inverter aggregate, as it is right after a poll, into the immutable state the MQTT
/// worker publishes. Runs on the poll thread and touches no network.
/// </summary>
internal sealed class MqttStateBuilder
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // Keep "°" and friends readable; the payload is JSON on a wire, not HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IPowerControlStateService _powerControlState;
    private readonly InverterOptions _inverterOptions;

    public MqttStateBuilder(IPowerControlStateService powerControlState, IOptions<InverterOptions> inverterOptions)
    {
        _powerControlState = powerControlState;
        _inverterOptions = inverterOptions.Value;
    }

    public MqttInverterState Build(Inverter inverter)
    {
        var capabilities = MqttCapabilities.From(inverter, _inverterOptions);
        var context = new MqttStateContext(
            inverter,
            _powerControlState.HasPowerTarget ? _powerControlState.PowerTargetWatts : null);

        return new MqttInverterState(
            StateJson: BuildJson(context, capabilities),
            Device: new MqttDeviceInfo(CleanSerial(inverter.SerialNumber), ModelName(inverter.Type)),
            Capabilities: capabilities,
            UseModeCode: inverter.UseModeCode);
    }

    /// <summary>One flat JSON object: exactly the keys this installation has, in catalogue order.</summary>
    private static string BuildJson(MqttStateContext context, MqttCapabilities capabilities)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var entity in MqttEntityCatalog.For(capabilities))
                WriteValue(writer, entity.Key, entity.Value(context));
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteValue(Utf8JsonWriter writer, string key, object? value)
    {
        switch (value)
        {
            // A value the hub does not know is null, never 0.
            case null: writer.WriteNull(key); break;
            case string text: writer.WriteString(key, text); break;
            case bool flag: writer.WriteBoolean(key, flag); break;
            case double number: writer.WriteNumber(key, number); break;
            case byte or short or ushort or int or uint or long: writer.WriteNumber(key, Convert.ToInt64(value)); break;
            default: throw new InvalidOperationException($"Entity '{key}' produced a value of type {value.GetType().Name}");
        }
    }

    /// <summary>The serial is 14 ASCII bytes; whether it carries padding is unverified, so both kinds are cut.</summary>
    private static string CleanSerial(string serialNumber) => serialNumber.Trim('\0', ' ');

    /// <summary>Solax's model name; null for a model the hub does not recognise (<c>mdl</c> is then left out).</summary>
    private static string? ModelName(InverterType type) => type switch
    {
        InverterType.X1HybridG4 => "X1-Hybrid-G4",
        InverterType.X3HybridG4 => "X3-Hybrid-G4",
        _ => null
    };
}
