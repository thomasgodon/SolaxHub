using System.Text.Json.Nodes;
using FluentAssertions;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>Story 4: when the worker sends Home Assistant discovery, and what follows it.</summary>
public class MqttWorkerDiscoveryTests
{
    private const string Status = "solaxhub/status";
    private const string State = "solaxhub/inverter/state";
    private const string Availability = "solaxhub/inverter/availability";
    private const string Config = "homeassistant/device/solaxhub_inverter/config";
    private const string Birth = "homeassistant/status";

    [Fact]
    public async Task Given_No_First_Reading_Yet_Then_No_Discovery_Is_Sent()
    {
        // Arrange
        var harness = new MqttWorkerHarness();

        // Act
        await harness.RunOnceAsync();
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await harness.RunOnceAsync();

        // Assert — serial and model are not known yet
        harness.PublishedTo(Config).Should().BeEmpty();
        harness.Subscriptions.Should().Contain((Birth, MqttQos.AtLeastOnce));
    }

    [Fact]
    public async Task Given_The_First_Reading_Then_Discovery_Then_Status_Availability_And_State_In_That_Order()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.RunOnceAsync();
        harness.Published.Clear();

        // Act
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert
        harness.Published.Select(m => m.Topic).Should().Equal(Config, Status, Availability, State);

        var discovery = harness.Published[0];
        discovery.Qos.Should().Be(MqttQos.AtLeastOnce);
        discovery.Retain.Should().BeFalse("retained discovery brings deleted entities back");

        var json = JsonNode.Parse(discovery.Payload)!;
        json["dev"]!["sn"]!.GetValue<string>().Should().Be(TestSnapshots.X1Serial);
        json["dev"]!["mdl"]!.GetValue<string>().Should().Be("X1-Hybrid-G4");
        json["o"]!["sw"]!.GetValue<string>().Should().Be(MqttWorkerHarness.Version);
    }

    [Fact]
    public async Task Given_Discovery_Was_Sent_Then_Later_Polls_Do_Not_Send_It_Again()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());

        // Act
        for (var i = 0; i < 5; i++)
        {
            harness.Time.Advance(TimeSpan.FromSeconds(1));
            await harness.PollAndRunAsync(TestStates.Build());
        }

        // Assert
        harness.PublishedTo(Config).Should().ContainSingle();
    }

    [Fact]
    public async Task Given_Home_Assistants_Birth_Message_Then_Discovery_Follows_After_The_Delay_Then_Status_Availability_State()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());
        harness.Published.Clear();

        // Act — Home Assistant restarts
        await harness.ReceiveAsync(Birth, "online");
        harness.Time.Advance(MqttWorkerHarness.BirthDelay - TimeSpan.FromMilliseconds(1));
        await harness.PollAndRunAsync(TestStates.Build());
        var beforeDelay = harness.Published.Select(m => m.Topic).ToList();

        harness.Time.Advance(TimeSpan.FromMilliseconds(1));
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert — not before the delay; afterwards the same state is published again for the new entities
        beforeDelay.Should().NotContain(Config);
        harness.Published.Select(m => m.Topic).Should().Equal(Config, Status, Availability, State);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("ONLINE")]
    [InlineData("")]
    public async Task Given_Another_Payload_On_The_Birth_Topic_Then_No_Discovery_Is_Sent(string payload)
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());

        // Act
        await harness.ReceiveAsync(Birth, payload);
        harness.Time.Advance(TimeSpan.FromSeconds(10));
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert
        harness.PublishedTo(Config).Should().ContainSingle();
    }

    [Fact]
    public async Task Given_Discovery_Disabled_Then_No_Discovery_And_No_Birth_Subscription_But_State_And_Availability()
    {
        // Arrange
        var harness = new MqttWorkerHarness(o => o.DiscoveryEnabled = false);

        // Act
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert
        harness.PublishedTo(Config).Should().BeEmpty();
        harness.Subscriptions.Should().NotContain(s => s.Filter == Birth);
        harness.Published.Select(m => m.Topic).Should().Equal(Status, Availability, State);
    }

    [Fact]
    public async Task Given_A_Reconnect_Then_Status_Discovery_Availability_And_State_Follow_And_The_Birth_Topic_Is_Subscribed_Again()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());
        harness.Published.Clear();
        harness.Subscriptions.Clear();

        // Act
        harness.DropConnection();
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert — clean session: nothing survives a reconnect, so everything is said again
        harness.Published.Select(m => m.Topic).Should().Equal(Status, Config, Status, Availability, State);
        harness.Subscriptions.Should().Contain((Birth, MqttQos.AtLeastOnce));
    }

    [Fact]
    public async Task Given_The_Entity_Set_Changes_Then_Discovery_Is_Sent_Again()
    {
        // Arrange — first reading from a model the hub does not recognise
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build(TestSnapshots.Create(TestSnapshots.UnknownSerial)));
        JsonNode.Parse(harness.PublishedTo(Config).Single().Payload)!["cmps"]!.AsObject()
            .ContainsKey(MqttEntityCatalog.UseMode).Should().BeFalse();

        // Act — a later reading carries a recognised serial
        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.PollAndRunAsync(TestStates.Build());

        // Assert
        var announcements = harness.PublishedTo(Config).ToList();
        announcements.Should().HaveCount(2);
        JsonNode.Parse(announcements[1].Payload)!["cmps"]!.AsObject()
            .ContainsKey(MqttEntityCatalog.UseMode).Should().BeTrue();
    }

    [Fact]
    public async Task Given_A_Discovery_Publish_That_Fails_Then_It_Is_Sent_After_The_Reconnect()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.RunOnceAsync();
        harness.PublishFailure = new InvalidOperationException("broker went away");

        // Act
        await harness.PollAndRunAsync(TestStates.Build());
        harness.PublishFailure = null;
        await harness.RunOnceAsync();

        // Assert
        harness.PublishedTo(Config).Should().ContainSingle();
    }
}
