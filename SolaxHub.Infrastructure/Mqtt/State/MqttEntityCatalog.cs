using SolaxHub.Application.Inverter;
using SolaxHub.Domain.Inverter;

namespace SolaxHub.Infrastructure.Mqtt.State;

/// <summary>
/// The one table of everything the hub offers over MQTT. The state builder, discovery and command
/// validation all read it, so a key cannot exist in one and be missing in another.
/// <para>
/// PUBLIC INTERFACE: keys, option values and (through them) unique ids are what people build
/// automations and dashboards on. Renaming or removing one is a breaking change and needs a major
/// version. Adding an entity is not. The README lists every key; a test compares the two.
/// </para>
/// </summary>
internal static class MqttEntityCatalog
{
    public const string PowerControlMode = "power_control_mode";
    public const string PowerControlPowerTarget = "power_control_power_target";
    public const string UseMode = "use_mode";

    private const string Measurement = "measurement";
    private const string TotalIncreasing = "total_increasing";

    public static IReadOnlyList<MqttEntity> Entities { get; } =
    [
        // ---- Enabled by default -------------------------------------------------------------
        Power("pv_power", "PV power", MqttCondition.Always, c => c.Inverter.Solar.TotalPower()),
        Power("pv_power1", "PV 1 power", MqttCondition.Always, c => c.Inverter.Solar.Power1),
        Power("pv_power2", "PV 2 power", MqttCondition.SecondPvString, c => c.Inverter.Solar.Power2),
        // The inverter's own sign: positive = charging, negative = discharging.
        Power("battery_power", "Battery power", MqttCondition.Battery, c => c.Inverter.Battery.Power),
        Sensor("battery_capacity", "Battery state of charge", "%", "battery", Measurement, MqttCondition.Battery,
            c => c.Inverter.Battery.Capacity),
        Power("house_load", "House load", MqttCondition.Always, c => c.Inverter.HouseLoad),
        Power("inverter_power", "Inverter power", MqttCondition.Always, c => c.Inverter.InverterPower),
        // Positive = export, negative = import.
        Power("feed_in_power", "Feed-in power", MqttCondition.Always, c => c.Inverter.Grid.FeedInPower),
        Energy("solar_energy_today", "Solar energy today", MqttCondition.Always, c => c.Inverter.Solar.EnergyToday),
        Energy("solar_energy_total", "Solar energy total", MqttCondition.Always, c => c.Inverter.Solar.EnergyTotal),
        Energy("battery_output_energy_today", "Battery discharge energy today", MqttCondition.Battery, c => c.Inverter.Battery.OutputToday),
        Energy("battery_input_energy_today", "Battery charge energy today", MqttCondition.Battery, c => c.Inverter.Battery.InputToday),
        Energy("battery_output_energy_total", "Battery discharge energy total", MqttCondition.Battery, c => c.Inverter.Battery.OutputTotal),
        Energy("battery_input_energy_total", "Battery charge energy total", MqttCondition.Battery, c => c.Inverter.Battery.InputTotal),
        Energy("feed_in_energy_total", "Feed-in energy total", MqttCondition.Always, c => c.Inverter.Grid.FeedInEnergy),
        Energy("consume_energy_total", "Grid consumption energy total", MqttCondition.Always, c => c.Inverter.Grid.ConsumeEnergy),
        EnumSensor("inverter_status", "Inverter status", MqttEnumerations.InverterStatus, c => c.Inverter.StatusCode),
        // Read back from the inverter, so never optimistic.
        new MqttEntity(PowerControlMode, MqttPlatform.Select, "Power control mode", MqttCondition.Control,
            c => MqttEnumerations.PowerControlMode.TextOf((int)c.Inverter.PowerControlMode))
        {
            Enumeration = MqttEnumerations.PowerControlMode
        },
        // No read-back exists for the target: this is what the hub holds, null until commanded.
        new MqttEntity(PowerControlPowerTarget, MqttPlatform.Number, "Power control target", MqttCondition.Control,
            c => c.PowerTargetWatts)
        {
            Unit = "W",
            DeviceClass = "power"
        },
        new MqttEntity(UseMode, MqttPlatform.Select, "Use mode", MqttCondition.Control,
            c => MqttEnumerations.UseMode.TextOf(c.Inverter.UseModeCode))
        {
            Enumeration = MqttEnumerations.UseMode
        },

        // ---- Disabled by default ------------------------------------------------------------
        Sensor("pv_voltage1", "PV 1 voltage", "V", "voltage", Measurement, MqttCondition.Always,
            c => c.Inverter.Solar.Voltage1Volts(), enabled: false),
        Sensor("pv_voltage2", "PV 2 voltage", "V", "voltage", Measurement, MqttCondition.SecondPvString,
            c => c.Inverter.Solar.Voltage2Volts(), enabled: false),
        Sensor("pv_current1", "PV 1 current", "A", "current", Measurement, MqttCondition.Always,
            c => c.Inverter.Solar.Current1Amps(), enabled: false),
        Sensor("pv_current2", "PV 2 current", "A", "current", Measurement, MqttCondition.SecondPvString,
            c => c.Inverter.Solar.Current2Amps(), enabled: false),
        Sensor("battery_voltage", "Battery voltage", "V", "voltage", Measurement, MqttCondition.Battery,
            c => c.Inverter.Battery.VoltageVolts(), enabled: false),
        // Same sign as battery_power.
        Sensor("battery_current", "Battery current", "A", "current", Measurement, MqttCondition.Battery,
            c => c.Inverter.Battery.CurrentAmps(), enabled: false),
        Sensor("battery_temperature", "Battery temperature", "°C", "temperature", Measurement, MqttCondition.Battery,
            c => c.Inverter.Battery.TemperatureCelsius(), enabled: false, diagnostic: true),
        Sensor("grid_voltage", "Grid voltage", "V", "voltage", Measurement, MqttCondition.SinglePhase,
            c => c.Inverter.InverterVoltage, enabled: false),
        Sensor("grid_current", "Grid current", "A", "current", Measurement, MqttCondition.SinglePhase,
            c => c.Inverter.Grid.CurrentAmps(), enabled: false),
        Sensor("grid_frequency", "Grid frequency", "Hz", "frequency", Measurement, MqttCondition.Always,
            c => c.Inverter.Grid.FrequencyHertz(), enabled: false),
        PhaseCurrent("grid_current_l1", "Grid current L1", c => c.Inverter.Grid.PhaseR),
        PhaseCurrent("grid_current_l2", "Grid current L2", c => c.Inverter.Grid.PhaseS),
        PhaseCurrent("grid_current_l3", "Grid current L3", c => c.Inverter.Grid.PhaseT),
        PhasePower("grid_power_l1", "Grid power L1", c => c.Inverter.Grid.PhaseR),
        PhasePower("grid_power_l2", "Grid power L2", c => c.Inverter.Grid.PhaseS),
        PhasePower("grid_power_l3", "Grid power L3", c => c.Inverter.Grid.PhaseT),
        // The four EPS values are null while the inverter reports no backup output.
        Sensor("eps_voltage", "EPS voltage", "V", "voltage", Measurement, MqttCondition.Always,
            c => Eps(c, e => e.VoltageVolts()), enabled: false),
        Sensor("eps_current", "EPS current", "A", "current", Measurement, MqttCondition.Always,
            c => Eps(c, e => e.CurrentAmps()), enabled: false),
        Sensor("eps_power", "EPS power", "VA", "apparent_power", Measurement, MqttCondition.Always,
            c => Eps(c, e => e.Power), enabled: false),
        Sensor("eps_frequency", "EPS frequency", "Hz", "frequency", Measurement, MqttCondition.Always,
            c => Eps(c, e => e.FrequencyHertz()), enabled: false),
        Sensor("inverter_temperature", "Inverter temperature", "°C", "temperature", Measurement, MqttCondition.Always,
            c => c.Inverter.InverterTemperature, enabled: false, diagnostic: true),
        Sensor("radiator_temperature", "Radiator temperature", "°C", "temperature", Measurement, MqttCondition.Always,
            c => c.Inverter.RadiatorTemperature, enabled: false, diagnostic: true),
        EnumSensor("lock_state", "Lock state", MqttEnumerations.LockState, c => c.Inverter.LockStateCode,
            enabled: false, diagnostic: true),
        new MqttEntity("has_fault", MqttPlatform.BinarySensor, "Fault", MqttCondition.Always, c => c.Inverter.Faults.HasFault)
        {
            DeviceClass = "problem",
            EnabledByDefault = false,
            Diagnostic = true
        },
        Code("inverter_fault_code", "Inverter fault code", MqttCondition.Always, c => c.Inverter.Faults.InverterFault),
        Code("charger_fault_code", "Charger fault code", MqttCondition.Always, c => c.Inverter.Faults.ChargerFault),
        Code("manager_fault_code", "Manager fault code", MqttCondition.Always, c => c.Inverter.Faults.ManagerFault),
        Code("bms_warning_code", "BMS warning code", MqttCondition.Battery, c => c.Inverter.Faults.BmsWarning),
        // The raw register values behind the enumerations above.
        Code("inverter_status_code", "Inverter status code", MqttCondition.Always, c => c.Inverter.StatusCode),
        Code("lock_state_code", "Lock state code", MqttCondition.Always, c => c.Inverter.LockStateCode),
        Code("use_mode_code", "Use mode code", MqttCondition.Always, c => c.Inverter.UseModeCode),
        Code("power_control_mode_code", "Power control mode code", MqttCondition.Always, c => (int)c.Inverter.PowerControlMode),
    ];

