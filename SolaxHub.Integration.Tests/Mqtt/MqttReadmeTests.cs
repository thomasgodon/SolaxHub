using System.Text.RegularExpressions;
using FluentAssertions;
using SolaxHub.Application.Common;
using SolaxHub.Infrastructure.Mqtt.State;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>
/// Story 7: the README is the documentation of a public interface, so it must list exactly what the
/// catalogue offers. A key that is added, renamed or removed without the README fails here.
/// </summary>
public partial class MqttReadmeTests
{
    private const string Start = "<!-- mqtt-keys:start -->";
    private const string End = "<!-- mqtt-keys:end -->";

    [GeneratedRegex(@"^\| `(?<key>[a-z0-9_]+)` \| (?<unit>[^|]*?) \|", RegexOptions.Multiline)]
    private static partial Regex KeyRow();

    private static string ReadReadme()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && File.Exists(Path.Combine(directory.FullName, "SolaxHub.sln")) is false)
            directory = directory.Parent;

        directory.Should().NotBeNull("the tests run from inside the repository");
        return File.ReadAllText(Path.Combine(directory!.FullName, "README.md"));
    }

    private static List<(string Key, string Unit)> ReadmeKeys()
    {
        var readme = ReadReadme();
        var start = readme.IndexOf(Start, StringComparison.Ordinal);
        var end = readme.IndexOf(End, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the README marks its key tables with {0}", Start);
        end.Should().BeGreaterThan(start, "the README closes its key tables with {0}", End);

        return KeyRow().Matches(readme[start..end])
            .Select(m => (m.Groups["key"].Value, m.Groups["unit"].Value.Trim()))
            .ToList();
    }

    [Fact]
    public void Given_The_Catalogue_Then_The_Readme_Lists_Exactly_Its_Keys_In_The_Same_Order()
    {
        // Act
        var documented = ReadmeKeys().Select(k => k.Key);

        // Assert
        documented.Should().Equal(MqttEntityCatalog.Entities.Select(e => e.Key));
    }

    [Fact]
    public void Given_An_Entity_With_A_Unit_Then_The_Readme_States_That_Unit()
    {
        // Arrange
        var documented = ReadmeKeys().ToDictionary(k => k.Key, k => k.Unit);

        // Assert
        foreach (var entity in MqttEntityCatalog.Entities.Where(e => e.Unit is not null))
            documented[entity.Key].Should().Be(entity.Unit, "that is the unit of {0}", entity.Key);
    }

    [Fact]
    public void Given_The_Enumerations_Then_The_Readme_Names_Every_Option_Value()
    {
        // Arrange
        var readme = ReadReadme();
        var options = MqttEnumerations.InverterStatus.Options
            .Concat(MqttEnumerations.LockState.Options)
            .Concat(MqttEnumerations.UseMode.Options)
            .Concat(MqttEnumerations.PowerControlMode.Options);

        // Assert
        foreach (var option in options)
            readme.Should().Contain($"`{option}`");
    }

    [Fact]
    public void Given_The_Host_Assembly_Then_The_Hub_Version_Carries_No_Build_Metadata()
    {
        // Act — the version discovery reports as o.sw
        var version = HubVersion.FromAssembly(typeof(SolaxHub.Dashboard.DashboardEndpoints).Assembly);

        // Assert
        version.Value.Should().NotBeNullOrWhiteSpace().And.NotContain("+");
    }
}
