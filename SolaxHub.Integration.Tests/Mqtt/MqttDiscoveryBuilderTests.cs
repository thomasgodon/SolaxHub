using System.Text.Json.Nodes;
using FluentAssertions;
using SolaxHub.Application.Common;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Infrastructure.Mqtt.Discovery;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

public class MqttDiscoveryBuilderTests
{
    private static readonly MqttCapabilities Full = new(HasBattery: true, HasSecondPvString: true, IsThreePhase: false, ControlAllowed: true);
    private static readonly MqttDeviceInfo X1 = new(TestSnapshots.X1Serial, "X1-Hybrid-G4");

    private static JsonObject Build(
        MqttCapabilities? capabilities = null,
        MqttDeviceInfo? device = null,
        Action<MqttOptions>? configure = null,
        InverterOptions? inverterOptions = null)
    {
        var options = new MqttOptions();
        configure?.Invoke(options);
        var builder = new MqttDiscoveryBuilder(
            Microsoft.Extensions.Options.Options.Create(options),
            Microsoft.Extensions.Options.Options.Create(inverterOptions ?? new InverterOptions()),
            new HubVersion("2.0.0"));

        return JsonNode.Parse(builder.Build(device ?? X1, capabilities ?? Full))!.AsObject();
    }

    private static JsonObject Components(JsonObject discovery) => discovery["cmps"]!.AsObject();

    private static void ShouldBeJson(JsonNode? actual, string expected)
        => JsonNode.DeepEquals(actual, JsonNode.Parse(expected)).Should().BeTrue(
            "the component should be exactly {0} but was {1}", expected, actual?.ToJsonString());

    [Fact]
    public void Given_A_Recognised_Inverter_Then_Device_Origin_Availability_And_State_Topic_Are_Those_Of_The_Contract()
    {
        // Act
        var discovery = Build();

        // Assert
        ShouldBeJson(discovery["dev"], $$"""
            { "ids": ["solaxhub_inverter"], "name": "Solax inverter", "mf": "Solax",
              "mdl": "X1-Hybrid-G4", "sn": "{{TestSnapshots.X1Serial}}" }
            """);
        ShouldBeJson(discovery["o"], """
            { "name": "SolaxHub", "sw": "2.0.0", "url": "https://github.com/thomasgodon/SolaxHub" }
            """);
        ShouldBeJson(discovery["availability"], """
            [ { "topic": "solaxhub/status" }, { "topic": "solaxhub/inverter/availability" } ]
            """);
        discovery["availability_mode"]!.GetValue<string>().Should().Be("all");
        discovery["state_topic"]!.GetValue<string>().Should().Be("solaxhub/inverter/state");
    }

    [Fact]
    public void Given_A_Measurement_Then_It_Is_A_Sensor_With_Unit_And_Classes()
        => ShouldBeJson(Components(Build())["battery_power"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_battery_power",
              "name": "Battery power",
              "unit_of_measurement": "W",
              "device_class": "power",
              "state_class": "measurement",
              "value_template": "{{ value_json.battery_power }}"
            }
            """);

    [Fact]
    public void Given_An_Energy_Counter_Then_The_Energy_Dashboard_Can_Use_It_As_It_Is()
        => ShouldBeJson(Components(Build())["solar_energy_total"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_solar_energy_total",
              "name": "Solar energy total",
              "unit_of_measurement": "kWh",
              "device_class": "energy",
              "state_class": "total_increasing",
              "value_template": "{{ value_json.solar_energy_total }}"
            }
            """);

    [Fact]
    public void Given_An_Enumeration_Then_It_Is_An_Enum_Sensor_With_Its_Options()
        => ShouldBeJson(Components(Build())["inverter_status"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_inverter_status",
              "name": "Inverter status",
              "device_class": "enum",
              "options": ["wait", "check", "normal", "fault", "permanent_fault", "update", "eps_check", "eps",
                          "self_test", "idle", "standby", "pv_wake_up_bat", "gen_check", "gen_run"],
              "value_template": "{{ value_json.inverter_status }}"
            }
            """);

    [Fact]
    public void Given_The_Lock_State_Then_It_Is_A_Diagnostic_Enum_Sensor()
        => ShouldBeJson(Components(Build())["lock_state"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_lock_state",
              "name": "Lock state",
              "device_class": "enum",
              "options": ["locked", "unlocked", "unlocked_advanced"],
              "value_template": "{{ value_json.lock_state }}",
              "entity_category": "diagnostic"
            }
            """);

