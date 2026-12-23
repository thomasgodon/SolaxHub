using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SolaxHub.Application.Common;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Modbus;
using SolaxHub.Infrastructure.Modbus.Registers;
using SolaxHub.Infrastructure.Mqtt.Discovery;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.State;
using SolaxHub.Integration.Tests.Fixtures;
using SolaxHub.Integration.Tests.Mqtt;
using Xunit;

namespace SolaxHub.Integration.Tests.Inverter;

/// <summary>
/// The register catalogue from the registers to MQTT: what is read for which inverter, how it
/// comes out, and that only what the inverter delivers is offered.
/// </summary>
public partial class RegisterCatalogTests
{
    private const ushort ProtocolRegister = 0x0082;

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex SnakeCase();

    // A text may start with a digit ("50_hz").
    [GeneratedRegex("^[a-z0-9][a-z0-9_]*$")]
    private static partial Regex SnakeCaseText();

    private static ModbusRegisterBank Bank(string serial = TestSnapshots.X1Serial, ushort protocolVersion = 7)
        => new ModbusRegisterBank()
            .SetHoldingText(HoldingRegisters.SeriesNumber, serial)
            .SetHolding(ProtocolRegister, protocolVersion);

    private static async Task<InverterSnapshot> ReadAsync(ModbusRegisterBank bank)
        => await new InverterRepository(bank.Client, NullLogger<InverterRepository>.Instance)
            .ReadSnapshotAsync(CancellationToken.None);

    // ---- The table itself -------------------------------------------------------------------

