using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SolaxHub.Infrastructure.Mqtt;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Workers;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

public class MqttOptionsTests
{
    private static MqttOptions Bind(Dictionary<string, string?> settings)
        => new ConfigurationBuilder().AddInMemoryCollection(settings).Build()
            .GetSection(nameof(MqttOptions)).Get<MqttOptions>() ?? new MqttOptions();

    [Fact]
    public void Given_No_Section_Then_Defaults_Are_Those_Of_The_Contract()
    {
        // Act
        var options = Bind(new());

        // Assert
        options.Enabled.Should().BeTrue("MQTT is the default output");
        options.HasHost.Should().BeFalse();
        options.IsActive.Should().BeFalse("there is no broker to go to yet");
        options.UseTls.Should().BeFalse();
        options.AllowUntrustedCertificates.Should().BeFalse();
        options.EffectivePort.Should().Be(1883);
        options.EffectiveTopicPrefix.Should().Be("solaxhub");
        options.EffectiveClientId.Should().Be("solaxhub");
        options.DiscoveryEnabled.Should().BeTrue();
        options.EffectiveDiscoveryPrefix.Should().Be("homeassistant");
        options.MinPublishInterval.Should().Be(TimeSpan.FromSeconds(1));
        options.HeartbeatInterval.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Given_Only_A_Topic_Prefix_Then_Client_Id_Follows_It()
    {
        // Act
        var options = Bind(new() { ["MqttOptions:TopicPrefix"] = "garage" });

        // Assert
        options.EffectiveClientId.Should().Be("garage");
    }

    [Fact]
    public void Given_An_Explicit_Client_Id_Then_It_Wins()
    {
        // Act
        var options = Bind(new() { ["MqttOptions:TopicPrefix"] = "garage", ["MqttOptions:ClientId"] = "hub-1" });

        // Assert
        options.EffectiveClientId.Should().Be("hub-1");
    }

    [Theory]
    [InlineData(false, null, 1883)]
    [InlineData(true, null, 8883)]
    [InlineData(false, 11883, 11883)]
    [InlineData(true, 1883, 1883)]
    public void Given_Tls_And_Port_Then_Effective_Port_Is(bool useTls, int? port, int expected)
    {
        // Arrange
        var settings = new Dictionary<string, string?> { ["MqttOptions:UseTls"] = useTls.ToString() };
        if (port is not null)
            settings["MqttOptions:Port"] = port.Value.ToString();

        // Act
        var options = Bind(settings);

        // Assert
        options.EffectivePort.Should().Be(expected);
    }

    [Fact]
    public void Given_Blank_Values_As_An_Empty_Environment_Variable_Gives_Them_Then_Defaults_Apply()
    {
        // Act
        var options = Bind(new()
        {
            ["MqttOptions:Host"] = "",
            ["MqttOptions:Port"] = "",
            ["MqttOptions:TopicPrefix"] = " ",
            ["MqttOptions:ClientId"] = "",
            ["MqttOptions:Password"] = "",
        });

        // Assert
        options.HasHost.Should().BeFalse();
        options.HasPassword.Should().BeFalse();
        options.EffectivePort.Should().Be(1883);
        options.EffectiveTopicPrefix.Should().Be("solaxhub");
        options.EffectiveClientId.Should().Be("solaxhub");
    }

    [Fact]
    public void Given_Default_Prefixes_Then_Topics_Are_Those_Of_The_Contract()
    {
        // Act
        var topics = new MqttTopics(new MqttOptions());

        // Assert
        topics.DeviceId.Should().Be("solaxhub_inverter");
        topics.Status.Should().Be("solaxhub/status");
        topics.Availability.Should().Be("solaxhub/inverter/availability");
        topics.State.Should().Be("solaxhub/inverter/state");
        topics.CommandFilter.Should().Be("solaxhub/inverter/set/+");
        topics.Command("use_mode").Should().Be("solaxhub/inverter/set/use_mode");
        topics.DiscoveryStatus.Should().Be("homeassistant/status");
        topics.DiscoveryConfig.Should().Be("homeassistant/device/solaxhub_inverter/config");
        topics.UniqueId("battery_power").Should().Be("solaxhub_inverter_battery_power");
    }

    [Fact]
    public void Given_Mqtt_Disabled_Then_No_Worker_Is_Registered()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: new Dictionary<string, string?>
        {
            ["ModbusOptions:Host"] = "localhost",
            ["MqttOptions:Enabled"] = "false",
        });

        // Act
        var workers = fixture.ServiceProvider.GetServices<IHostedService>();

        // Assert — the client is still there for the dashboard, but nothing will ever connect it
        workers.Should().NotContain(w => w is MqttWorker);
        fixture.ServiceProvider.GetRequiredService<IMqttBrokerClient>().Should().NotBeNull();
        fixture.ServiceProvider.GetRequiredService<IOptions<MqttOptions>>().Value.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Given_No_Mqtt_Section_Then_Mqtt_Is_On_And_The_Worker_Is_Registered()
    {
        // Arrange — MQTT is the default output: no section means enabled, without a broker host
        var fixture = new SolaxHubFixture(settings: new Dictionary<string, string?>
        {
            ["ModbusOptions:Host"] = "localhost",
        });

        // Act
        var workers = fixture.ServiceProvider.GetServices<IHostedService>();
        var options = fixture.ServiceProvider.GetRequiredService<IOptions<MqttOptions>>().Value;

        // Assert — the worker is what says, once, that the host is missing
        workers.Should().ContainSingle(w => w is MqttWorker);
        options.Enabled.Should().BeTrue();
        options.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Given_Mqtt_Enabled_Then_The_Worker_Is_Registered()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: new Dictionary<string, string?>
        {
            ["ModbusOptions:Host"] = "localhost",
            ["MqttOptions:Enabled"] = "true",
            ["MqttOptions:Host"] = "broker.example.lan",
        });

        // Act
        var workers = fixture.ServiceProvider.GetServices<IHostedService>();

        // Assert
        workers.Should().ContainSingle(w => w is MqttWorker);
    }
}