    private static readonly Dictionary<string, MqttEntity> ByKey = Entities.ToDictionary(e => e.Key, StringComparer.Ordinal);

    /// <summary>The entities this installation has, in catalogue order.</summary>
    public static IEnumerable<MqttEntity> For(MqttCapabilities capabilities)
        => Entities.Where(e => capabilities.Has(e.Condition));

    public static MqttEntity? Find(string key) => ByKey.GetValueOrDefault(key);

    private static MqttEntity Sensor(
        string key, string name, string unit, string deviceClass, string stateClass, MqttCondition condition,
        Func<MqttStateContext, object?> value, bool enabled = true, bool diagnostic = false)
        => new(key, MqttPlatform.Sensor, name, condition, value)
        {
            Unit = unit,
            DeviceClass = deviceClass,
            StateClass = stateClass,
            EnabledByDefault = enabled,
            Diagnostic = diagnostic
        };

    /// <summary>Whole watts.</summary>
    private static MqttEntity Power(string key, string name, MqttCondition condition, Func<MqttStateContext, object?> value)
        => Sensor(key, name, "W", "power", Measurement, condition, value);

    /// <summary>kWh, at most 3 decimals. "Today" counters fall back to 0 at midnight, which total_increasing allows.</summary>
    private static MqttEntity Energy(string key, string name, MqttCondition condition, Func<MqttStateContext, double> value)
        => Sensor(key, name, "kWh", "energy", TotalIncreasing, condition, c => Math.Round(value(c), 3));

