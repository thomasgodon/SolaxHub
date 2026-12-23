using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.Status;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Knx.Client;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Integration.Tests.Fixtures;
using SolaxHub.Integration.Tests.Fixtures.Extensions;
using SolaxHub.Workers;
using Xunit;

namespace SolaxHub.Integration.Tests.Dashboard;

/// <summary>
/// What <c>/api/status</c> serves: the source (Modbus) and every output that is switched on. The
/// endpoint writes <see cref="HubStatus.ToJson"/> and nothing else, so these tests read the same
/// text a browser gets.
/// </summary>
public class HubStatusTests
{
    /// <summary>The inverter connection and nothing else: every output off.</summary>
    private static Dictionary<string, string?> AllOutputsOff() => new()
    {
        ["ModbusOptions:Host"] = "inverter.example.lan",
        ["ModbusOptions:Port"] = "502",
        ["ModbusOptions:PollInterval"] = "0.00:00:01",
        ["KnxOptions:Enabled"] = "false",
        ["UdpOptions:Enabled"] = "false",
        ["MqttOptions:Enabled"] = "false",
    };

    private static Dictionary<string, string?> With(params (string Key, string? Value)[] settings)
    {
        var all = AllOutputsOff();
        foreach (var (key, value) in settings)
            all[key] = value;
        return all;
    }

    private static string StatusJson(SolaxHubFixture fixture) => HubStatus.From(
        fixture.ServiceProvider.GetRequiredService<ISourceStatus>(),
        fixture.ServiceProvider.GetServices<IOutputStatus>()).ToJson();

    // --- outputs ---