    [Fact]
    public void Given_The_Use_Mode_Then_It_Is_A_Select_With_The_Offered_Options_And_A_Command_Topic()
        => ShouldBeJson(Components(Build())["use_mode"], """
            {
              "p": "select",
              "unique_id": "solaxhub_inverter_use_mode",
              "name": "Use mode",
              "options": ["self_use", "feed_in_priority", "backup", "manual"],
              "command_topic": "solaxhub/inverter/set/use_mode",
              "value_template": "{{ value_json.use_mode }}"
            }
            """);

    [Fact]
    public void Given_The_Power_Control_Mode_Then_The_Select_Offers_Exactly_The_Supported_Modes()
        => ShouldBeJson(Components(Build())["power_control_mode"], """
            {
              "p": "select",
              "unique_id": "solaxhub_inverter_power_control_mode",
              "name": "Power control mode",
              "options": ["disabled", "power_control", "push_power_zero", "self_consume_charge_discharge",
                          "self_consume_charge_only"],
              "command_topic": "solaxhub/inverter/set/power_control_mode",
              "value_template": "{{ value_json.power_control_mode }}"
            }
            """);

    [Fact]
    public void Given_The_Power_Target_Then_It_Is_A_Number_Limited_By_The_Option()
        => ShouldBeJson(Components(Build(inverterOptions: new InverterOptions { PowerControlMaxPower = 5000 }))["power_control_power_target"], """
            {
              "p": "number",
              "unique_id": "solaxhub_inverter_power_control_power_target",
              "name": "Power control target",
              "unit_of_measurement": "W",
              "device_class": "power",
              "command_topic": "solaxhub/inverter/set/power_control_power_target",
              "min": -5000,
              "max": 5000,
              "step": 1,
              "mode": "box",
              "value_template": "{{ value_json.power_control_power_target }}"
            }
            """);

    [Fact]
    public void Given_A_Diagnostic_Measurement_Then_It_Is_Marked_Diagnostic()
        => ShouldBeJson(Components(Build())["battery_temperature"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_battery_temperature",
              "name": "Battery temperature",
              "unit_of_measurement": "°C",
              "device_class": "temperature",
              "state_class": "measurement",
              "value_template": "{{ value_json.battery_temperature }}",
              "entity_category": "diagnostic"
            }
            """);

    [Fact]
    public void Given_A_Secondary_Measurement_Then_It_Is_A_Plain_Sensor_Not_Diagnostic()
        => ShouldBeJson(Components(Build())["pv_voltage1"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_pv_voltage1",
              "name": "PV 1 voltage",
              "unit_of_measurement": "V",
              "device_class": "voltage",
              "state_class": "measurement",
              "value_template": "{{ value_json.pv_voltage1 }}"
            }
            """);

    [Fact]
    public void Given_A_Raw_Code_Then_It_Is_A_Diagnostic_Sensor_Without_Unit()
        => ShouldBeJson(Components(Build())["use_mode_code"], """
            {
              "p": "sensor",
              "unique_id": "solaxhub_inverter_use_mode_code",
              "name": "Use mode code",
              "value_template": "{{ value_json.use_mode_code }}",
              "entity_category": "diagnostic"
            }
            """);

    [Fact]
    public void Given_The_Fault_Flag_Then_It_Is_A_Problem_Binary_Sensor()
        => ShouldBeJson(Components(Build())["has_fault"], """
            {
              "p": "binary_sensor",
              "unique_id": "solaxhub_inverter_has_fault",
              "name": "Fault",
              "device_class": "problem",
              "value_template": "{{ 'ON' if value_json.has_fault else 'OFF' }}",
              "entity_category": "diagnostic"
            }
            """);

    public static TheoryData<string, bool, bool, bool, bool> CapabilityCases => new()
    {
        { "everything", true, true, false, true },
        { "no battery", false, true, false, true },
        { "one PV string", true, false, false, true },
        { "three-phase", true, true, true, true },
        { "unrecognised model", true, true, false, false },
    };

