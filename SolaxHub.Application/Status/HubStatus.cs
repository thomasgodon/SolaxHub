using System.Text.Json;

namespace SolaxHub.Application.Status;

/// <summary>
/// The connections of the hub at one moment, as the dashboard's <c>/api/status</c> serves them:
/// the source (the inverter over Modbus) and every output that is switched on. It is built when it
/// is asked for and does not travel with the readings, so it also changes while the inverter is
/// silent. It holds no host name and no credential.
/// </summary>
public sealed record HubStatus(SourceStatusDto Source, IReadOnlyList<OutputStatusDto> Outputs)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Outputs that are not enabled are left out; the others keep their registration order.</summary>
    public static HubStatus From(ISourceStatus source, IEnumerable<IOutputStatus> outputs) => new(
        new SourceStatusDto(source.Name, source.Connected),
        outputs
            .Where(output => output.Enabled)
            .Select(output => new OutputStatusDto(
                output.Name,
                output.Configured,
                // An output without a host cannot be connected, whatever its client says.
                output.Configured && output.Connected,
                output.Connectionless))
            .ToList());

    /// <summary>The JSON the endpoint serves: camelCase, one line.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <param name="Name">"Modbus".</param>
/// <param name="Connected">The most recent poll was answered.</param>
public sealed record SourceStatusDto(string Name, bool Connected);

/// <param name="Name">"KNX", "UDP", "MQTT".</param>
/// <param name="Configured">False: enabled, but without a host.</param>
/// <param name="Connected">The connection is up; for a connectionless output, it is on.</param>
/// <param name="Connectionless">There is no connection to be up or down (UDP).</param>
public sealed record OutputStatusDto(string Name, bool Configured, bool Connected, bool Connectionless);
