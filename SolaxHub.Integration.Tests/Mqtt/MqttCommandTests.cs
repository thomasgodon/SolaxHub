using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.Inverter.Services;
using SolaxHub.Application.PowerControl;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Commands;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>
/// Story 5: commands over MQTT. Real DI with a mocked <see cref="IInverterRepository"/>: messages go
/// to the handler, the test drains the real command queue as the poll thread would, and the calls
/// on the repository are what reached the inverter.
/// </summary>
public class MqttCommandTests
{
    private const string Mode = "power_control_mode";
    private const string Target = "power_control_power_target";
    private const string UseMode = "use_mode";

    private sealed class Rig
    {
        private readonly SolaxHubFixture _fixture;

        public Rig(int maxPower = 5000)
        {
            _fixture = new SolaxHubFixture(services =>
            {
                services.Configure<MqttOptions>(o =>
                {
                    o.Enabled = true;
                    o.Host = "broker.example.lan";
                });
                services.Configure<InverterOptions>(o => o.PowerControlMaxPower = maxPower);
                services.AddSingleton<TimeProvider>(Time);
            });
            Repository = _fixture.ServiceProvider.GetRequiredService<Mock<IInverterRepository>>();
        }

        public FakeTimeProvider Time { get; } = new();
        public Mock<IInverterRepository> Repository { get; }
        public IPowerControlStateService PowerControlState => _fixture.ServiceProvider.GetRequiredService<IPowerControlStateService>();

        private IInverterCommandQueue Queue => _fixture.ServiceProvider.GetRequiredService<IInverterCommandQueue>();

        /// <summary>A successful poll: the aggregate is refreshed and every output is told.</summary>
        public Task PollAsync(InverterSnapshot? snapshot = null)
            => _fixture.ServiceProvider.GetRequiredService<IPublisher>()
                .Publish(new InverterDataRefreshed((snapshot ?? TestSnapshots.Create()).ToInverter()));

        /// <summary>A message arrives on <c>solaxhub/inverter/set/&lt;key&gt;</c>.</summary>
        public bool Send(string key, string payload, bool retained = false)
            => _fixture.ServiceProvider.GetRequiredService<MqttCommandHandler>()
                .Handle(new MqttReceivedMessage($"solaxhub/inverter/set/{key}", payload, retained));

        /// <summary>What the poll thread does after a successful refresh. Returns how many commands ran.</summary>
        public async Task<int> DrainAsync()
        {
            var count = 0;
            while (Queue.TryDequeue(out var command))
            {
                await command!(CancellationToken.None);
                count++;
            }

            return count;
        }

        /// <summary>The state the MQTT output would publish after the last poll.</summary>
        public Dictionary<string, JsonElement> LatestState()
            => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                _fixture.ServiceProvider.GetRequiredService<MqttSourceMonitor>().Latest!.StateJson)!;

