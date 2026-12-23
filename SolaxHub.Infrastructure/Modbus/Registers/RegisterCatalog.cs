using static SolaxHub.Infrastructure.Modbus.Registers.RegisterEncoding;

namespace SolaxHub.Infrastructure.Modbus.Registers;

/// <summary>
/// Every value of the Gen4 hybrid register map that has no property of its own on the aggregate.
/// The poll reads them all, in the same blocks as the rest; MQTT offers each one the inverter
/// delivers as a read-only sensor.
/// <para>
/// PUBLIC INTERFACE: the keys are MQTT keys, the texts of an enumeration are what the state holds.
/// Adding is fine, renaming or removing needs a major version.
/// </para>
/// <para>
/// Sources: the register map of the homeassistant-solax-modbus project (Apache-2.0), checked
/// against an X1-Hybrid-G4 3.0 with Modbus protocol version 7 (2026-12-23). What that inverter
/// answered decides three things here. "From protocol 100": the register reads 0 there where 0
/// cannot be right, or the address holds something else, so it is only read from the protocol
/// version on that the public map ties its newer registers to. "Three-phase": taken from the map,
/// not seen on a real inverter by this project. Everything else answered plausibly.
/// </para>
/// </summary>
internal static class RegisterCatalog
{
    private const RegisterKind Input = RegisterKind.Input;

    private static readonly Dictionary<int, string> Connection = new() { [0] = "disconnected", [1] = "connected" };
    private static readonly Dictionary<int, string> MeterCommunication = new() { [0] = "communication_error", [1] = "normal" };

