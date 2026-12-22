using System.Text.Json;
using FluentAssertions;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

public class MqttStateBuilderTests
{
    private static Dictionary<string, JsonElement> Parse(string json)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Given_A_Single_Phase_Hybrid_With_Battery_Then_The_State_Json_Is_Exactly_This()
    {
        // Act
        var state = TestStates.Build();

        // Assert — snake_case keys, numbers as numbers, in the unit and rounding of the entity table
        state.StateJson.Should().Be(
            "{" +
            "\"pv_power\":4000," +
            "\"pv_power1\":2500," +
            "\"pv_power2\":1500," +
            "\"battery_power\":-1234," +
            "\"battery_capacity\":87," +
            "\"house_load\":3250," +
            "\"inverter_power\":3000," +
            "\"feed_in_power\":-250," +
            "\"solar_energy_today\":12.3," +
            "\"solar_energy_total\":10738.7," +
            "\"battery_output_energy_today\":1.2," +
            "\"battery_input_energy_today\":3.4," +
            "\"battery_output_energy_total\":6525.4," +
            "\"battery_input_energy_total\":7612.9," +
            "\"feed_in_energy_total\":100.25," +
            "\"consume_energy_total\":1000.5," +
            "\"inverter_status\":\"normal\"," +
            "\"power_control_mode\":\"disabled\"," +
            "\"power_control_power_target\":null," +
            "\"use_mode\":\"self_use\"," +
            "\"pv_voltage1\":360," +
            "\"pv_voltage2\":320," +
            "\"pv_current1\":12.3," +
            "\"pv_current2\":4.5," +
            "\"battery_voltage\":110.8," +
            "\"battery_current\":-11.1," +
            "\"battery_temperature\":25.3," +
            "\"grid_voltage\":234," +
            "\"grid_current\":8.7," +
            "\"grid_frequency\":50.01," +
            "\"eps_voltage\":null," +
            "\"eps_current\":null," +
            "\"eps_power\":null," +
            "\"eps_frequency\":null," +
            "\"inverter_temperature\":41," +
            "\"radiator_temperature\":38," +
            "\"lock_state\":\"unlocked_advanced\"," +
            "\"has_fault\":false," +
            "\"inverter_fault_code\":0," +
            "\"charger_fault_code\":0," +
            "\"manager_fault_code\":0," +
            "\"bms_warning_code\":0," +
            "\"inverter_status_code\":2," +
            "\"lock_state_code\":2," +
            "\"use_mode_code\":0," +
            "\"power_control_mode_code\":0" +
            "}");

        state.Device.SerialNumber.Should().Be(TestSnapshots.X1Serial);
        state.Device.Model.Should().Be("X1-Hybrid-G4");
        state.UseModeCode.Should().Be(0);
    }

    [Fact]
    public void Given_Any_Installation_Then_The_Keys_Are_Exactly_Those_Of_The_Catalogue_That_Apply()
    {
        // Act
        var state = TestStates.Build();

        // Assert
        Parse(state.StateJson).Keys.Should().Equal(
            MqttEntityCatalog.For(state.Capabilities).Select(e => e.Key));
    }

    [Fact]
    public void Given_No_Battery_Then_There_Are_No_Battery_Keys()
    {
        // Act
        var keys = Parse(TestStates.Build(options: new InverterOptions { HasBattery = false }).StateJson).Keys;

        // Assert
        keys.Should().NotContain(k => k.StartsWith("battery_"));
        keys.Should().NotContain("bms_warning_code");
        keys.Should().Contain(["pv_power", "house_load", "feed_in_power", "use_mode"]);
    }

    [Fact]
    public void Given_One_Pv_String_Then_There_Are_No_Second_String_Keys()
    {
        // Act
        var keys = Parse(TestStates.Build(options: new InverterOptions { PvStrings = 1 }).StateJson).Keys;

        // Assert
        keys.Should().NotContain(["pv_power2", "pv_voltage2", "pv_current2"]);
        keys.Should().Contain(["pv_power", "pv_power1", "pv_voltage1", "pv_current1"]);
    }

    [Fact]
    public void Given_A_Three_Phase_Model_Then_Per_Phase_Keys_Replace_The_Single_Phase_Ones()
    {
        // Arrange
        var snapshot = TestSnapshots.Create(TestSnapshots.X3Serial) with
        {
            Grid = new GridState(-250, 100.25, 1000.5, 5001, 87,
                PhaseR: new GridPhase(31, 700), PhaseS: new GridPhase(-12, -280), PhaseT: new GridPhase(5, 110))
        };

        // Act
        var state = TestStates.Build(snapshot);
        var json = Parse(state.StateJson);

        // Assert
        state.Device.Model.Should().Be("X3-Hybrid-G4");
        json.Keys.Should().NotContain(["grid_voltage", "grid_current"]);
        json["grid_current_l1"].GetDouble().Should().Be(3.1);
        json["grid_current_l2"].GetDouble().Should().Be(-1.2);
        json["grid_current_l3"].GetDouble().Should().Be(0.5);
        json["grid_power_l1"].GetInt32().Should().Be(700);
        json["grid_power_l2"].GetInt32().Should().Be(-280);
        json["grid_power_l3"].GetInt32().Should().Be(110);
        json.Keys.Should().Contain(["use_mode", "power_control_mode", "power_control_power_target"]);
    }

