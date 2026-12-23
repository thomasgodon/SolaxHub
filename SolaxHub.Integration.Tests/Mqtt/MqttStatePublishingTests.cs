using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>Story 3: the state topic, the publish policy and the inverter's availability.</summary>
public class MqttStatePublishingTests
{
    private const string State = "solaxhub/inverter/state";
    private const string Availability = "solaxhub/inverter/availability";

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    // ---- The policy on its own -------------------------------------------------------------

    private static (MqttPublishPolicy Policy, FakeTimeProvider Time) BuildPolicy()
    {
        var time = new FakeTimeProvider();
        return (new MqttPublishPolicy(time, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)), time);
    }

    [Fact]
    public void Given_Nothing_Sent_Yet_Then_The_First_State_Is_Due()
    {
        var (policy, _) = BuildPolicy();

        policy.IsDue("{\"a\":1}").Should().BeTrue();
    }

    [Fact]
    public void Given_Unchanged_Json_Then_Nothing_Is_Due_Until_The_Heartbeat()
    {
        // Arrange
        var (policy, time) = BuildPolicy();
        policy.MarkPublished("{\"a\":1}");

        // Act + Assert
        time.Advance(TimeSpan.FromSeconds(59));
        policy.IsDue("{\"a\":1}").Should().BeFalse();

        time.Advance(Second);
        policy.IsDue("{\"a\":1}").Should().BeTrue();
    }

    [Fact]
    public void Given_Changed_Json_Then_It_Is_Due_Only_After_The_Minimum_Interval()
    {
        // Arrange
        var (policy, time) = BuildPolicy();
        policy.MarkPublished("{\"a\":1}");

        // Act + Assert
        time.Advance(TimeSpan.FromMilliseconds(999));
        policy.IsDue("{\"a\":2}").Should().BeFalse();

        time.Advance(TimeSpan.FromMilliseconds(1));
        policy.IsDue("{\"a\":2}").Should().BeTrue();
    }

    [Fact]
    public void Given_A_Reset_Then_The_Same_Json_Is_Due_At_Once()
    {
        // Arrange
        var (policy, _) = BuildPolicy();
        policy.MarkPublished("{\"a\":1}");

        // Act
        policy.Reset();

        // Assert
        policy.IsDue("{\"a\":1}").Should().BeTrue();
    }

    // ---- The worker ------------------------------------------------------------------------

    [Fact]
    public async Task Given_No_Poll_Yet_Then_Availability_Is_Offline_And_No_State_Is_Published()
    {
        // Arrange
        var harness = new MqttWorkerHarness();

        // Act
        await harness.RunOnceAsync();
        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await harness.RunOnceAsync();

        // Assert
        harness.PublishedTo(Availability).Should().ContainSingle()
            .Which.Should().Be(new MqttWorkerHarness.PublishedMessage(Availability, "offline", MqttQos.AtLeastOnce, true));
        harness.PublishedTo(State).Should().BeEmpty();
    }

    [Fact]
    public async Task Given_A_First_Poll_Then_Availability_Goes_Online_And_The_State_Is_Published_Retained_At_QoS_0()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.RunOnceAsync();

        // Act
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));

        // Assert — availability before state
        harness.Published.TakeLast(2).Should().Equal(
            new MqttWorkerHarness.PublishedMessage(Availability, "online", MqttQos.AtLeastOnce, true),
            new MqttWorkerHarness.PublishedMessage(State, "{\"a\":1}", MqttQos.AtMostOnce, true));
    }

    [Fact]
    public async Task Given_Unchanged_State_Then_Nothing_Is_Published_Until_The_Heartbeat()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));

        // Act — 59 more polls, one per second, all the same
        for (var i = 0; i < 59; i++)
        {
            harness.Time.Advance(Second);
            await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));
        }

        // Assert
        harness.PublishedTo(State).Should().ContainSingle();

        harness.Time.Advance(Second);
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));
        harness.PublishedTo(State).Should().HaveCount(2);
    }

    [Fact]
    public async Task Given_Changes_Faster_Than_The_Minimum_Interval_Then_One_Message_Per_Interval_And_It_Is_The_Newest()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.WithJson("{\"n\":0}"));

        // Act — a new value every 250 ms for one second
        for (var n = 1; n <= 4; n++)
        {
            harness.Time.Advance(TimeSpan.FromMilliseconds(250));
            await harness.PollAndRunAsync(TestStates.WithJson($"{{\"n\":{n}}}"));
        }

        // Assert
        harness.PublishedTo(State).Select(m => m.Payload).Should().Equal("{\"n\":0}", "{\"n\":4}");
    }

    [Fact]
    public async Task Given_No_Poll_For_10_Seconds_Then_Availability_Goes_Offline_And_Comes_Back_On_The_Next_Poll()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));

        // Act + Assert — still online just before the limit
        harness.Time.Advance(TimeSpan.FromMilliseconds(9_999));
        await harness.RunOnceAsync();
        harness.PublishedTo(Availability).Last().Payload.Should().Be("online");

        harness.Time.Advance(TimeSpan.FromMilliseconds(1));
        await harness.RunOnceAsync();
        harness.PublishedTo(Availability).Last().Payload.Should().Be("offline");

        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":2}"));
        harness.PublishedTo(Availability).Select(m => m.Payload).Should().Equal("online", "offline", "online");
    }

    [Fact]
    public async Task Given_The_Source_Is_Offline_Then_No_State_Is_Published_Not_Even_On_The_Heartbeat()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));

        // Act
        harness.Time.Advance(TimeSpan.FromMinutes(3));
        await harness.RunOnceAsync();
        harness.Time.Advance(TimeSpan.FromMinutes(3));
        await harness.RunOnceAsync();

        // Assert — the retained state stays as it was; availability says it is stale
        harness.PublishedTo(State).Should().ContainSingle();
        harness.PublishedTo(Availability).Last().Payload.Should().Be("offline");
    }

    [Fact]
    public async Task Given_Discovery_Disabled_And_A_Reconnect_Then_Status_Availability_And_State_Are_Published_Again()
    {
        // Arrange — without discovery, state and availability are still published
        var harness = new MqttWorkerHarness(o => o.DiscoveryEnabled = false);
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));
        harness.Published.Clear();

        // Act — same state, nothing would be due, but the session is new
        harness.DropConnection();
        await harness.PollAndRunAsync(TestStates.WithJson("{\"a\":1}"));

        // Assert
        harness.Published.Select(m => (m.Topic, m.Payload)).Should().Equal(
            ("solaxhub/status", "online"),
            (Availability, "online"),
            (State, "{\"a\":1}"));
    }

    [Fact]
    public async Task Given_A_Long_Broker_Outage_Then_Only_The_Newest_State_Is_Published_Afterwards()
    {
        // Arrange — the broker is away while the inverter keeps being polled
        var harness = new MqttWorkerHarness { ConnectFailure = new InvalidOperationException("connection refused") };
        for (var n = 1; n <= 100; n++)
        {
            harness.Poll(TestStates.WithJson($"{{\"n\":{n}}}"));
            await harness.RunOnceAsync();
            harness.Time.Advance(Second);
        }

        // Act
        harness.ConnectFailure = null;
        harness.Poll(TestStates.WithJson("{\"n\":101}"));
        await harness.RunOnceAsync();

        // Assert — nothing queued up
        harness.PublishedTo(State).Select(m => m.Payload).Should().Equal("{\"n\":101}");
    }

    // ---- The notification handler, through real DI -----------------------------------------

    [Fact]
    public async Task Given_Mqtt_Enabled_When_Inverter_Data_Refreshed_Then_The_Outbox_Holds_The_State_And_No_Broker_Is_Touched()
    {
        // Arrange
        var fixture = new SolaxHubFixture(services => services.Configure<MqttOptions>(o =>
        {
            o.Enabled = true;
            o.Host = "broker.example.lan";
        }));
        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var outbox = fixture.ServiceProvider.GetRequiredService<IMqttOutbox>();
        var monitor = fixture.ServiceProvider.GetRequiredService<MqttSourceMonitor>();
        var client = fixture.ServiceProvider.GetRequiredService<Mock<IMqttBrokerClient>>();

        // Act
        await publisher.Publish(new InverterDataRefreshed(TestSnapshots.Create().ToInverter()));

        // Assert — the handler only hands over; it takes no network time
        outbox.TryTake(out var state).Should().BeTrue();
        state!.StateJson.Should().Contain("\"pv_power\":4000");
        state.Device.Model.Should().Be("X1-Hybrid-G4");
        monitor.IsOnline.Should().BeTrue();
        monitor.Latest.Should().BeSameAs(state);
        client.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "broker.example.lan")]   // switched off
    [InlineData(true, null)]                    // the default: on, but no broker host yet
    [InlineData(true, " ")]
    public async Task Given_Mqtt_Disabled_Or_Without_A_Host_When_Inverter_Data_Refreshed_Then_The_Outbox_Stays_Empty(
        bool enabled, string? host)
    {
        // Arrange
        var fixture = new SolaxHubFixture(services => services.Configure<MqttOptions>(o =>
        {
            o.Enabled = enabled;
            o.Host = host;
        }));
        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var outbox = fixture.ServiceProvider.GetRequiredService<IMqttOutbox>();
        var monitor = fixture.ServiceProvider.GetRequiredService<MqttSourceMonitor>();

        // Act
        await publisher.Publish(new InverterDataRefreshed(TestSnapshots.Create().ToInverter()));

        // Assert
        outbox.TryTake(out _).Should().BeFalse();
        monitor.Latest.Should().BeNull();
    }
}