    /// <summary>Measurements and states: input registers.</summary>
    private static readonly RegisterValue[] Measurements =
    [
        // ---- Energy -------------------------------------------------------------------------
        // What the inverter delivered on its AC side; solar_energy_* is what the panels produced.
        In("yield_energy_today", "Yield today", 0x50, U16, Quantity.Energy, 0.1),
        In("yield_energy_total", "Yield total", 0x52, U32, Quantity.Energy, 0.1),
        In("feed_in_energy_today", "Feed-in energy today", 0x98, U32, Quantity.Energy, 0.01),
        In("consume_energy_today", "Grid consumption energy today", 0x9A, U32, Quantity.Energy, 0.01),
        In("eps_yield_energy_today", "EPS yield today", 0x90, U16, Quantity.Energy, 0.1),
        In("eps_yield_energy_total", "EPS yield total", 0x8E, U32, Quantity.Energy, 0.1),
        // "Echarge" in Solax's own documents: energy the inverter charged with.
        In("echarge_energy_today", "E-charge today", 0x91, U16, Quantity.Energy, 0.1).ForBattery(),
        In("echarge_energy_total", "E-charge total", 0x92, U32, Quantity.Energy, 0.1).ForBattery(),

        // ---- Battery ------------------------------------------------------------------------
        In("battery_remaining_energy", "Battery remaining energy", 0x118, U32, Quantity.StoredEnergy).ForBattery().Until(99),
        In("battery_chargeable_energy", "Battery chargeable energy", 0x116, U32, Quantity.StoredEnergy).ForBattery(),
        In("battery_state_of_health", "Battery state of health", 0xBF, U16, Quantity.Percent).ForBattery().From(100),
        In("battery_capacity_bms", "Battery capacity (BMS)", 0x26, U32, Quantity.StoredEnergy).ForBattery().From(100).AsDiagnostic(),
        In("battery_installed_capacity", "Battery installed capacity", 0x3A, U32, Quantity.StoredEnergy).ForBattery().From(100).AsDiagnostic(),
        In("bms_charge_max_current", "BMS charge current limit", 0x24, U16, Quantity.Current, 0.1).ForBattery().AsDiagnostic(),
        In("bms_discharge_max_current", "BMS discharge current limit", 0x25, U16, Quantity.Current, 0.1).ForBattery().AsDiagnostic(),
        In("battery_max_charge_power", "Battery charge power limit", 0xA2, U32, Quantity.Power).ForBattery().From(100).AsDiagnostic(),
        In("battery_max_discharge_power", "Battery discharge power limit", 0xA4, U32, Quantity.Power).ForBattery().From(100).AsDiagnostic(),
        In("battery_cell_temperature_high", "Battery cell temperature high", 0xBA, S16, Quantity.Temperature, 0.1).ForBattery().AsDiagnostic(),
        In("battery_cell_temperature_low", "Battery cell temperature low", 0xBB, S16, Quantity.Temperature, 0.1).ForBattery().AsDiagnostic(),
        In("battery_cell_voltage_high", "Battery cell voltage high", 0xBC, U16, Quantity.Voltage, 0.001).ForBattery().AsDiagnostic(),
        In("battery_cell_voltage_low", "Battery cell voltage low", 0xBD, U16, Quantity.Voltage, 0.001).ForBattery().AsDiagnostic(),
        In("bms_connect_state", "BMS connection", 0x17).Named(Connection).ForBattery().AsDiagnostic(),
        In("bdc_status", "Battery converter status", 0x19)
            .Named(new() { [0] = "discharge", [1] = "charge", [2] = "stop" }).ForBattery().AsDiagnostic(),

        // ---- Grid, meters -------------------------------------------------------------------
        In("grid_status", "Grid status", 0x1A).Named(new() { [0] = "on_grid", [1] = "off_grid" }),
        // Measured at the grid connection; grid_voltage, grid_current and grid_frequency are the inverter's AC side.
        In("grid_meter_voltage", "Grid voltage at the meter", 0xC9, U16, Quantity.Voltage, 0.1).From(100),
        In("grid_meter_current", "Grid current at the meter", 0xCD, S16, Quantity.Current, 0.1).From(100),
        In("grid_meter_frequency", "Grid frequency at the meter", 0xC8, U16, Quantity.Frequency, 0.01).From(100),
        In("grid_reactive_power", "Grid reactive power", 0xC0, S16, Quantity.ReactivePower).Until(99),
        In("grid_reactive_power", "Grid reactive power", 0xD2, S32, Quantity.ReactivePower).From(100),
        In("grid_power_factor", "Grid power factor", 0xC4, S16, Quantity.PowerFactor).From(100),
        In("meter_1_communication_state", "Meter 1 communication", 0xB8).Named(MeterCommunication).AsDiagnostic(),
        In("meter_2_communication_state", "Meter 2 communication", 0xB9).Named(MeterCommunication).AsDiagnostic(),
        // Same sign as feed_in_power: positive = export.
        In("meter_2_power", "Meter 2 power", 0xA8, S32, Quantity.Power),
        In("meter_2_export_energy_today", "Meter 2 export energy today", 0xAE, U32, Quantity.Energy, 0.01),
        In("meter_2_import_energy_today", "Meter 2 import energy today", 0xB0, U32, Quantity.Energy, 0.01),
        In("meter_2_export_energy_total", "Meter 2 export energy total", 0xAA, U32, Quantity.Energy, 0.01),
        In("meter_2_import_energy_total", "Meter 2 import energy total", 0xAC, U32, Quantity.Energy, 0.01),

        // ---- Inverter -----------------------------------------------------------------------
        In("pv_power_raw", "PV power (raw)", 0x32, U32, Quantity.Power).From(100).AsDiagnostic(),
        In("on_grid_power", "On-grid power", 0x34, S32, Quantity.Power).From(100).AsDiagnostic(),
        In("off_grid_power", "Off-grid power", 0x36, S32, Quantity.Power).From(100).AsDiagnostic(),
        In("mppt_count", "MPPT count", 0x1B).From(100).AsDiagnostic(),
        In("bus_voltage", "DC bus voltage", 0x66, U16, Quantity.Voltage, 0.1).AsDiagnostic(),
        In("dc_fault_value", "DC fault value", 0x67, U16, Quantity.Voltage, 0.1).AsDiagnostic(),
        In("overload_fault_value", "Overload fault value", 0x68).AsDiagnostic(),
        In("battery_voltage_fault_value", "Battery voltage fault value", 0x69, U16, Quantity.Voltage, 0.1).AsDiagnostic(),
        In("grid_mode_runtime", "Grid mode runtime", 0x88, S32, Quantity.Hours, 0.1).AsDiagnostic(),
        In("eps_mode_runtime", "EPS mode runtime", 0x8A, S32, Quantity.Hours, 0.1).AsDiagnostic(),
        In("time_count_down", "Time count down", 0x13).AsDiagnostic(),
        In("ev_charger_communication_state", "EV charger communication", 0xA0).Named(Connection).From(100).AsDiagnostic(),
        In("adapt_box_communication_state", "Adapter box communication", 0xA1).Named(Connection).From(100).AsDiagnostic(),

        // ---- Remote control, as the inverter reports it --------------------------------------
        In("power_control_target_finished", "Power control target finished", 0x101)
            .Named(new() { [0] = "unfinished", [1] = "finished" }).AsDiagnostic(),
        // power_control_power_target is what the hub was told; this is what the inverter holds.
        In("power_control_active_power_target", "Power control active power target", 0x102, S32, Quantity.Power).AsDiagnostic(),
        In("power_control_reactive_power_target", "Power control reactive power target", 0x104, S32, Quantity.ReactivePower).AsDiagnostic(),
        In("power_control_active_power", "Power control active power", 0x106, S32, Quantity.Power).AsDiagnostic(),
        In("power_control_reactive_power", "Power control reactive power", 0x108, S32, Quantity.ReactivePower).AsDiagnostic(),
        In("power_control_active_power_upper", "Power control active power upper limit", 0x10A, S32, Quantity.Power).AsDiagnostic(),
        In("power_control_active_power_lower", "Power control active power lower limit", 0x10C, S32, Quantity.Power).AsDiagnostic(),
        In("power_control_reactive_power_upper", "Power control reactive power upper limit", 0x10E, S32, Quantity.ReactivePower).AsDiagnostic(),
        In("power_control_reactive_power_lower", "Power control reactive power lower limit", 0x110, S32, Quantity.ReactivePower).AsDiagnostic(),
        In("power_control_charge_discharge_power", "Power control charge/discharge power", 0x114, S32, Quantity.Power).AsDiagnostic(),

        // ---- Three-phase (X3) only: from the public map, untested -----------------------------
        .. PerPhase("grid_voltage_l{0}", "Grid voltage L{0}", [0x6A, 0x6E, 0x72], U16, Quantity.Voltage, 0.1),
        .. PerPhase("grid_frequency_l{0}", "Grid frequency L{0}", [0x6D, 0x71, 0x75], U16, Quantity.Frequency, 0.01),
        .. PerPhase("eps_voltage_l{0}", "EPS voltage L{0}", [0x76, 0x7A, 0x7E], U16, Quantity.Voltage, 0.1),
        .. PerPhase("eps_current_l{0}", "EPS current L{0}", [0x77, 0x7B, 0x7F], U16, Quantity.Current, 0.1),
        .. PerPhase("eps_active_power_l{0}", "EPS active power L{0}", [0x78, 0x7C, 0x80], S16, Quantity.Power),
        .. PerPhase("eps_power_l{0}", "EPS power L{0}", [0x79, 0x7D, 0x81], U16, Quantity.ApparentPower),
        .. PerPhase("feed_in_power_l{0}", "Feed-in power L{0}", [0x82, 0x84, 0x86], S32, Quantity.Power),
        .. PerPhase("meter_2_power_l{0}", "Meter 2 power L{0}", [0xB2, 0xB4, 0xB6], S32, Quantity.Power),
        .. PerPhase("grid_reactive_power_l{0}", "Grid reactive power L{0}", [0xC1, 0xC2, 0xC3], S16, Quantity.ReactivePower)
            .Select(v => v.Until(99)),
        .. PerPhase("grid_reactive_power_l{0}", "Grid reactive power L{0}", [0xDE, 0xE0, 0xD4], S32, Quantity.ReactivePower)
            .Select(v => v.From(100)),
        .. PerPhase("grid_power_factor_l{0}", "Grid power factor L{0}", [0xC5, 0xC6, 0xC7], S16, Quantity.PowerFactor)
            .Select(v => v.From(100)),
        .. PerPhase("grid_meter_voltage_l{0}", "Grid voltage at the meter L{0}", [0xCA, 0xCB, 0xCC], U16, Quantity.Voltage, 0.1)
            .Select(v => v.From(100)),
        .. PerPhase("grid_meter_current_l{0}", "Grid current at the meter L{0}", [0xCE, 0xCF, 0xD0], S16, Quantity.Current, 0.1)
            .Select(v => v.From(100)),
    ];