        public void VerifyNothingWritten()
        {
            Repository.Verify(r => r.SetPowerControlAsync(It.IsAny<PowerControlMode>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
            Repository.Verify(r => r.SetUseModeCodeAsync(It.IsAny<ushort>(), It.IsAny<CancellationToken>()), Times.Never);
            Repository.Verify(r => r.SetUseModeAsync(It.IsAny<InverterUseMode>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    // ---- Validation ------------------------------------------------------------------------

    [Theory]
    [InlineData("battery_power", "100")]            // a sensor, not a command
    [InlineData("no_such_key", "1")]
    [InlineData("use_mode_code", "1")]              // the code is read-only
    [InlineData(Mode, "max_output")]                // mode 12 is not offered
    [InlineData(Mode, "soc_target_control")]        // needs parameters the hub does not write
    [InlineData(Mode, "POWER_CONTROL")]             // option values are case-sensitive
    [InlineData(Mode, "1")]                         // the code is not an option value
    [InlineData(Mode, "")]
    [InlineData(Target, "abc")]
    [InlineData(Target, "")]
    [InlineData(Target, "NaN")]
    [InlineData(Target, "Infinity")]
    [InlineData(Target, "5001")]                    // above +M
    [InlineData(Target, "-5001")]                   // below -M
    [InlineData(Target, "1,5")]                     // a decimal comma is not a number here
    [InlineData(UseMode, "peak_shaving")]           // not offered: writing it is unverified
    [InlineData(UseMode, "force_time_use")]         // does not exist on Gen4
    [InlineData(UseMode, "3")]
    public async Task Given_An_Invalid_Command_Then_It_Is_Rejected_And_Changes_Nothing(string key, string payload)
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();

        // Act
        var accepted = rig.Send(key, payload);

        // Assert
        accepted.Should().BeFalse();
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
        rig.PowerControlState.HasActiveMode.Should().BeFalse();
        rig.PowerControlState.HasPowerTarget.Should().BeFalse();
    }

    [Theory]
    [InlineData(Mode, "power_control")]
    [InlineData(Target, "1500")]
    [InlineData(UseMode, "manual")]
    public async Task Given_A_Retained_Command_Then_It_Is_Ignored(string key, string payload)
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();

        // Act
        var accepted = rig.Send(key, payload, retained: true);

        // Assert
        accepted.Should().BeFalse();
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
        rig.PowerControlState.HasActiveMode.Should().BeFalse();
        rig.PowerControlState.HasPowerTarget.Should().BeFalse();
    }

    // ---- Source offline --------------------------------------------------------------------

    [Theory]
    [InlineData(Mode, "power_control")]
    [InlineData(Target, "1500")]
    [InlineData(UseMode, "manual")]
    public async Task Given_No_Successful_Poll_Yet_Then_A_Command_Is_Rejected_And_Nothing_Is_Queued(string key, string payload)
    {
        // Arrange
        var rig = new Rig();

        // Act
        var accepted = rig.Send(key, payload);

        // Assert — in particular no use-mode write before the first successful poll
        accepted.Should().BeFalse();
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
    }

    [Fact]
    public async Task Given_The_Inverter_Went_Offline_Then_Keep_Alive_Repeats_Do_Not_Pile_Up()
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();
        rig.Time.Advance(TimeSpan.FromSeconds(10));

        // Act — the controller keeps repeating its mode while the inverter is unreachable
        var accepted = Enumerable.Range(0, 20).Select(_ => rig.Send(Mode, "power_control")).ToList();

        // Assert — nothing to replay in a burst when the inverter comes back
        accepted.Should().AllBeEquivalentTo(false);
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
    }

    [Fact]
    public async Task Given_An_Unrecognised_Model_Then_Every_Command_Is_Rejected()
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync(TestSnapshots.Create(TestSnapshots.UnknownSerial) with { UseModeCode = 0 });

        // Act
        var accepted = new[] { rig.Send(Mode, "power_control"), rig.Send(Target, "100"), rig.Send(UseMode, "manual") };

        // Assert — a wrong use-mode code would be written to EEPROM
        accepted.Should().AllBeEquivalentTo(false);
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
    }

    // ---- Power control mode ----------------------------------------------------------------

    [Theory]
    [InlineData("disabled", PowerControlMode.Disabled)]
    [InlineData("power_control", PowerControlMode.PowerControlMode)]
    [InlineData("push_power_zero", PowerControlMode.PushPowerZeroMode)]
    [InlineData("self_consume_charge_discharge", PowerControlMode.SelfConsumeChargeDischargeMode)]
    [InlineData("self_consume_charge_only", PowerControlMode.SelfConsumeChargeOnlyMode)]
    public async Task Given_A_Power_Control_Mode_Then_Exactly_One_Write_With_That_Mode_And_0_W(string option, PowerControlMode expected)
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();

        // Act
        var accepted = rig.Send(Mode, option);
        var ran = await rig.DrainAsync();

        // Assert — no target commanded yet, so 0 W goes with it
        accepted.Should().BeTrue();
        ran.Should().Be(1);
        rig.Repository.Verify(r => r.SetPowerControlAsync(expected, 0, It.IsAny<CancellationToken>()), Times.Once);
        rig.Repository.Verify(r => r.SetPowerControlAsync(It.IsAny<PowerControlMode>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Given_Ten_Identical_Mode_Commands_Then_Ten_Writes()
    {
        // Arrange — the repeat is the keep-alive: each one restarts the inverter's watchdog
        var rig = new Rig();
        await rig.PollAsync();

        // Act
        for (var i = 0; i < 10; i++)
        {
            rig.Send(Mode, "self_consume_charge_only").Should().BeTrue();
            await rig.DrainAsync();
            await rig.PollAsync();
        }

        // Assert
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(PowerControlMode.SelfConsumeChargeOnlyMode, 0, It.IsAny<CancellationToken>()),
            Times.Exactly(10));
    }

    [Fact]
    public async Task Given_One_Command_Then_The_Hub_Never_Repeats_It_By_Itself()
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();
        rig.Send(Mode, "power_control");

        // Act — five minutes of polling without another command
        for (var i = 0; i < 300; i++)
        {
            await rig.DrainAsync();
            rig.Time.Advance(TimeSpan.FromSeconds(1));
            await rig.PollAsync();
        }

        // Assert — one command, one write, nothing on a timer; the inverter's own watchdog ends the mode
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(It.IsAny<PowerControlMode>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ---- Power target ----------------------------------------------------------------------

    [Theory]
    [InlineData("1500", 1500)]
    [InlineData("-800", -800)]
    [InlineData("0", 0)]
    [InlineData("1500.6", 1501)]    // rounded to whole watts
    [InlineData("-0.4", 0)]
    [InlineData(" 250 ", 250)]
    [InlineData("5000", 5000)]      // the limits themselves are inside
    [InlineData("-5000", -5000)]
    [InlineData("1e3", 1000)]
    public async Task Given_A_Target_After_A_Mode_Then_One_Write_With_The_Held_Mode_And_The_State_Shows_It(string payload, int expected)
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync();
        rig.Send(Mode, "power_control");
        await rig.DrainAsync();
        rig.Repository.Invocations.Clear();

        // Act
        var accepted = rig.Send(Target, payload);
        var ran = await rig.DrainAsync();
        await rig.PollAsync();

        // Assert
        accepted.Should().BeTrue();
        ran.Should().Be(1);
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(PowerControlMode.PowerControlMode, expected, It.IsAny<CancellationToken>()), Times.Once);
        rig.LatestState()[Target].GetInt32().Should().Be(expected);
    }

    [Fact]
    public async Task Given_Ten_Identical_Targets_Then_Ten_Writes()
    {
        // Arrange — in power_control mode a repeated target is the keep-alive as well
        var rig = new Rig();
        await rig.PollAsync();
        rig.Send(Mode, "power_control");
        await rig.DrainAsync();

        // Act
        for (var i = 0; i < 10; i++)
        {
            rig.Send(Target, "-1200").Should().BeTrue();
            await rig.DrainAsync();
        }

        // Assert
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(PowerControlMode.PowerControlMode, -1200, It.IsAny<CancellationToken>()), Times.Exactly(10));
    }

