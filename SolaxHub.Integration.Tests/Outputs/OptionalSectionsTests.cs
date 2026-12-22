using FluentAssertions;
using Knx.Falcon;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using SolaxHub.Application.Inverter.Commands.RefreshInverterData;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Knx.Client;
using SolaxHub.Infrastructure.Knx.Requests;
using SolaxHub.Infrastructure.Knx.Services;
using SolaxHub.Infrastructure.Knx.Workers;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;
using DomainInverter = SolaxHub.Domain.Inverter.Inverter;

namespace SolaxHub.Integration.Tests.Outputs;

/// <summary>
/// Every output is optional: the hub must start and poll when an output's configuration section
/// is missing altogether, not only when it says <c>Enabled: false</c>.
/// </summary>
public class OptionalSectionsTests
{
    /// <summary>Only the inverter connection — no KnxOptions, UdpOptions, DashboardOptions or MqttOptions.</summary>
    private static Dictionary<string, string?> ModbusOnly() => new()
    {
        ["ModbusOptions:Host"] = "localhost",
        ["ModbusOptions:Port"] = "502",
        ["ModbusOptions:PollInterval"] = "0.00:00:01",
    };

    public static TheoryData<string, Dictionary<string, string?>> KnxDisabledConfigurations => new()
    {
        { "no KnxOptions section", ModbusOnly() },
        { "only KnxOptions:Enabled=false", new Dictionary<string, string?>(ModbusOnly()) { ["KnxOptions:Enabled"] = "false" } },
    };

    [Theory]
    [MemberData(nameof(KnxDisabledConfigurations))]
    public async Task Given_Knx_Disabled_Without_Knx_Options_When_Polling_Then_Nothing_Throws(
        string scenario, Dictionary<string, string?> settings)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: settings);
        var repository = fixture.ConfigureMock<IInverterRepository>(m =>
            m.Setup(r => r.ReadSnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestSnapshots.Create()));
        var sender = fixture.ServiceProvider.GetRequiredService<ISender>();

        // Act — one full poll: read, refresh the aggregate, publish to every output
        var act = () => sender.Send(new RefreshInverterDataCommand());

        // Assert
        await act.Should().NotThrowAsync(scenario);
        repository.VerifyAll();
    }

    [Theory]
    [MemberData(nameof(KnxDisabledConfigurations))]
    public async Task Given_Knx_Disabled_Without_Knx_Options_Then_Every_Knx_Service_Resolves(
        string scenario, Dictionary<string, string?> settings)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: settings);
        var provider = fixture.ServiceProvider;
        var sender = provider.GetRequiredService<ISender>();
        var address = GroupAddress.Parse("1/0/2");

        // Act
        var buffer = provider.GetRequiredService<IKnxValueBufferService>();
        var realClient = () => ActivatorUtilities.CreateInstance<KnxClient>(provider);
        var read = () => sender.Send(new KnxReadValueRequest { GroupAddress = address });
        var write = () => sender.Send(new KnxWriteValueRequest { GroupAddress = address, Value = [1] });

        // Assert — nothing is mapped, and nothing dereferences a missing dictionary
        buffer.GetKnxValues().Should().BeEmpty(scenario);
        buffer.UpdateKnxValues(DomainInverter.Create()).Should().BeEmpty(scenario);
        realClient.Should().NotThrow(scenario);
        (await read.Should().NotThrowAsync(scenario)).Which.Should().BeNull();
        await write.Should().NotThrowAsync(scenario);
    }

    [Theory]
    [MemberData(nameof(KnxDisabledConfigurations))]
    public void Given_Knx_Disabled_Without_Knx_Options_Then_No_Knx_Connection_Worker_Is_Registered(
        string scenario, Dictionary<string, string?> settings)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: settings);

        // Act
        var workers = fixture.ServiceProvider.GetServices<IHostedService>();

        // Assert
        workers.Should().NotContain(w => w is KnxConnectionWorker, scenario);
    }

    [Fact]
    public async Task Given_No_Optional_Sections_When_Inverter_Data_Refreshed_Then_Publish_Does_Not_Throw()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: ModbusOnly());
        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();

        // Act
        var act = () => publisher.Publish(new InverterDataRefreshed(TestSnapshots.Create().ToInverter()));

        // Assert
        await act.Should().NotThrowAsync();
    }
}