    /// <summary>All values, in the order MQTT lists them. One key may have a variant per protocol version.</summary>
    public static IReadOnlyList<RegisterValue> Values { get; } = [.. Measurements];

    /// <summary>The values an inverter of this kind has, one per key.</summary>
    public static IEnumerable<RegisterValue> For(bool threePhase, ushort protocolVersion)
        => Values.Where(v => v.AppliesTo(threePhase, protocolVersion));

    private static RegisterValue In(
        string key, string name, ushort address, RegisterEncoding encoding = U16,
        Quantity quantity = Quantity.None, double scale = 1)
        => new(key, name, Input, address, encoding) { Quantity = quantity, Scale = scale };

    private static IEnumerable<RegisterValue> PerPhase(
        string key, string name, ushort[] addresses, RegisterEncoding encoding, Quantity quantity, double scale = 1)
        => addresses.Select((address, index) =>
            In(string.Format(key, index + 1), string.Format(name, index + 1), address, encoding, quantity, scale)
                with { Phases = PhaseScope.ThreePhase });
}

/// <summary>Short forms for the table above.</summary>
internal static class RegisterValueExtensions
{
    public static RegisterValue Named(this RegisterValue value, Dictionary<int, string> texts) => value with { Texts = texts };

    public static RegisterValue ForBattery(this RegisterValue value) => value with { Battery = true };

    public static RegisterValue AsDiagnostic(this RegisterValue value) => value with { Diagnostic = true };

    /// <summary>Exists from this Modbus protocol version on.</summary>
    public static RegisterValue From(this RegisterValue value, ushort protocolVersion) => value with { MinProtocol = protocolVersion };

    /// <summary>Exists up to and including this Modbus protocol version.</summary>
    public static RegisterValue Until(this RegisterValue value, ushort protocolVersion) => value with { MaxProtocol = protocolVersion };
}
