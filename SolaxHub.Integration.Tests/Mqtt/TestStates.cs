using Moq;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.PowerControl;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>MQTT states for tests, built by the real <see cref="MqttStateBuilder"/> from hand-made snapshots.</summary>
internal static class TestStates
{
    /// <param name="powerTarget">The commanded power target; null when none was commanded yet.</param>
    public static MqttStateBuilder Builder(InverterOptions? options = null, int? powerTarget = null)
    {
        var powerControlState = new Mock<IPowerControlStateService>();
        powerControlState.SetupGet(s => s.HasPowerTarget).Returns(powerTarget is not null);
        powerControlState.SetupGet(s => s.PowerTargetWatts).Returns(powerTarget ?? 0);

        return new MqttStateBuilder(powerControlState.Object, Microsoft.Extensions.Options.Options.Create(options ?? new InverterOptions()));
    }

    public static MqttInverterState Build(InverterSnapshot? snapshot = null, InverterOptions? options = null, int? powerTarget = null)
        => Builder(options, powerTarget).Build((snapshot ?? TestSnapshots.Create()).ToInverter());

    /// <summary>A state with a given JSON, for tests that only care about what is published when.</summary>
    public static MqttInverterState WithJson(string json)
        => new(json, new MqttDeviceInfo(TestSnapshots.X1Serial, "X1-Hybrid-G4"),
            new MqttCapabilities(HasBattery: true, HasSecondPvString: true, IsThreePhase: false, ControlAllowed: true),
            UseModeCode: 0);
}
