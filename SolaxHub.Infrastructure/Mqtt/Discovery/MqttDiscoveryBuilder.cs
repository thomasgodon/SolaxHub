using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Common;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;

namespace SolaxHub.Infrastructure.Mqtt.Discovery;

/// <summary>
/// Builds the Home Assistant device-based discovery message: one message for the device and all
/// its entities. The hub sets no entity ids; Home Assistant derives them and the user may rename
/// them. <c>unique_id</c> is <c>&lt;device id&gt;_&lt;key&gt;</c> and never changes.
/// </summary>
internal sealed class MqttDiscoveryBuilder
{
    public const string DeviceName = "Solax inverter";
    public const string Manufacturer = "Solax";
    public const string OriginName = "SolaxHub";
    public const string OriginUrl = "https://github.com/thomasgodon/SolaxHub";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // "°C" as it is, not as \u00B0C.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly MqttTopics _topics;
    private readonly InverterOptions _inverterOptions;
    private readonly HubVersion _version;

    public MqttDiscoveryBuilder(IOptions<MqttOptions> options, IOptions<InverterOptions> inverterOptions, HubVersion version)
    {
        _topics = new MqttTopics(options.Value);
        _inverterOptions = inverterOptions.Value;
        _version = version;
    }

    public string Build(MqttDeviceInfo device, MqttCapabilities capabilities)
    {
        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("dev");
            writer.WriteStartArray("ids");
            writer.WriteStringValue(_topics.DeviceId);
            writer.WriteEndArray();
            writer.WriteString("name", DeviceName);
            writer.WriteString("mf", Manufacturer);
            if (device.Model is not null)
                writer.WriteString("mdl", device.Model);
            if (device.SerialNumber.Length > 0)
                writer.WriteString("sn", device.SerialNumber);
            writer.WriteEndObject();

            writer.WriteStartObject("o");
            writer.WriteString("name", OriginName);
            writer.WriteString("sw", _version.Value);
            writer.WriteString("url", OriginUrl);
            writer.WriteEndObject();

            // Both must say online: the hub is running and the inverter delivers data.
            writer.WriteStartArray("availability");
            WriteAvailability(writer, _topics.Status);
            WriteAvailability(writer, _topics.Availability);
            writer.WriteEndArray();
            writer.WriteString("availability_mode", "all");

            // Shared by every entity, so a number or select is never optimistic.
            writer.WriteString("state_topic", _topics.State);

            writer.WriteStartObject("cmps");
            foreach (var entity in MqttEntityCatalog.For(capabilities))
                WriteComponent(writer, entity);
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteAvailability(Utf8JsonWriter writer, string topic)
    {
        writer.WriteStartObject();
        writer.WriteString("topic", topic);
        writer.WriteEndObject();
    }

    private void WriteComponent(Utf8JsonWriter writer, MqttEntity entity)
    {
        writer.WriteStartObject(entity.Key);
        writer.WriteString("p", PlatformName(entity.Platform));
        writer.WriteString("unique_id", _topics.UniqueId(entity.Key));
        writer.WriteString("name", entity.Name);

        if (entity.Unit is not null)
            writer.WriteString("unit_of_measurement", entity.Unit);
        if (entity.DeviceClass is not null)
            writer.WriteString("device_class", entity.DeviceClass);
        if (entity.StateClass is not null)
            writer.WriteString("state_class", entity.StateClass);

        if (entity.Enumeration is not null)
        {
            writer.WriteStartArray("options");
            foreach (var option in entity.Enumeration.Options)
                writer.WriteStringValue(option);
            writer.WriteEndArray();
        }

        if (entity.IsCommand)
            writer.WriteString("command_topic", _topics.Command(entity.Key));

        if (entity.Platform is MqttPlatform.Number)
        {
            // Limits come from an option, never from one installation.
            var max = _inverterOptions.EffectivePowerControlMaxPower;
            writer.WriteNumber("min", -max);
            writer.WriteNumber("max", max);
            writer.WriteNumber("step", 1);
            writer.WriteString("mode", "box");
        }

        writer.WriteString("value_template", entity.Platform is MqttPlatform.BinarySensor
            ? $"{{{{ 'ON' if value_json.{entity.Key} else 'OFF' }}}}"
            : $"{{{{ value_json.{entity.Key} }}}}");

        if (entity.EnabledByDefault is false)
            writer.WriteBoolean("enabled_by_default", false);
        if (entity.Diagnostic)
            writer.WriteString("entity_category", "diagnostic");

        writer.WriteEndObject();
    }

    private static string PlatformName(MqttPlatform platform) => platform switch
    {
        MqttPlatform.BinarySensor => "binary_sensor",
        MqttPlatform.Select => "select",
        MqttPlatform.Number => "number",
        _ => "sensor"
    };
}