    [Fact]
    public void Given_A_Single_Phase_Model_Then_There_Are_No_Per_Phase_Keys()
    {
        // Act
        var keys = Parse(TestStates.Build().StateJson).Keys;

        // Assert
        keys.Should().NotContain(k => k.EndsWith("_l1") || k.EndsWith("_l2") || k.EndsWith("_l3"));
    }

    [Fact]
    public void Given_An_Unrecognised_Model_Then_Measurements_And_Codes_But_No_Controls()
    {
        // Act
        var state = TestStates.Build(TestSnapshots.Create(TestSnapshots.UnknownSerial));
        var keys = Parse(state.StateJson).Keys;

        // Assert
        state.Device.Model.Should().BeNull();
        state.Capabilities.ControlAllowed.Should().BeFalse();
        keys.Should().NotContain(["use_mode", "power_control_mode", "power_control_power_target"]);
        keys.Should().Contain(["pv_power", "inverter_status", "use_mode_code", "power_control_mode_code"]);
    }

    [Fact]
    public void Given_Backup_Output_Then_Eps_Values_Are_Published_Scaled()
    {
        // Arrange
        var snapshot = TestSnapshots.Create() with { Eps = new EpsState(Voltage: 2301, Current: 43, Power: 990, Frequency: 4998) };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["eps_voltage"].GetDouble().Should().Be(230.1);
        json["eps_current"].GetDouble().Should().Be(4.3);
        json["eps_power"].GetInt32().Should().Be(990);
        json["eps_frequency"].GetDouble().Should().Be(49.98);
    }