    [Fact]
    public async Task Given_A_Target_Before_Any_Mode_Then_It_Is_Remembered_And_Nothing_Is_Written()
    {
        // Arrange — after a hub restart the inverter may still be in a mode the hub knows nothing of;
        // writing the target with the default mode (disabled) would switch that off
        var rig = new Rig();
        await rig.PollAsync();

        // Act
        var accepted = rig.Send(Target, "750");
        var ran = await rig.DrainAsync();
        await rig.PollAsync();

        // Assert
        accepted.Should().BeTrue();
        ran.Should().Be(0);
        rig.VerifyNothingWritten();
        rig.LatestState()[Target].GetInt32().Should().Be(750);

        // ... and the next mode command carries it
        rig.Send(Mode, "power_control");
        await rig.DrainAsync();
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(PowerControlMode.PowerControlMode, 750, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Given_No_Target_Commanded_Then_The_State_Shows_Null_Not_Zero()
    {
        // Arrange
        var rig = new Rig();

        // Act
        await rig.PollAsync();

        // Assert
        rig.LatestState()[Target].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Given_The_Protocol_Range_Then_The_Default_Limit_Is_30000_W()
    {
        // Arrange
        var rig = new Rig(maxPower: InverterOptions.ProtocolMaxPower);
        await rig.PollAsync();

        // Act + Assert
        rig.Send(Target, "30000").Should().BeTrue();
        rig.Send(Target, "30001").Should().BeFalse();
    }

    // ---- Use mode --------------------------------------------------------------------------

    [Theory]
    [InlineData("self_use", 0)]
    [InlineData("feed_in_priority", 1)]
    [InlineData("backup", 2)]
    [InlineData("manual", 3)]
    public async Task Given_A_Use_Mode_That_Differs_From_The_Read_Back_Then_Its_Register_Value_Is_Written_Once(string option, int code)
    {
        // Arrange — the inverter reports some other mode
        var rig = new Rig();
        var other = (ushort)(code == 0 ? 1 : 0);
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = other });

        // Act
        var accepted = rig.Send(UseMode, option);
        var ran = await rig.DrainAsync();

        // Assert — the register value that reads back as this very mode; never the renumbered enum path
        accepted.Should().BeTrue();
        ran.Should().Be(1);
        rig.Repository.Verify(r => r.SetUseModeCodeAsync((ushort)code, It.IsAny<CancellationToken>()), Times.Once);
        rig.Repository.Verify(r => r.SetUseModeAsync(It.IsAny<InverterUseMode>(), It.IsAny<CancellationToken>()), Times.Never);

        // ... and once the inverter reports it, the state shows it and a repeat writes nothing
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = (ushort)code });
        rig.LatestState()[UseMode].GetString().Should().Be(option);
        rig.Send(UseMode, option).Should().BeTrue();
        (await rig.DrainAsync()).Should().Be(0);
        rig.Repository.Verify(r => r.SetUseModeCodeAsync(It.IsAny<ushort>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("self_use", 0)]
    [InlineData("feed_in_priority", 1)]
    [InlineData("backup", 2)]
    [InlineData("manual", 3)]
    public async Task Given_A_Use_Mode_Equal_To_The_Read_Back_Then_Nothing_Is_Written(string option, int code)
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = (ushort)code });

        // Act — the register is EEPROM-backed: a hundred repeats must cost nothing
        for (var i = 0; i < 100; i++)
            rig.Send(UseMode, option).Should().BeTrue();

        // Assert
        (await rig.DrainAsync()).Should().Be(0);
        rig.VerifyNothingWritten();
    }

    [Fact]
    public async Task Given_A_Use_Mode_Repeated_Before_The_Read_Back_Changes_Then_It_Is_Written_Once()
    {
        // Arrange — the inverter reports self_use and keeps doing so (slow, or it refuses the write)
        var rig = new Rig();
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 0 });

        // Act — a QoS 1 duplicate, then an automation that keeps asking
        for (var i = 0; i < 50; i++)
        {
            rig.Send(UseMode, "manual").Should().BeTrue();
            await rig.DrainAsync();
            await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 0 });
        }

        // Assert
        rig.Repository.Verify(r => r.SetUseModeCodeAsync(3, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Given_The_Read_Back_Changed_In_Between_Then_The_Same_Use_Mode_Is_Written_Again()
    {
        // Arrange — manual was written and took effect
        var rig = new Rig();
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 0 });
        rig.Send(UseMode, "manual");
        await rig.DrainAsync();
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 3 });

        // Act — somebody sets backup in the Solax app; the controller asks for manual again
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 2 });
        rig.Send(UseMode, "manual");
        await rig.DrainAsync();

        // Assert
        rig.Repository.Verify(r => r.SetUseModeCodeAsync(3, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Given_A_Use_Mode_Command_Then_No_Power_Control_Is_Written_And_The_Other_Way_Round()
    {
        // Arrange
        var rig = new Rig();
        await rig.PollAsync(TestSnapshots.Create() with { UseModeCode = 0 });

        // Act
        rig.Send(UseMode, "backup");
        await rig.DrainAsync();

        // Assert
        rig.Repository.Verify(r => r.SetUseModeCodeAsync(2, It.IsAny<CancellationToken>()), Times.Once);
        rig.Repository.Verify(
            r => r.SetPowerControlAsync(It.IsAny<PowerControlMode>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Through the worker ----------------------------------------------------------------

    [Fact]
    public async Task Given_A_Connected_Worker_Then_It_Subscribes_To_The_Command_Topics_After_Every_Connect()
    {
        // Arrange
        var harness = new MqttWorkerHarness();

        // Act
        await harness.RunOnceAsync();
        harness.DropConnection();
        await harness.RunOnceAsync();

        // Assert — clean session, so the subscription is made again
        harness.ConnectAttempts.Should().OnlyContain(s => s.CleanSession);
        harness.Subscriptions.Count(s => s == ("solaxhub/inverter/set/+", MqttQos.AtLeastOnce)).Should().Be(2);
    }

    [Fact]
    public async Task Given_A_Command_Message_Then_The_Callback_Queues_It_And_Returns_Without_Waiting_For_Modbus()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());

        // Act
        var callback = harness.ReceiveAsync("solaxhub/inverter/set/power_control_mode", "push_power_zero");

        // Assert — completed at once; the write is only a queued delegate, nothing was sent yet
        callback.IsCompletedSuccessfully.Should().BeTrue();
        harness.Sender.Invocations.Should().BeEmpty();
        harness.CommandQueue.TryDequeue(out var queued).Should().BeTrue();
        queued.Should().NotBeNull();
        harness.CommandQueue.TryDequeue(out _).Should().BeFalse();
    }

    [Fact]
    public async Task Given_A_Retained_Command_Message_Then_The_Worker_Queues_Nothing()
    {
        // Arrange
        var harness = new MqttWorkerHarness();
        await harness.PollAndRunAsync(TestStates.Build());

        // Act
        await harness.ReceiveAsync("solaxhub/inverter/set/power_control_mode", "push_power_zero", retained: true);

        // Assert
        harness.CommandQueue.TryDequeue(out _).Should().BeFalse();
    }
}