    [Theory]
    [MemberData(nameof(CapabilityCases))]
    public void Given_Capabilities_Then_Exactly_The_Entities_That_Apply_Are_Announced(
        string scenario, bool battery, bool secondString, bool threePhase, bool control)
    {
        // Arrange
        var capabilities = new MqttCapabilities(battery, secondString, threePhase, control);

        // Act
        var keys = Components(Build(capabilities)).Select(c => c.Key).ToList();

        // Assert — the same set, in the same order, as the state JSON has
        keys.Should().Equal(MqttEntityCatalog.For(capabilities).Select(e => e.Key), scenario);
        keys.Any(k => k.StartsWith("battery_")).Should().Be(battery, scenario);
        keys.Contains("pv_power2").Should().Be(secondString, scenario);
        keys.Contains("grid_power_l1").Should().Be(threePhase, scenario);
        keys.Contains("grid_voltage").Should().Be(threePhase is false, scenario);
        keys.Contains("use_mode").Should().Be(control, scenario);
    }

    [Fact]
    public void Given_An_Unrecognised_Model_Then_No_Select_No_Number_And_No_Model()
    {
        // Act
        var discovery = Build(Full with { ControlAllowed = false }, new MqttDeviceInfo(TestSnapshots.UnknownSerial, null));

        // Assert
        discovery["dev"]!.AsObject().ContainsKey("mdl").Should().BeFalse();
        discovery["dev"]!["sn"]!.GetValue<string>().Should().Be(TestSnapshots.UnknownSerial);
        Components(discovery).Select(c => c.Value!["p"]!.GetValue<string>())
            .Should().OnlyContain(p => p == "sensor" || p == "binary_sensor");
        discovery.ToJsonString().Should().NotContain("command_topic");
    }

    [Fact]
    public void Given_Any_Entity_Then_The_Hub_Sets_No_Entity_Id_And_Reads_State_From_The_Shared_Topic()
    {
        // Act
        var discovery = Build();
        var json = discovery.ToJsonString();

        // Assert
        json.Should().NotContain("object_id").And.NotContain("default_entity_id");
        foreach (var (key, component) in Components(discovery))
        {
            var entity = component!.AsObject();
            entity["unique_id"]!.GetValue<string>().Should().Be($"solaxhub_inverter_{key}");
            entity["value_template"]!.GetValue<string>().Should().Contain($"value_json.{key} ");
            entity.ContainsKey("state_topic").Should().BeFalse("the state topic is shared at device level");
            entity["name"]!.GetValue<string>().Should().NotContain("Solax", "entity names carry no device name");
        }
    }

    [Fact]
    public void Given_A_Code_Sensor_Then_It_Is_Always_Diagnostic()
    {
        // Act
        var codes = Components(Build()).Where(c => c.Key.EndsWith("_code")).ToList();

        // Assert
        codes.Should().HaveCount(8);
        codes.Should().AllSatisfy(c =>
            c.Value!["entity_category"]!.GetValue<string>().Should().Be("diagnostic"));
    }

    [Theory]
    [MemberData(nameof(CapabilityCases))]
    public void Given_Any_Installation_Then_Every_Entity_Is_Announced_Enabled(
        string scenario, bool battery, bool secondString, bool threePhase, bool control)
    {
        // Act
        var discovery = Build(new MqttCapabilities(battery, secondString, threePhase, control));

        // Assert — Home Assistant enables an entity unless the message says otherwise
        Components(discovery).Count.Should().BePositive(scenario);
        discovery.ToJsonString().Should().NotContain("enabled_by_default", scenario);
    }

    [Fact]
    public void Given_Another_Topic_Prefix_Then_Device_Id_Unique_Ids_And_Every_Topic_Change()
    {
        // Act
        var first = Build();
        var second = Build(configure: o => o.TopicPrefix = "garage");
        var json = second.ToJsonString();

        // Assert — a second instance is a second device with no id in common
        second["dev"]!["ids"]![0]!.GetValue<string>().Should().Be("garage_inverter");
        second["state_topic"]!.GetValue<string>().Should().Be("garage/inverter/state");
        Components(second)["use_mode"]!["command_topic"]!.GetValue<string>().Should().Be("garage/inverter/set/use_mode");
        Components(second)["use_mode"]!["unique_id"]!.GetValue<string>().Should().Be("garage_inverter_use_mode");
        json.Should().NotContain("solaxhub_").And.NotContain("solaxhub/");

        var firstIds = Components(first).Select(c => c.Value!["unique_id"]!.GetValue<string>());
        var secondIds = Components(second).Select(c => c.Value!["unique_id"]!.GetValue<string>());
        firstIds.Should().NotIntersectWith(secondIds);
    }
}