    [Fact]
    public void Given_No_Backup_Output_Then_Eps_Values_Are_Null_Not_Zero()
    {
        // Act
        var json = Parse(TestStates.Build().StateJson);

        // Assert
        json["eps_voltage"].ValueKind.Should().Be(JsonValueKind.Null);
        json["eps_current"].ValueKind.Should().Be(JsonValueKind.Null);
        json["eps_power"].ValueKind.Should().Be(JsonValueKind.Null);
        json["eps_frequency"].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Given_No_Commanded_Target_Then_It_Is_Null_And_Once_Commanded_It_Is_The_Held_Value()
    {
        // Act
        var unknown = Parse(TestStates.Build().StateJson);
        var commanded = Parse(TestStates.Build(powerTarget: -1500).StateJson);
        var zero = Parse(TestStates.Build(powerTarget: 0).StateJson);

        // Assert — 0 W is a real target, not "unknown"
        unknown["power_control_power_target"].ValueKind.Should().Be(JsonValueKind.Null);
        commanded["power_control_power_target"].GetInt32().Should().Be(-1500);
        zero["power_control_power_target"].GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData(4)]   // peak shaving
    [InlineData(5)]   // smart schedule
    [InlineData(99)]
    public void Given_A_Use_Mode_Without_A_Text_Then_Text_Is_Null_And_Code_Is_The_Register_Value(int code)
    {
        // Arrange — the domain enum collapses these to Unknown; the raw code must survive
        var snapshot = TestSnapshots.Create() with { UseMode = InverterUseMode.Unknown, UseModeCode = (ushort)code };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["use_mode"].ValueKind.Should().Be(JsonValueKind.Null);
        json["use_mode_code"].GetInt32().Should().Be(code);
    }

    [Theory]
    [InlineData(0, "self_use")]
    [InlineData(1, "feed_in_priority")]
    [InlineData(2, "backup")]
    [InlineData(3, "manual")]
    public void Given_A_Use_Mode_Register_Value_Then_The_Text_Is_The_Gen4_Meaning(int code, string expected)
    {
        // Arrange — the code alone decides; the (renumbered) domain enum is not consulted
        var snapshot = TestSnapshots.Create() with { UseModeCode = (ushort)code };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["use_mode"].GetString().Should().Be(expected);
        json["use_mode_code"].GetInt32().Should().Be(code);
    }

    [Theory]
    [InlineData(PowerControlMode.Disabled, "disabled", 0)]
    [InlineData(PowerControlMode.PowerControlMode, "power_control", 1)]
    [InlineData(PowerControlMode.PushPowerZeroMode, "push_power_zero", 5)]
    [InlineData(PowerControlMode.SelfConsumeChargeDischargeMode, "self_consume_charge_discharge", 6)]
    [InlineData(PowerControlMode.SelfConsumeChargeOnlyMode, "self_consume_charge_only", 7)]
    [InlineData(PowerControlMode.SocTargetControlMode, null, 3)]   // needs parameters the hub does not write
    [InlineData((PowerControlMode)12, null, 12)]                   // max output: not offered until verified
    public void Given_A_Power_Control_Mode_Then_Text_And_Code_Are(PowerControlMode mode, string? expectedText, int expectedCode)
    {
        // Arrange
        var snapshot = TestSnapshots.Create() with { PowerControlMode = mode };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["power_control_mode"].GetString().Should().Be(expectedText);
        json["power_control_mode_code"].GetInt32().Should().Be(expectedCode);
    }

    [Theory]
    [InlineData(InverterStatus.WaitMode, "wait", 0)]
    [InlineData(InverterStatus.NormalMode, "normal", 2)]
    [InlineData(InverterStatus.PermanentFaultMode, "permanent_fault", 4)]
    [InlineData(InverterStatus.EpsMode, "eps", 7)]
    [InlineData(InverterStatus.GenRunMode, "gen_run", 13)]
    [InlineData((InverterStatus)150, null, 50)]
    public void Given_An_Inverter_Status_Then_The_Code_Is_The_Register_Value_Not_The_Enum(InverterStatus status, string? expectedText, int expectedCode)
    {
        // Arrange
        var snapshot = TestSnapshots.Create() with { Status = status };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["inverter_status"].GetString().Should().Be(expectedText);
        json["inverter_status_code"].GetInt32().Should().Be(expectedCode);
    }

    [Theory]
    [InlineData(0, "locked")]
    [InlineData(1, "unlocked")]
    [InlineData(2, "unlocked_advanced")]
    public void Given_A_Lock_State_Register_Value_Then_Text_And_Code_Are(int code, string expectedText)
    {
        // Arrange
        var snapshot = TestSnapshots.Create() with { LockStateCode = (ushort)code };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["lock_state"].GetString().Should().Be(expectedText);
        json["lock_state_code"].GetInt32().Should().Be(code);
    }

    [Fact]
    public void Given_A_Fault_Code_Then_Has_Fault_Is_True_And_The_Raw_Code_Is_Published()
    {
        // Arrange
        var snapshot = TestSnapshots.Create() with { Faults = new FaultState(65538, 0, 0, 0) };

        // Act
        var json = Parse(TestStates.Build(snapshot).StateJson);

        // Assert
        json["has_fault"].GetBoolean().Should().BeTrue();
        json["inverter_fault_code"].GetInt64().Should().Be(65538);
    }

    [Fact]
    public void Given_A_Padded_Serial_Then_The_Device_Serial_Is_Trimmed()
    {
        // Act
        var state = TestStates.Build(TestSnapshots.Create("H4502ABC\0\0\0\0  "));

        // Assert
        state.Device.SerialNumber.Should().Be("H4502ABC");
    }

    public static TheoryData<string, int[], string[]> EnumerationTables => new()
    {
        {
            "inverter_status", Enumerable.Range(0, 14).ToArray(),
            ["wait", "check", "normal", "fault", "permanent_fault", "update", "eps_check", "eps", "self_test", "idle",
                "standby", "pv_wake_up_bat", "gen_check", "gen_run"]
        },
        { "lock_state", [0, 1, 2], ["locked", "unlocked", "unlocked_advanced"] },
        { "use_mode", [0, 1, 2, 3], ["self_use", "feed_in_priority", "backup", "manual"] },
        {
            "power_control_mode", [0, 1, 5, 6, 7],
            ["disabled", "power_control", "push_power_zero", "self_consume_charge_discharge", "self_consume_charge_only"]
        },
    };

    [Theory]
    [MemberData(nameof(EnumerationTables))]
    public void Given_An_Enumeration_Then_Code_And_Text_Map_Both_Ways(string name, int[] codes, string[] texts)
    {
        // Arrange
        var enumeration = name switch
        {
            "inverter_status" => MqttEnumerations.InverterStatus,
            "lock_state" => MqttEnumerations.LockState,
            "use_mode" => MqttEnumerations.UseMode,
            _ => MqttEnumerations.PowerControlMode
        };

        // Assert — the public option values, in register order, and back again
        enumeration.Options.Should().Equal(texts);
        for (var i = 0; i < codes.Length; i++)
        {
            enumeration.TextOf(codes[i]).Should().Be(texts[i]);
            enumeration.TryCodeOf(texts[i], out var code).Should().BeTrue();
            code.Should().Be(codes[i]);
        }

        enumeration.TextOf(999).Should().BeNull();
        enumeration.TryCodeOf("no_such_value", out _).Should().BeFalse();
        enumeration.TryCodeOf(texts[0].ToUpperInvariant(), out _).Should().BeFalse("option values are case-sensitive");
    }

    [Fact]
    public void Given_The_Catalogue_Then_Every_Key_Is_Unique_And_Snake_Case()
    {
        // Assert
        var keys = MqttEntityCatalog.Entities.Select(e => e.Key).ToList();
        keys.Should().OnlyHaveUniqueItems();
        keys.Should().AllSatisfy(k => k.Should().MatchRegex("^[a-z][a-z0-9_]*$"));
    }
}
