using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Workers;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>Story 2: the worker connects, says the hub is alive, and reconnects by itself.</summary>
public class MqttWorkerConnectionTests
{
    [Fact]
    public async Task Given_A_Reachable_Broker_When_Running_Then_It_Connects_With_A_Clean_Session_A_Will_And_Says_Online()
    {
        // Arrange
        var harness = new MqttWorkerHarness();

        // Act
        var delay = await harness.RunOnceAsync();

        // Assert
        var settings = harness.ConnectAttempts.Should().ContainSingle().Subject;
        settings.Host.Should().Be("broker.example.lan");
        settings.Port.Should().Be(1883);
        settings.ClientId.Should().Be("solaxhub");
        settings.CleanSession.Should().BeTrue();
        settings.UseTls.Should().BeFalse();
        settings.WillTopic.Should().Be("solaxhub/status");
        settings.WillPayload.Should().Be("offline");
        settings.WillQos.Should().Be(MqttQos.AtLeastOnce);
        settings.WillRetain.Should().BeTrue();

        harness.Published.First().Should().Be(
            new MqttWorkerHarness.PublishedMessage("solaxhub/status", "online", MqttQos.AtLeastOnce, true));
        delay.Should().Be(MqttWorker.TickInterval);
    }

    [Fact]
    public async Task Given_A_Connected_Worker_When_Running_Again_Then_It_Does_Not_Connect_Twice()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.RunOnceAsync();

        // Act
        await harness.RunOnceAsync();
        await harness.RunOnceAsync();