    [Fact]
    public void Given_No_Output_Enabled_Then_The_Status_Is_The_Source_Alone()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: AllOutputsOff());

        // Act
        var json = StatusJson(fixture);

        // Assert — the whole document: nothing else is in it
        json.Should().Be("{\"source\":{\"name\":\"Modbus\",\"connected\":false},\"outputs\":[]}");
    }

    [Theory]
    [InlineData(false, "broker.example.lan", false, null)]
    [InlineData(false, "broker.example.lan", true, null)]
    [InlineData(true, null, false, "{\"name\":\"MQTT\",\"configured\":false,\"connected\":false,\"connectionless\":false}")]   // the default
    [InlineData(true, null, true, "{\"name\":\"MQTT\",\"configured\":false,\"connected\":false,\"connectionless\":false}")]
    [InlineData(true, "broker.example.lan", false, "{\"name\":\"MQTT\",\"configured\":true,\"connected\":false,\"connectionless\":false}")]
    [InlineData(true, "broker.example.lan", true, "{\"name\":\"MQTT\",\"configured\":true,\"connected\":true,\"connectionless\":false}")]
    public void Given_Mqtt_State_Then_The_Status_Leaves_It_Out_Or_Shows_Not_Configured_Connecting_Or_Connected(
        bool enabled, string? host, bool connected, string? expected)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: With(
            ("MqttOptions:Enabled", enabled ? "true" : "false"),
            ("MqttOptions:Host", host)));
        fixture.ConfigureMock<IMqttBrokerClient>(m => m.SetupGet(c => c.IsConnected).Returns(connected));

        // Act
        var json = StatusJson(fixture);

        // Assert
        if (expected is null)
            json.Should().NotContain("MQTT");
        else
            json.Should().Contain($"\"outputs\":[{expected}]");
    }

    [Fact]
    public void Given_No_Mqtt_Section_Then_Mqtt_Is_Shown_As_Not_Configured()
    {
        // Arrange — MQTT is on by default; a hub that was never given a broker shows that, greyed.
        var settings = AllOutputsOff();
        settings.Remove("MqttOptions:Enabled");
        var fixture = new SolaxHubFixture(settings: settings);

        // Act
        var json = StatusJson(fixture);

        // Assert
        json.Should().Contain("\"outputs\":[{\"name\":\"MQTT\",\"configured\":false,\"connected\":false,\"connectionless\":false}]");
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(false, true, null)]
    [InlineData(true, false, "{\"name\":\"KNX\",\"configured\":true,\"connected\":false,\"connectionless\":false}")]
    [InlineData(true, true, "{\"name\":\"KNX\",\"configured\":true,\"connected\":true,\"connectionless\":false}")]
    public void Given_Knx_State_Then_The_Status_Leaves_It_Out_Or_Shows_Connecting_Or_Connected(
        bool enabled, bool connected, string? expected)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: With(
            ("KnxOptions:Enabled", enabled ? "true" : "false"),
            ("KnxOptions:Host", "knx.example.lan")));
        fixture.ConfigureMock<IKnxClient>(m => m.SetupGet(c => c.IsConnected).Returns(connected));

        // Act
        var json = StatusJson(fixture);

        // Assert
        if (expected is null)
            json.Should().NotContain("KNX");
        else
            json.Should().Contain($"\"outputs\":[{expected}]");
    }

    [Theory]
    [InlineData(false, "udp.example.lan", null)]
    // UDP has no connection: with somewhere to send to it is simply on.
    [InlineData(true, "udp.example.lan", "{\"name\":\"UDP\",\"configured\":true,\"connected\":true,\"connectionless\":true}")]
    [InlineData(true, null, "{\"name\":\"UDP\",\"configured\":false,\"connected\":false,\"connectionless\":true}")]
    [InlineData(true, " ", "{\"name\":\"UDP\",\"configured\":false,\"connected\":false,\"connectionless\":true}")]
    public void Given_Udp_State_Then_The_Status_Leaves_It_Out_Or_Shows_On_Or_Not_Configured(
        bool enabled, string? host, string? expected)
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: With(
            ("UdpOptions:Enabled", enabled ? "true" : "false"),
            ("UdpOptions:Host", host)));

        // Act
        var json = StatusJson(fixture);

        // Assert
        if (expected is null)
            json.Should().NotContain("UDP");
        else
            json.Should().Contain($"\"outputs\":[{expected}]");
    }

    [Fact]
    public void Given_Every_Output_Enabled_Then_They_Come_In_The_Order_Knx_Udp_Mqtt()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: With(
            ("KnxOptions:Enabled", "true"),
            ("KnxOptions:Host", "knx.example.lan"),
            ("UdpOptions:Enabled", "true"),
            ("UdpOptions:Host", "udp.example.lan"),
            ("MqttOptions:Enabled", "true"),
            ("MqttOptions:Host", "broker.example.lan")));

        // Act
        var status = HubStatus.From(
            fixture.ServiceProvider.GetRequiredService<ISourceStatus>(),
            fixture.ServiceProvider.GetServices<IOutputStatus>());

        // Assert
        status.Source.Name.Should().Be("Modbus");
        status.Outputs.Select(o => o.Name).Should().Equal("KNX", "UDP", "MQTT");
    }

    [Fact]
    public void Given_Hosts_And_Credentials_Then_The_Status_Holds_None_Of_Them()
    {
        // Arrange
        var fixture = new SolaxHubFixture(settings: With(
            ("KnxOptions:Enabled", "true"),
            ("KnxOptions:Host", "knx.example.lan"),
            ("UdpOptions:Enabled", "true"),
            ("UdpOptions:Host", "udp.example.lan"),
            ("MqttOptions:Enabled", "true"),
            ("MqttOptions:Host", "broker.example.lan"),
            ("MqttOptions:Username", "some-user"),
            ("MqttOptions:Password", "some-password")));

        // Act
        var json = StatusJson(fixture);

        // Assert
        json.Should().NotContain("example.lan");
        json.Should().NotContain("some-user");
        json.Should().NotContain("some-password");
        json.ToLowerInvariant().Should().NotContain("host").And.NotContain("user").And.NotContain("password");
    }

    // --- the source: "connected" is "the most recent poll was answered" ---

    private sealed class Polling
    {
        public Polling(bool modbusConnected = true)
        {
            Fixture = new SolaxHubFixture(
                services => services.ReplaceWithMock<ISolaxModbusClient>(ServiceLifetime.Singleton),
                AllOutputsOff());
            Modbus = Fixture.ConfigureMock<ISolaxModbusClient>(m => m.SetupGet(c => c.IsConnected).Returns(modbusConnected));
            Repository = Fixture.ServiceProvider.GetRequiredService<Mock<IInverterRepository>>();
            Source = Fixture.ServiceProvider.GetRequiredService<ISourceStatus>();
            Worker = ActivatorUtilities.CreateInstance<InverterPollingWorker>(Fixture.ServiceProvider);
        }

        public SolaxHubFixture Fixture { get; }
        public Mock<ISolaxModbusClient> Modbus { get; }
        public Mock<IInverterRepository> Repository { get; }
        public ISourceStatus Source { get; }
        public InverterPollingWorker Worker { get; }

        public void InverterAnswers() => Repository
            .Setup(r => r.ReadSnapshotAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestSnapshots.Create());

        public void InverterIsSilent() => Repository
            .Setup(r => r.ReadSnapshotAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("no answer"));
    }

    [Fact]
    public void Given_No_Poll_Yet_Then_Modbus_Is_Not_Connected()
    {
        // Arrange — the library says "connected"; nothing has answered yet
        var polling = new Polling(modbusConnected: true);

        // Assert
        polling.Source.Connected.Should().BeFalse();
        StatusJson(polling.Fixture).Should().StartWith("{\"source\":{\"name\":\"Modbus\",\"connected\":false}");
    }

    [Fact]
    public async Task Given_An_Answered_Poll_Then_Modbus_Is_Connected()
    {
        // Arrange
        var polling = new Polling();
        polling.InverterAnswers();

        // Act
        await polling.Worker.PollOnceAsync(CancellationToken.None);

        // Assert
        polling.Source.Connected.Should().BeTrue();
        StatusJson(polling.Fixture).Should().StartWith("{\"source\":{\"name\":\"Modbus\",\"connected\":true}");
    }

    [Fact]
    public async Task Given_A_Failed_Poll_Then_Modbus_Is_Not_Connected_Until_The_Inverter_Answers_Again()
    {
        // Arrange
        var polling = new Polling();
        polling.InverterAnswers();
        await polling.Worker.PollOnceAsync(CancellationToken.None);

        // Act — the socket still looks connected to the library, but the inverter is silent
        polling.InverterIsSilent();
        var failing = () => polling.Worker.PollOnceAsync(CancellationToken.None);

        // Assert — a failed cycle does not throw, and the status says so at once
        await failing.Should().NotThrowAsync();
        polling.Modbus.Object.IsConnected.Should().BeTrue();
        polling.Source.Connected.Should().BeFalse();

        // Act — and back
        polling.InverterAnswers();
        await polling.Worker.PollOnceAsync(CancellationToken.None);

        // Assert
        polling.Source.Connected.Should().BeTrue();
    }

    [Fact]
    public async Task Given_A_Connection_That_Cannot_Be_Made_Then_Modbus_Is_Not_Connected()
    {
        // Arrange
        var polling = new Polling(modbusConnected: false);
        polling.Modbus
            .Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("connection refused"));

        // Act
        await polling.Worker.PollOnceAsync(CancellationToken.None);

        // Assert — the inverter was never asked
        polling.Source.Connected.Should().BeFalse();
        polling.Repository.Verify(r => r.ReadSnapshotAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Given_A_Command_That_Fails_After_An_Answered_Poll_Then_Modbus_Stays_Connected()
    {
        // Arrange — the read was answered; what a queued command does afterwards is not the poll
        var polling = new Polling();
        polling.InverterAnswers();
        polling.Fixture.ServiceProvider.GetRequiredService<IInverterCommandQueue>()
            .Enqueue(_ => throw new InvalidOperationException("write refused"));

        // Act
        await polling.Worker.PollOnceAsync(CancellationToken.None);

        // Assert
        polling.Source.Connected.Should().BeTrue();
    }
}
