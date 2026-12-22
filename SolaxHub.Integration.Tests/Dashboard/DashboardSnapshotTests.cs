using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using SolaxHub.Application.Dashboard;
using SolaxHub.Application.Dashboard.Options;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Dashboard;

public class DashboardSnapshotTests
{
    [Fact]
    public async Task Given_Dashboard_Enabled_When_Inverter_Data_Refreshed_Then_Broadcaster_Publishes_Snapshot()
    {
        // Arrange
        var fixture = new SolaxHubFixture(services =>
            services.Configure<DashboardOptions>(o => o.Enabled = true));

        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var broadcaster = fixture.ServiceProvider.GetRequiredService<IInverterSnapshotBroadcaster>();

        // Act
        await publisher.Publish(new InverterDataRefreshed(SolaxHub.Domain.Inverter.Inverter.Create()));

        // Assert
        broadcaster.Latest.Should().NotBeNull();
        broadcaster.Latest.Should().Contain("\"connections\"");
        broadcaster.Latest.Should().Contain("\"battery\"");
    }

    [Theory]
    [InlineData(false, false, "\"mqtt\":{\"enabled\":false,\"connected\":false}")]
    [InlineData(false, true, "\"mqtt\":{\"enabled\":false,\"connected\":false}")]
    [InlineData(true, false, "\"mqtt\":{\"enabled\":true,\"connected\":false}")]
    [InlineData(true, true, "\"mqtt\":{\"enabled\":true,\"connected\":true}")]
    public async Task Given_Mqtt_State_When_Inverter_Data_Refreshed_Then_Snapshot_Shows_Disabled_Connected_Or_Disconnected(
        bool enabled, bool connected, string expected)
    {
        // Arrange
        var fixture = new SolaxHubFixture(services =>
        {
            services.Configure<DashboardOptions>(o => o.Enabled = true);
            services.Configure<MqttOptions>(o => o.Enabled = enabled);
        });
        fixture.ServiceProvider.GetRequiredService<Mock<IMqttBrokerClient>>()
            .SetupGet(c => c.IsConnected).Returns(connected);

        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var broadcaster = fixture.ServiceProvider.GetRequiredService<IInverterSnapshotBroadcaster>();

        // Act
        await publisher.Publish(new InverterDataRefreshed(SolaxHub.Domain.Inverter.Inverter.Create()));

        // Assert
        broadcaster.Latest.Should().Contain(expected);
    }

    [Fact]
    public async Task Given_Dashboard_Disabled_When_Inverter_Data_Refreshed_Then_Broadcaster_Stays_Empty()
    {
        // Arrange — DashboardOptions.Enabled defaults to false (no override).
        var fixture = new SolaxHubFixture();

        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var broadcaster = fixture.ServiceProvider.GetRequiredService<IInverterSnapshotBroadcaster>();

        // Act
        await publisher.Publish(new InverterDataRefreshed(SolaxHub.Domain.Inverter.Inverter.Create()));

        // Assert
        broadcaster.Latest.Should().BeNull();
    }
}