        // Assert
        harness.ConnectAttempts.Should().ContainSingle();
        harness.PublishedTo("solaxhub/status").Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]   // without TLS there is no check to skip
    public async Task Given_Tls_Options_Then_The_Client_Gets_Them(bool useTls, bool allowUntrusted, bool expectedSkipCheck)
    {
        // Arrange
        var harness = new MqttWorkerHarness(o =>
        {
            o.UseTls = useTls;
            o.AllowUntrustedCertificates = allowUntrusted;
        });

        // Act
        await harness.RunOnceAsync();

        // Assert
        var settings = harness.ConnectAttempts.Single();
        settings.UseTls.Should().Be(useTls);
        settings.Port.Should().Be(useTls ? 8883 : 1883);
        settings.AllowUntrustedCertificates.Should().Be(expectedSkipCheck);
        settings.CaCertificates.Should().BeNull();
    }

    [Fact]
    public async Task Given_Allow_Untrusted_Certificates_Then_One_Warning_Says_The_Identity_Is_Not_Verified()
    {
        // Arrange
        var harness = new MqttWorkerHarness(o =>
        {
            o.UseTls = true;
            o.AllowUntrustedCertificates = true;
        });

        // Act
        await harness.RunOnceAsync();
        harness.DropConnection();
        await harness.RunOnceAsync();

        // Assert
        harness.Logger.Messages(LogLevel.Warning).Should().ContainSingle(m => m.Contains("identity is not verified"));
    }

    [Fact]
    public async Task Given_A_Ca_Certificate_Path_Then_The_Client_Gets_The_Ca()
    {
        // Arrange
        using var pki = new TestPki();
        var path = pki.WriteCaPem();
        try
        {
            var harness = new MqttWorkerHarness(o =>
            {
                o.UseTls = true;
                o.CaCertificatePath = path;
            });

            // Act
            await harness.RunOnceAsync();

            // Assert
            var settings = harness.ConnectAttempts.Single();
            settings.CaCertificatePath.Should().Be(path);
            settings.CaCertificates.Should().ContainSingle().Which.Thumbprint.Should().Be(pki.Ca.Thumbprint);
            settings.AllowUntrustedCertificates.Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Given_A_Ca_Certificate_Path_That_Does_Not_Exist_Then_One_Error_And_No_Connection_Attempt()
    {
        // Arrange
        var harness = new MqttWorkerHarness(o =>
        {
            o.UseTls = true;
            o.CaCertificatePath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.crt");
        });

        // Act
        var first = await harness.RunOnceAsync();
        var second = await harness.RunOnceAsync();

        // Assert — the hub runs on without MQTT
        harness.ConnectAttempts.Should().BeEmpty();
        harness.Logger.Messages(LogLevel.Error).Should().ContainSingle(m => m.Contains("CaCertificatePath"));
        first.Should().Be(Timeout.InfiniteTimeSpan);
        second.Should().Be(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public async Task Given_No_Host_Then_One_Warning_And_No_Connection_Attempt()
    {
        // Arrange — the default: MQTT on, no broker host
        var harness = new MqttWorkerHarness(o => o.Host = " ");

        // Act
        await harness.RunOnceAsync();
        await harness.RunOnceAsync();

        // Assert — a warning that says what to do, not an error: a hub that does not use MQTT lands here
        harness.ConnectAttempts.Should().BeEmpty();
        harness.Logger.Messages(LogLevel.Error).Should().BeEmpty();
        harness.Logger.Messages(LogLevel.Warning).Should().ContainSingle(m =>
            m.Contains("MqttOptions:Host") && m.Contains("MqttOptions__Enabled=false"));
    }

    [Theory]
    [InlineData(true, false, "mqtt.example.com", true)]     // password, plain, another host
    [InlineData(true, false, "192.168.1.10", true)]
    [InlineData(true, false, "mosquitto", true)]            // compose service name: cannot be told apart
    [InlineData(false, false, "mqtt.example.com", false)]   // no password
    [InlineData(true, true, "mqtt.example.com", false)]     // TLS
    [InlineData(true, false, "localhost", false)]           // own machine
    [InlineData(true, false, "127.0.0.1", false)]
    [InlineData(true, false, "host.docker.internal", false)]
    public async Task Given_Password_Tls_And_Host_Then_The_Plain_Password_Warning_Is(
        bool withPassword, bool useTls, string host, bool expectWarning)
    {
        // Arrange
        var harness = new MqttWorkerHarness(o =>
        {
            o.Host = host;
            o.UseTls = useTls;
            o.Username = "solaxhub";
            o.Password = withPassword ? MqttWorkerHarness.Password : null;
        });

        // Act
        await harness.RunOnceAsync();

        // Assert
        harness.Logger.Messages(LogLevel.Warning).Count(m => m.Contains("without encryption"))
            .Should().Be(expectWarning ? 1 : 0);
    }

    [Fact]
    public async Task Given_Several_Reconnects_Then_The_Plain_Password_Warning_Is_Logged_Once()
    {
        // Arrange
        var harness = new MqttWorkerHarness(o =>
        {
            o.Username = "solaxhub";
            o.Password = MqttWorkerHarness.Password;
        });

        // Act
        await harness.RunOnceAsync();
        harness.DropConnection();
        await harness.RunOnceAsync();
        harness.DropConnection();
        await harness.RunOnceAsync();

        // Assert
        harness.ConnectAttempts.Should().HaveCount(3);
        harness.Logger.Messages(LogLevel.Warning).Should().ContainSingle(m => m.Contains("without encryption"));
    }

    [Fact]
    public async Task Given_An_Unreachable_Broker_Then_Retries_Back_Off_From_1s_To_30s_And_Nothing_Escapes()
    {
        // Arrange
        var harness = new MqttWorkerHarness { ConnectFailure = new InvalidOperationException("connection refused") };

        // Act
        var delays = new List<double>();
        for (var i = 0; i < 7; i++)
            delays.Add((await harness.RunOnceAsync()).TotalSeconds);

        // Assert
        delays.Should().Equal(1, 2, 4, 8, 16, 30, 30);
        harness.ConnectAttempts.Should().HaveCount(7);
        harness.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Given_A_Broker_That_Comes_Back_Then_The_Backoff_Starts_Over()
    {
        // Arrange
        var harness = new MqttWorkerHarness { ConnectFailure = new InvalidOperationException("connection refused") };
        await harness.RunOnceAsync();
        await harness.RunOnceAsync();
        await harness.RunOnceAsync();

        // Act — the broker is back, then lost again
        harness.ConnectFailure = null;
        var connected = await harness.RunOnceAsync();
        harness.DropConnection();
        harness.ConnectFailure = new InvalidOperationException("connection refused");
        var afterLoss = await harness.RunOnceAsync();

        // Assert
        connected.Should().Be(MqttWorker.TickInterval);
        afterLoss.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Given_A_Publish_That_Throws_Then_The_Worker_Disconnects_And_Reconnects_After_The_Backoff()
    {
        // Arrange
        var harness = new MqttWorkerHarness { PublishFailure = new InvalidOperationException("broker went away") };

        // Act
        var act = () => harness.RunOnceAsync();

        // Assert — no exception escapes, the connection is closed and retried
        var delay = (await act.Should().NotThrowAsync()).Subject;
        delay.Should().Be(TimeSpan.FromSeconds(1));
        harness.Client.Verify(c => c.DisconnectAsync(It.IsAny<CancellationToken>()), Times.Once);

        harness.PublishFailure = null;
        await harness.RunOnceAsync();
        harness.ConnectAttempts.Should().HaveCount(2);
        harness.PublishedTo("solaxhub/status").Should().ContainSingle(m => m.Payload == "online");
    }

    [Fact]
    public async Task Given_A_Clean_Shutdown_Then_The_Hub_Publishes_Offline_Itself_And_Disconnects()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.RunOnceAsync();

        // Act
        await harness.Worker.ShutdownAsync();

        // Assert
        harness.Published.Last().Should().Be(
            new MqttWorkerHarness.PublishedMessage("solaxhub/status", "offline", MqttQos.AtLeastOnce, true));
        harness.Client.Verify(c => c.DisconnectAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Given_Any_Outcome_Then_The_Password_Appears_In_No_Log_Line()
    {
        // Arrange — every path that logs: warnings at start, a failed connect, a failed publish, a success
        var harness = new MqttWorkerHarness(o =>
        {
            o.Username = "solaxhub";
            o.Password = MqttWorkerHarness.Password;
        });

        // Act
        harness.ConnectFailure = new InvalidOperationException("connection refused");
        await harness.RunOnceAsync();
        harness.ConnectFailure = null;
        harness.PublishFailure = new InvalidOperationException("broker went away");
        await harness.RunOnceAsync();
        harness.PublishFailure = null;
        await harness.RunOnceAsync();
        await harness.Worker.ShutdownAsync();

        // Assert
        harness.ConnectAttempts.Last().Password.Should().Be(MqttWorkerHarness.Password);
        harness.ConnectAttempts.Last().ToString().Should().NotContain(MqttWorkerHarness.Password);
        harness.Logger.Entries.Should().NotBeEmpty();
        harness.Logger.Entries.Should().NotContain(e => e.Message.Contains(MqttWorkerHarness.Password));
    }
}