    [Fact]
    public void Given_The_Catalogue_Then_Keys_And_Texts_Are_Snake_Case()
    {
        foreach (var value in RegisterCatalog.Values)
        {
            SnakeCase().IsMatch(value.Key).Should().BeTrue("'{0}' is an MQTT key", value.Key);
            foreach (var text in value.Texts?.Values ?? [])
                SnakeCaseText().IsMatch(text).Should().BeTrue("'{0}' is a state of {1}", text, value.Key);
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 7)]
    [InlineData(false, 99)]
    [InlineData(false, 100)]
    [InlineData(true, 7)]
    [InlineData(true, 150)]
    public void Given_An_Inverter_Then_Every_Key_Has_One_Register(bool threePhase, ushort protocolVersion)
    {
        var values = RegisterCatalog.For(threePhase, protocolVersion).ToList();

        values.Select(v => v.Key).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Given_The_Catalogue_Then_No_Key_Is_Taken_Twice_On_Mqtt()
    {
        // The hand-written entities and the catalogue share one key space.
        MqttEntityCatalog.Entities.Select(e => e.Key).Should().OnlyHaveUniqueItems();
        MqttEntityCatalog.Entities.Where(e => e.Reading is not null).Select(e => e.Key)
            .Should().BeEquivalentTo(RegisterCatalog.Values.Select(v => v.Key).Distinct());
    }

    [Fact]
    public void Given_Variants_Of_One_Key_Then_They_Are_The_Same_Entity()
    {
        foreach (var variants in RegisterCatalog.Values.GroupBy(v => v.Key).Where(g => g.Count() > 1))
        {
            variants.Select(v => (v.Name, v.Quantity, v.IsText, v.Battery, v.Diagnostic, v.Setting)).Distinct()
                .Should().HaveCount(1, "'{0}' is one entity whatever register it comes from", variants.Key);
        }
    }

    [Fact]
    public void Given_The_Catalogue_Then_The_Registration_Codes_Are_Not_In_It()
    {
        // A registration code pairs the inverter with a cloud account: it is on no output.
        RegisterCatalog.Values.Should().NotContain(v => v.Key.Contains("registration"));
        RegisterCatalog.Values.Where(v => v.Kind is RegisterKind.Holding)
            .Should().NotContain(v => v.Address < 0xAF && v.Field.End > 0xAA, "holding 0xAA to 0xAE is the registration code");
    }

    [Fact]
    public void Given_The_Catalogue_Then_Settings_Are_Holding_Registers_And_Measurements_Input_Registers()
    {
        foreach (var value in RegisterCatalog.Values)
            value.Kind.Should().Be(value.Setting ? RegisterKind.Holding : RegisterKind.Input, "that is where {0} is read", value.Key);
    }

    // ---- Reading ----------------------------------------------------------------------------

    [Fact]
    public async Task Given_The_Registers_Of_A_Real_Inverter_Should_Decode_Them()
    {
        // Arrange — as an X1-Hybrid-G4 answered on 2026-12-23
        var bank = Bank()
            .SetInput(0x50, 0x0005)                 // yield today 0.5 kWh
            .SetInput(0x52, 0xD5A0, 0x0001)         // yield total 12022.4 kWh
            .SetInput(0x9A, 0x097B, 0x0000)         // consumed today 24.27 kWh
            .SetInput(0x17, 1)                      // BMS connected
            .SetInput(0x24, 0x0106)                 // 26.2 A
            .SetInput(0xBA, 0x00B7)                 // 18.3 °C
            .SetInput(0xBC, 0x0C6B)                 // 3.179 V
            .SetInput(0x88, 0x7A94, 0x0004)         // 29352.4 h
            .SetInput(0x106, 0xFF28, 0xFFFF)        // -216 W
            .SetInput(0x116, 0x149E, 0x0000)        // 5278 Wh
            .SetInput(0x118, 0x020A, 0x0000);       // 522 Wh

        // Act
        var readings = (await ReadAsync(bank)).Readings!;

        // Assert
        readings["yield_energy_today"].Number.Should().Be(0.5);
        readings["yield_energy_total"].Number.Should().Be(12022.4);
        readings["consume_energy_today"].Number.Should().Be(24.27);
        readings["bms_connect_state"].Text.Should().Be("connected");
        readings["bms_charge_max_current"].Number.Should().Be(26.2);
        readings["battery_cell_temperature_high"].Number.Should().Be(18.3);
        readings["battery_cell_voltage_high"].Number.Should().Be(3.179);
        readings["grid_mode_runtime"].Number.Should().Be(29352.4);
        readings["power_control_active_power"].Number.Should().Be(-216);
        readings["battery_chargeable_energy"].Number.Should().Be(5278);
        readings["battery_remaining_energy"].Number.Should().Be(522);
        // A register that holds 0 is a value, not a missing one.
        readings["feed_in_energy_today"].Number.Should().Be(0);
    }

    [Fact]
    public async Task Given_An_Old_Protocol_Version_Should_Leave_Out_What_That_Firmware_Does_Not_Fill()
    {
        var bank = Bank(protocolVersion: 7).SetInput(0xC0, 0xFF6C);

        var readings = (await ReadAsync(bank)).Readings!;

        readings.Should().NotContainKeys("battery_state_of_health", "grid_meter_voltage", "pv_power_raw");
        readings.Should().ContainKey("battery_remaining_energy");
        readings["grid_reactive_power"].Number.Should().Be(-148, "below protocol 100 it is the 16-bit register 0xC0");
        bank.Requests.Should().NotContain(r => r.Kind == RegisterKind.Input && r.Address <= 0xBF && 0xBF < r.End && r.Count == 1);
    }

    [Fact]
    public async Task Given_Protocol_100_Should_Read_The_Newer_Registers()
    {
        var bank = Bank(protocolVersion: 100)
            .SetInput(0xBF, 97)
            .SetInput(0xC9, 2301)
            .SetInput(0xD2, 0xFF6C, 0xFFFF);

        var readings = (await ReadAsync(bank)).Readings!;

        readings["battery_state_of_health"].Number.Should().Be(97);
        readings["grid_meter_voltage"].Number.Should().Be(230.1);
        readings["grid_reactive_power"].Number.Should().Be(-148, "from protocol 100 on it is the 32-bit register 0xD2");
        readings.Should().NotContainKey("battery_remaining_energy");
    }

    [Fact]
    public async Task Given_An_Inverter_That_Does_Not_Say_Its_Protocol_Version_Should_Read_As_For_The_Oldest()
    {
        var bank = Bank();
        bank.RefusedHolding.Add(ProtocolRegister);

        var readings = (await ReadAsync(bank)).Readings!;

        readings.Should().ContainKey("yield_energy_today").And.NotContainKey("battery_state_of_health");
    }

    [Fact]
    public async Task Given_A_Single_Phase_Inverter_Should_Not_Read_The_Three_Phase_Values()
    {
        var readings = (await ReadAsync(Bank())).Readings!;

        readings.Keys.Should().NotContain(k => k.EndsWith("_l1") || k.EndsWith("_l2") || k.EndsWith("_l3"));
    }

    [Fact]
    public async Task Given_A_Three_Phase_Inverter_Should_Read_Its_Values_Per_Phase()
    {
        var bank = Bank(TestSnapshots.X3Serial)
            .SetInput(0x6A, 2301).SetInput(0x6E, 2295).SetInput(0x72, 2310)
            .SetInput(0x84, 0xFF38, 0xFFFF);

        var readings = (await ReadAsync(bank)).Readings!;

        readings["grid_voltage_l1"].Number.Should().Be(230.1);
        readings["grid_voltage_l2"].Number.Should().Be(229.5);
        readings["grid_voltage_l3"].Number.Should().Be(231);
        readings["feed_in_power_l2"].Number.Should().Be(-200);
    }

    [Fact]
    public async Task Given_A_Refused_Catalogue_Register_Should_Leave_Out_That_Value_Only()
    {
        // Arrange — this firmware has no cell voltages
        var bank = Bank().SetInput(0x50, 12).SetInput(0xBA, 183);
        bank.RefusedInput.Add(0xBC);
        bank.RefusedInput.Add(0xBD);

        // Act
        var snapshot = await ReadAsync(bank);

        // Assert — the poll succeeds, the neighbours are there
        snapshot.Readings.Should().NotContainKeys("battery_cell_voltage_high", "battery_cell_voltage_low");
        snapshot.Readings!["battery_cell_temperature_high"].Number.Should().Be(18.3);
        snapshot.Readings["yield_energy_today"].Number.Should().Be(1.2);
    }

    [Fact]
    public async Task Given_The_Settings_Of_A_Real_Inverter_Should_Decode_Them()
    {
        // Arrange — holding registers as an X1-Hybrid-G4 answered on 2026-12-23
        var bank = Bank()
            .SetHoldingText(0x07, "Solax         ")
            .SetHolding(0x7D, 18).SetHolding(0x83, 15)
            .SetHolding(0x85, 40, 33, 11, 23, 12, 26)
            .SetHolding(0x8C, 0).SetHolding(0x8D, 1)
            .SetHolding(0x90, 300).SetHolding(0x91, 300)
            .SetHolding(0x93, 0x0A00).SetHolding(0x94, 30).SetHolding(0x95, 0x640A).SetHolding(0x96, 0x321E)
            .SetHolding(0x97, 0x0000).SetHolding(0x9A, 0x3B17)
            .SetHolding(0xB5, 60000).SetHolding(0xB6, 60000).SetHolding(0xB8, 10).SetHolding(0xB9, 0)
            .SetHolding(0xBA, 3000).SetHolding(0xD7, 100)
            .SetHolding(0x105, 1).SetHolding(0x108, 1).SetHolding(0x115, 0).SetHolding(0x117, 276);

        // Act
        var readings = (await ReadAsync(bank)).Readings!;

        // Assert
        readings["manufacturer"].Text.Should().Be("Solax");
        readings["model_number"].Text.Should().BeEmpty("this inverter leaves it blank");
        readings["firmware_dsp_minor"].Number.Should().Be(18);
        readings["firmware_arm_minor"].Number.Should().Be(15);
        readings["modbus_protocol_version"].Number.Should().Be(7);
        readings["inverter_clock"].Text.Should().Be("2026-12-23 11:33");
        readings["manual_mode"].Text.Should().Be("stop_charge_and_discharge");
        readings["battery_type"].Text.Should().Be("lithium");
        readings["battery_charge_max_current"].Number.Should().Be(30);
        readings["self_use_discharge_min_soc"].Number.Should().Be(10, "the high byte of 0x93");
        readings["self_use_night_charge"].Text.Should().Be("disabled", "the low byte of 0x93");
        readings["self_use_night_charge_upper_soc"].Number.Should().Be(30);
        readings["feed_in_night_charge_upper_soc"].Number.Should().Be(100);
        readings["feed_in_discharge_min_soc"].Number.Should().Be(10);
        readings["backup_night_charge_upper_soc"].Number.Should().Be(50);
        readings["backup_discharge_min_soc"].Number.Should().Be(30);
        readings["charge_start_1"].Text.Should().Be("00:00");
        readings["discharge_end_1"].Text.Should().Be("23:59");
        readings["export_control_user_limit"].Number.Should().Be(60000);
        readings["eps_min_soc"].Number.Should().Be(10);
        readings["eps_frequency_setting"].Text.Should().Be("50_hz");
        readings["rated_power"].Number.Should().Be(3000);
        readings["main_breaker_current_limit"].Number.Should().Be(100);
        readings["machine_type"].Text.Should().Be("x1");
        readings["meter_function"].Text.Should().Be("enabled");
        readings["ct_meter_setting"].Text.Should().Be("meter");
        readings["fvrt_voltage_upper"].Number.Should().Be(276);
    }

    [Fact]
    public async Task Given_An_Old_Protocol_Version_Should_Not_Read_The_Settings_That_Firmware_Does_Not_Have()
    {
        // On protocol 7 the holding registers from 0x138 on mirror the input registers.
        var bank = Bank(protocolVersion: 7).SetHolding(0x154, 9);

        var readings = (await ReadAsync(bank)).Readings!;

        readings.Keys.Should().NotContain(k => k.StartsWith("generator_") || k.StartsWith("peak_shaving_"));
        readings.Should().ContainKey("mppt_setting");
        bank.Requests.Should().NotContain(r => r.Kind == RegisterKind.Holding && r.End > 0x122);
    }

    [Fact]
    public async Task Given_Protocol_100_Should_Read_Generator_And_Peak_Shaving_Settings()
    {
        var bank = Bank(protocolVersion: 100)
            .SetHolding(0x131, 2).SetHolding(0x143, 120).SetHolding(0x14F, 0x1E11).SetHolding(0x153, 2500);

        var readings = (await ReadAsync(bank)).Readings!;

        readings["generator_control"].Text.Should().Be("dry_contact");
        readings["generator_max_run_time"].Number.Should().Be(120);
        readings["peak_shaving_discharge_start_1"].Text.Should().Be("17:30");
        readings["peak_shaving_discharge_limit_1"].Number.Should().Be(2500);
        readings.Should().NotContainKey("mppt_setting");
    }

    [Fact]
    public async Task Given_A_Three_Phase_Inverter_Should_Scale_The_Export_Limit_By_Ten()
    {
        var single = (await ReadAsync(Bank().SetHolding(0xB6, 500))).Readings!;
        var three = (await ReadAsync(Bank(TestSnapshots.X3Serial).SetHolding(0xB6, 500))).Readings!;

        single["export_control_user_limit"].Number.Should().Be(500);
        three["export_control_user_limit"].Number.Should().Be(5000);
        single.Should().NotContainKey("phase_power_balance");
        three.Should().ContainKey("phase_power_balance");
    }

    [Fact]
    public async Task Given_The_Whole_Catalogue_Should_Still_Need_Only_A_Handful_Of_Requests()
    {
        var old = Bank(protocolVersion: 7);
        var current = Bank(TestSnapshots.X3Serial, protocolVersion: 100);

        await ReadAsync(old);
        await ReadAsync(current);

        old.Requests.Should().HaveCountLessThanOrEqualTo(14, "that is {0}", string.Join(", ", old.Requests));
        current.Requests.Should().HaveCountLessThanOrEqualTo(18, "that is {0}", string.Join(", ", current.Requests));
    }

    // ---- MQTT -------------------------------------------------------------------------------

    private static InverterSnapshot WithReadings(params (string Key, InverterReading Reading)[] readings)
        => TestSnapshots.Create() with { Readings = readings.ToDictionary(r => r.Key, r => r.Reading) };

    [Fact]
    public void Given_Readings_Then_The_State_Carries_Them_After_The_Other_Keys()
    {
        // Arrange
        var snapshot = WithReadings(
            ("yield_energy_today", InverterReading.Of(0.5)),
            ("battery_chargeable_energy", InverterReading.Of(5278)),
            ("bms_connect_state", InverterReading.Of("connected")),
            ("grid_status", InverterReading.Of((string?)null)));

        // Act
        var state = TestStates.Build(snapshot);
        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(state.StateJson)!;

        // Assert
        json["yield_energy_today"].GetDouble().Should().Be(0.5);
        json["battery_chargeable_energy"].GetRawText().Should().Be("5278", "a whole number has no decimals");
        json["bms_connect_state"].GetString().Should().Be("connected");
        json["grid_status"].ValueKind.Should().Be(JsonValueKind.Null);
        json.Should().NotContainKey("battery_state_of_health", "the inverter did not deliver it");
        json.Keys.Should().Equal(MqttEntityCatalog.For(state.Capabilities).Select(e => e.Key));
    }

    [Fact]
    public void Given_No_Battery_Then_The_Battery_Readings_Are_Not_Offered()
    {
        var snapshot = WithReadings(
            ("yield_energy_today", InverterReading.Of(0.5)),
            ("battery_chargeable_energy", InverterReading.Of(5278)));

        var state = TestStates.Build(snapshot, new InverterOptions { HasBattery = false });

        state.StateJson.Should().Contain("yield_energy_today").And.NotContain("battery_chargeable_energy");
    }

    [Fact]
    public void Given_The_Same_Readings_Twice_Then_The_Capabilities_Are_Equal()
    {
        // Discovery is sent again when the capabilities differ: not on every poll.
        var first = TestStates.Build(WithReadings(("yield_energy_today", InverterReading.Of(0.5)))).Capabilities;
        var second = TestStates.Build(WithReadings(("yield_energy_today", InverterReading.Of(0.6)))).Capabilities;
        var other = TestStates.Build(WithReadings(("yield_energy_total", InverterReading.Of(1)))).Capabilities;

        second.Should().Be(first);
        second.GetHashCode().Should().Be(first.GetHashCode());
        other.Should().NotBe(first);
    }

    [Fact]
    public void Given_Readings_Then_Discovery_Announces_Them_As_Read_Only_Sensors()
    {
        // Arrange
        var capabilities = new MqttCapabilities(HasBattery: true, HasSecondPvString: true, IsThreePhase: false, ControlAllowed: true)
        {
            Readings = MqttReadingKeys.Of(["yield_energy_today", "battery_cell_voltage_high", "bms_connect_state"])
        };
        var builder = new MqttDiscoveryBuilder(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Microsoft.Extensions.Options.Options.Create(new InverterOptions()),
            new HubVersion("2.0.0"));

        // Act
        var components = JsonNode.Parse(builder.Build(new("SN", "X1-Hybrid-G4"), capabilities))!["cmps"]!.AsObject();

        // Assert
        JsonNode.DeepEquals(components["yield_energy_today"], JsonNode.Parse("""
            { "p": "sensor", "unique_id": "solaxhub_inverter_yield_energy_today", "name": "Yield today",
              "unit_of_measurement": "kWh", "device_class": "energy", "state_class": "total_increasing",
              "value_template": "{{ value_json.yield_energy_today }}" }
            """)).Should().BeTrue("but was {0}", components["yield_energy_today"]);
        JsonNode.DeepEquals(components["battery_cell_voltage_high"], JsonNode.Parse("""
            { "p": "sensor", "unique_id": "solaxhub_inverter_battery_cell_voltage_high", "name": "Battery cell voltage high",
              "unit_of_measurement": "V", "device_class": "voltage", "state_class": "measurement",
              "value_template": "{{ value_json.battery_cell_voltage_high }}", "entity_category": "diagnostic" }
            """)).Should().BeTrue("but was {0}", components["battery_cell_voltage_high"]);
        JsonNode.DeepEquals(components["bms_connect_state"], JsonNode.Parse("""
            { "p": "sensor", "unique_id": "solaxhub_inverter_bms_connect_state", "name": "BMS connection",
              "value_template": "{{ value_json.bms_connect_state }}", "entity_category": "diagnostic" }
            """)).Should().BeTrue("but was {0}", components["bms_connect_state"]);
        components.Select(c => c.Key).Should().NotContain("yield_energy_total", "the inverter did not deliver it");
    }

    [Fact]
    public void Given_Settings_Then_Discovery_Announces_Them_Diagnostic_Without_Statistics_Or_Command()
    {
        // Arrange
        var capabilities = new MqttCapabilities(HasBattery: true, HasSecondPvString: true, IsThreePhase: false, ControlAllowed: true)
        {
            Readings = MqttReadingKeys.Of(RegisterCatalog.Values.Select(v => v.Key))
        };
        var builder = new MqttDiscoveryBuilder(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Microsoft.Extensions.Options.Options.Create(new InverterOptions()),
            new HubVersion("2.0.0"));

        // Act
        var payload = builder.Build(new("SN", "X1-Hybrid-G4"), capabilities);
        var components = JsonNode.Parse(payload)!["cmps"]!.AsObject();

        // Assert
        JsonNode.DeepEquals(components["self_use_discharge_min_soc"], JsonNode.Parse("""
            { "p": "sensor", "unique_id": "solaxhub_inverter_self_use_discharge_min_soc", "name": "Self use minimum SOC",
              "unit_of_measurement": "%",
              "value_template": "{{ value_json.self_use_discharge_min_soc }}", "entity_category": "diagnostic" }
            """)).Should().BeTrue("but was {0}", components["self_use_discharge_min_soc"]);
        JsonNode.DeepEquals(components["charge_start_1"], JsonNode.Parse("""
            { "p": "sensor", "unique_id": "solaxhub_inverter_charge_start_1", "name": "Forced charge start 1",
              "value_template": "{{ value_json.charge_start_1 }}", "entity_category": "diagnostic" }
            """)).Should().BeTrue("but was {0}", components["charge_start_1"]);

        foreach (var setting in RegisterCatalog.Values.Where(v => v.Setting))
        {
            var component = components[setting.Key]!.AsObject();
            component["p"]!.GetValue<string>().Should().Be("sensor");
            component["entity_category"]!.GetValue<string>().Should().Be("diagnostic");
            component.Select(c => c.Key).Should().NotContain(["command_topic", "state_class"], "{0} is a setting, read-only", setting.Key);
        }

        // Everything at once is the largest discovery message there can be.
        System.Text.Encoding.UTF8.GetByteCount(payload).Should().BeLessThan(128 * 1024);
        components.Where(c => c.Value!["command_topic"] is not null).Select(c => c.Key)
            .Should().BeEquivalentTo(MqttEntityCatalog.PowerControlMode, MqttEntityCatalog.PowerControlPowerTarget, MqttEntityCatalog.UseMode);
    }
}
