using System.Reflection;

namespace SolaxHub.Application.Common;

/// <summary>
/// The release version of the running hub, as the build stamped it into the host assembly. Reported
/// to Home Assistant in discovery (<c>o.sw</c>).
/// </summary>
public sealed record HubVersion(string Value)
{
    /// <summary>
    /// Reads the informational version (for example <c>2.0.0</c> or <c>0.0.0-sha-a1b2c3d</c>) and drops
    /// the <c>+&lt;commit&gt;</c> build metadata the SDK appends.
    /// </summary>
    public static HubVersion FromAssembly(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return new HubVersion(assembly.GetName().Version?.ToString(3) ?? "0.0.0");

        var metadataAt = informational.IndexOf('+');
        return new HubVersion(metadataAt > 0 ? informational[..metadataAt] : informational);
    }
}