    private static MqttEntity PhaseCurrent(string key, string name, Func<MqttStateContext, GridPhase?> phase)
        => Sensor(key, name, "A", "current", Measurement, MqttCondition.ThreePhase,
            c => phase(c) is { } p ? p.CurrentAmps() : null, enabled: false);

    private static MqttEntity PhasePower(string key, string name, Func<MqttStateContext, GridPhase?> phase)
        => Sensor(key, name, "W", "power", Measurement, MqttCondition.ThreePhase,
            c => phase(c) is { } p ? p.Power : null, enabled: false);

    /// <summary>An enumeration as text; a register value without a text gives null.</summary>
    private static MqttEntity EnumSensor(
        string key, string name, MqttEnumeration enumeration, Func<MqttStateContext, int> code,
        bool enabled = true, bool diagnostic = false)
        => new(key, MqttPlatform.Sensor, name, MqttCondition.Always, c => enumeration.TextOf(code(c)))
        {
            DeviceClass = "enum",
            Enumeration = enumeration,
            EnabledByDefault = enabled,
            Diagnostic = diagnostic
        };

    /// <summary>A raw integer from the inverter: diagnostic, disabled by default, no unit.</summary>
    private static MqttEntity Code(string key, string name, MqttCondition condition, Func<MqttStateContext, object?> value)
        => new(key, MqttPlatform.Sensor, name, condition, value)
        {
            EnabledByDefault = false,
            Diagnostic = true
        };

    private static object? Eps(MqttStateContext context, Func<EpsState, object> value)
        => context.Inverter.Eps.HasOutput() ? value(context.Inverter.Eps) : null;
}
