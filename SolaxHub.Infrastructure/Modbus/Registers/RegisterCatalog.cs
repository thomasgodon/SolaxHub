using static SolaxHub.Infrastructure.Modbus.Registers.RegisterEncoding;

namespace SolaxHub.Infrastructure.Modbus.Registers;

/// <summary>
/// Every value of the Gen4 hybrid register map that has no property of its own on the aggregate.
/// The poll reads them all, in the same blocks as the rest; MQTT offers each one the inverter
/// delivers as a read-only sensor. Not in it, on purpose: the registration codes (holding 0xAA and
/// 0xAF), which pair the inverter with a cloud account.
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
    private const RegisterKind Holding = RegisterKind.Holding;

    private static readonly Dictionary<int, string> Connection = new() { [0] = "disconnected", [1] = "connected" };
    private static readonly Dictionary<int, string> MeterCommunication = new() { [0] = "communication_error", [1] = "normal" };
    private static readonly Dictionary<int, string> OnOff = new() { [0] = "disabled", [1] = "enabled" };
    private static readonly Dictionary<int, string> ShadowFix = new() { [0] = "off", [1] = "low", [2] = "middle", [3] = "high" };
    private static readonly Dictionary<int, string> Direction = new() { [0] = "positive", [1] = "negative" };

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

    /// <summary>
    /// Settings and identity: holding registers, read back only. Changing a setting stays with the
    /// Solax app; a text is given where the map names the values, the number otherwise.
    /// <para>
    /// On the inverter with protocol version 7 the holding registers from 0x122 on hold something
    /// else than the map says (from 0x138 on they mirror the input registers), so everything from
    /// there is read from protocol 100 on only.
    /// </para>
    /// </summary>
    private static readonly RegisterValue[] Settings =
    [
        // ---- Identity -----------------------------------------------------------------------
        Set("manufacturer", "Manufacturer", 0x07, Text) with { TextRegisters = 7 },
        Set("model_number", "Model number", 0x0E, Text) with { TextRegisters = 7 },
        Set("rated_power", "Rated power", 0xBA, U16, Quantity.Power),
        Set("machine_type", "Machine type", 0x105).Named(new() { [1] = "x1", [3] = "x3" }),
        Set("machine_style", "Machine style", 0x107).Named(new() { [0] = "hybrid", [1] = "fit" }),
        Set("inverter_id", "Inverter id", 0x15),
        Set("modbus_protocol_version", "Modbus protocol version", 0x82),
        Set("firmware_dsp", "DSP firmware version", 0x7B).From(100),
        Set("firmware_arm", "ARM firmware version", 0x7C).From(100),
        Set("firmware_dsp_major", "DSP firmware major version", 0x7F),
        Set("firmware_dsp_minor", "DSP firmware minor version", 0x7D),
        Set("firmware_arm_major", "ARM firmware major version", 0x80),
        Set("firmware_arm_minor", "ARM firmware minor version", 0x83),
        Set("dsp_hardware_version", "DSP hardware version", 0x7E),
        Set("bootloader_version", "Bootloader version", 0x84),
        Set("inverter_clock", "Inverter clock", 0x85, Clock),
        Set("language", "Language", 0xBB).Named(new()
        {
            [0] = "english", [1] = "deutsch", [2] = "francais", [3] = "polskie",
            [4] = "espanol", [5] = "portugues", [6] = "italiano", [7] = "ukrainian"
        }),

        // ---- Working modes ------------------------------------------------------------------
        Set("manual_mode", "Manual mode", 0x8C)
            .Named(new() { [0] = "stop_charge_and_discharge", [1] = "force_charge", [2] = "force_discharge" }),
        Set("self_use_discharge_min_soc", "Self use minimum SOC", 0x93, HighByte, Quantity.Percent).ForBattery(),
        Set("self_use_night_charge", "Self use charge from grid", 0x93, LowByte).Named(OnOff).ForBattery(),
        Set("self_use_night_charge_upper_soc", "Self use charge from grid up to SOC", 0x94, U16, Quantity.Percent).ForBattery(),
        Set("self_use_backup", "Self use backup", 0x11E).ForBattery(),
        Set("self_use_backup_soc", "Self use backup SOC", 0x11F, U16, Quantity.Percent).ForBattery(),
        Set("feed_in_discharge_min_soc", "Feed-in priority minimum SOC", 0x95, LowByte, Quantity.Percent).ForBattery(),
        Set("feed_in_night_charge_upper_soc", "Feed-in priority charge from grid up to SOC", 0x95, HighByte, Quantity.Percent).ForBattery(),
        Set("backup_discharge_min_soc", "Backup minimum SOC", 0x96, LowByte, Quantity.Percent).ForBattery(),
        Set("backup_night_charge_upper_soc", "Backup charge from grid up to SOC", 0x96, HighByte, Quantity.Percent).ForBattery(),
        Set("charge_start_1", "Forced charge start 1", 0x97, Time).ForBattery(),
        Set("charge_end_1", "Forced charge end 1", 0x98, Time).ForBattery(),
        Set("discharge_start_1", "Allowed discharge start 1", 0x99, Time).ForBattery(),
        Set("discharge_end_1", "Allowed discharge end 1", 0x9A, Time).ForBattery(),
        Set("charge_discharge_period_2", "Charge and discharge period 2", 0x9B).Named(OnOff).ForBattery(),
        Set("charge_start_2", "Forced charge start 2", 0x9C, Time).ForBattery(),
        Set("charge_end_2", "Forced charge end 2", 0x9D, Time).ForBattery(),
        Set("discharge_start_2", "Allowed discharge start 2", 0x9E, Time).ForBattery(),
        Set("discharge_end_2", "Allowed discharge end 2", 0x9F, Time).ForBattery(),

        // ---- Battery ------------------------------------------------------------------------
        Set("battery_type", "Battery type", 0x8D).Named(new() { [0] = "lead_acid", [1] = "lithium" }).ForBattery(),
        Set("battery_charge_max_current", "Battery charge current limit", 0x90, U16, Quantity.Current, 0.1).ForBattery(),
        Set("battery_discharge_max_current", "Battery discharge current limit", 0x91, U16, Quantity.Current, 0.1).ForBattery(),
        Set("battery_charge_upper_soc", "Battery charge upper SOC", 0x10E, U16, Quantity.Percent).ForBattery(),
        Set("battery_charge_float_voltage", "Battery charge float voltage", 0x8E, U16, Quantity.Voltage, 0.1).ForBattery(),
        Set("battery_discharge_cut_off_voltage", "Battery discharge cut-off voltage", 0x8F, U16, Quantity.Voltage, 0.1).ForBattery(),
        Set("discharge_cut_off_voltage_grid_mode", "Battery discharge cut-off voltage on grid", 0x113, U16, Quantity.Voltage, 0.1).ForBattery(),
        Set("discharge_cut_off_point_different", "Different discharge cut-off points", 0x111).ForBattery(),
        Set("extend_bms_setting", "Extended BMS setting", 0xA2).ForBattery(),
        Set("battery_heating", "Battery heating", 0xA3).ForBattery(),
        Set("battery_heating_start_1", "Battery heating start 1", 0xA4, Time).ForBattery(),
        Set("battery_heating_end_1", "Battery heating end 1", 0xA5, Time).ForBattery(),
        Set("battery_heating_start_2", "Battery heating start 2", 0xA6, Time).ForBattery(),
        Set("battery_heating_end_2", "Battery heating end 2", 0xA7, Time).ForBattery(),
        Set("battery_to_ev_charger", "Battery to EV charger", 0x10F).ForBattery(),

        // ---- Grid, meter, export ------------------------------------------------------------
        Set("safety_code", "Safety code", 0x1D),
        Set("export_control_factory_limit", "Export control factory limit", 0xB5, U16, Quantity.Power),
        Set("export_control_user_limit", "Export control user limit", 0xB6, U16, Quantity.Power) with { ThreePhaseScale = 10 },
        Set("main_breaker_current_limit", "Main breaker current limit", 0xD7, U16, Quantity.Current),
        Set("grid_power_bias", "Grid power bias", 0xB2).Named(new() { [0] = "disabled", [1] = "grid", [2] = "inverter" }),
        Set("bias_power", "Bias power", 0x5D, U16, Quantity.Power).From(100),
        Set("meter_function", "Meter function", 0x108).Named(OnOff),
        Set("ct_meter_setting", "Meter or CT", 0x115).Named(new() { [0] = "meter", [1] = "ct" }),
        Set("ct_type", "CT type", 0x103).Named(new() { [0] = "100a", [1] = "200a" }),
        Set("fast_ct_check", "Fast CT check", 0xB3),
        Set("meter_1_id", "Meter 1 id", 0x109),
        Set("meter_2_id", "Meter 2 id", 0x10A),
        Set("meter_1_direction", "Meter 1 direction", 0x10B).Named(Direction),
        Set("meter_2_direction", "Meter 2 direction", 0x10C).Named(Direction),
        Set("drm_function", "DRM function", 0x102).Named(OnOff),
        Set("fvrt_function", "FVRT function", 0x116).Named(OnOff),
        // Whole volts on the inverter this was checked on (276 and 115).
        Set("fvrt_voltage_upper", "FVRT upper voltage", 0x117, U16, Quantity.Voltage),
        Set("fvrt_voltage_lower", "FVRT lower voltage", 0x118, U16, Quantity.Voltage),
        Set("micro_grid", "Micro grid", 0x11D).Named(OnOff),
        Set("phase_power_balance", "Phase power balance", 0x106) with { Phases = PhaseScope.ThreePhase },

        // ---- PV -----------------------------------------------------------------------------
        Set("max_pv_output_power", "Maximum PV output power", 0x5A, U16, Quantity.Power).From(100),
        Set("mppt_setting", "MPPT setting", 0xBC).Until(99),
        Set("pv_connection_mode", "PV connection mode", 0x11B),
        Set("shadow_fix_pv1", "Shadow fix PV 1", 0x104).Named(ShadowFix),
        Set("shadow_fix_pv2", "Shadow fix PV 2", 0x114).Named(ShadowFix),

        // ---- EPS (backup) -------------------------------------------------------------------
        Set("eps_min_soc", "EPS minimum SOC", 0xB8, U16, Quantity.Percent),
        Set("eps_restart_soc", "EPS restart SOC", 0xA0, U16, Quantity.Percent),
        Set("eps_frequency_setting", "EPS frequency setting", 0xB9).Named(new() { [0] = "50_hz", [1] = "60_hz" }),
        Set("eps_mute", "EPS mute", 0xB7),

        // ---- Other --------------------------------------------------------------------------
        Set("matebox", "Matebox", 0x1E).Named(OnOff),
        Set("hot_standby", "Hot standby", 0xA1),
        Set("vpp_exit_idle", "VPP exit idle", 0xB4),
        Set("shut_down", "Shut down", 0x11C).Named(OnOff),
        Set("lease_mode", "Lease mode", 0x120),
        Set("device_lock", "Device lock", 0x121),

        // ---- From protocol 100 on: from the public map, untested ------------------------------
        .. new[]
        {
            Set("manual_mode_control", "Manual mode control", 0x122),
            // Load management through the dry contact.
            Set("feed_in_on_power", "Load management feed-in on power", 0x123),
            Set("switch_on_soc", "Load management switch on SOC", 0x124, U16, Quantity.Percent),
            Set("consume_off_power", "Load management consume off power", 0x125),
            Set("switch_off_soc", "Load management switch off SOC", 0x126, U16, Quantity.Percent),
            Set("minimum_per_on_signal", "Load management minimum per on signal", 0x127),
            Set("maximum_per_day_on", "Load management maximum per day on", 0x128),
            Set("schedule", "Load management schedule", 0x129),
            Set("work_start_time_1", "Load management work start 1", 0x12A, Time),
            Set("work_end_time_1", "Load management work end 1", 0x12B, Time),
            Set("work_start_time_2", "Load management work start 2", 0x12C, Time),
            Set("work_end_time_2", "Load management work end 2", 0x12D, Time),
            Set("work_mode", "Load management work mode", 0x12E)
                .Named(new() { [0] = "disabled", [1] = "manual", [2] = "smart_save" }),
            Set("dry_contact_mode", "Dry contact mode", 0x12F)
                .Named(new() { [0] = "load_management", [1] = "generator_control" }),
            Set("parallel_setting", "Parallel setting", 0x130).Named(new() { [0] = "free", [1] = "master", [2] = "slave" }),
            Set("generator_control", "Generator control", 0x131)
                .Named(new() { [0] = "disabled", [1] = "ats_control", [2] = "dry_contact" }),
            Set("generator_max_charge", "Generator maximum charge", 0x132, U16, Quantity.None, 0.01),
            Set("generator_start_method", "Generator start method", 0x140)
                .Named(new() { [0] = "reference_soc", [1] = "immediately" }),
            Set("generator_switch_on_soc", "Generator switch on SOC", 0x141, U16, Quantity.Percent),
            Set("generator_switch_off_soc", "Generator switch off SOC", 0x142, U16, Quantity.Percent),
            Set("generator_max_run_time", "Generator maximum run time", 0x143, U16, Quantity.Minutes),
            Set("generator_min_rest_time", "Generator minimum rest time", 0x145, U16, Quantity.Minutes),
            Set("generator_start_time_1", "Generator start 1", 0x146, Time),
            Set("generator_stop_time_1", "Generator stop 1", 0x147, Time),
            Set("generator_min_power", "Generator minimum power", 0x148),
            Set("generator_charge_start_1", "Generator charge start 1", 0x162, Time),
            Set("generator_charge_stop_1", "Generator charge stop 1", 0x163, Time),
            Set("generator_discharge_start_1", "Generator discharge start 1", 0x164, Time),
            Set("generator_discharge_stop_1", "Generator discharge stop 1", 0x165, Time),
            Set("generator_time_2", "Generator period 2", 0x166),
            Set("generator_charge_start_2", "Generator charge start 2", 0x167, Time),
            Set("generator_charge_stop_2", "Generator charge stop 2", 0x168, Time),
            Set("generator_discharge_start_2", "Generator discharge start 2", 0x169, Time),
            Set("generator_discharge_stop_2", "Generator discharge stop 2", 0x16A, Time),
            Set("generator_charge", "Generator charge", 0x16B),
            Set("generator_charge_soc", "Generator charge SOC", 0x16C, U16, Quantity.Percent),
            Set("peak_shaving_discharge_start_1", "Peak shaving discharge start 1", 0x14F, Time),
            Set("peak_shaving_discharge_stop_1", "Peak shaving discharge stop 1", 0x150, Time),
            Set("peak_shaving_discharge_start_2", "Peak shaving discharge start 2", 0x151, Time),
            Set("peak_shaving_discharge_stop_2", "Peak shaving discharge stop 2", 0x152, Time),
            Set("peak_shaving_discharge_limit_1", "Peak shaving discharge limit 1", 0x153, U16, Quantity.Power) with { ThreePhaseScale = 0.1 },
            Set("peak_shaving_discharge_limit_2", "Peak shaving discharge limit 2", 0x154, U16, Quantity.Power) with { ThreePhaseScale = 0.1 },
            Set("peak_shaving_charge_from_grid", "Peak shaving charge from grid", 0x155),
            Set("peak_shaving_charge_limit", "Peak shaving charge limit", 0x156, U16, Quantity.Power),
            Set("peak_shaving_max_soc", "Peak shaving maximum SOC", 0x157, U16, Quantity.Percent),
            Set("peak_shaving_reserved_soc", "Peak shaving reserved SOC", 0x158, U16, Quantity.Percent),
            Set("ev_charger_address", "EV charger address", 0x15C),
            Set("adapt_box_g2_address", "Adapter box G2 address", 0x15E),
            Set("ct_cycle_detection", "CT cycle detection", 0x160),
            Set("eps_mode_without_battery", "EPS mode without battery", 0x161),
            // What the last remote control command of the newer kind (mode 8) left in the inverter.
            Set("power_control_readback_mode", "Power control read-back mode", 0x1A0),
            Set("power_control_pv_power_limit", "Power control PV power limit", 0x1A2, U32, Quantity.Power),
            Set("power_control_battery_power_target", "Power control battery power target", 0x1A4, S32, Quantity.Power),
            Set("power_control_timeout", "Power control timeout", 0x1A6, U16, Quantity.Seconds),
            Set("power_control_next_motion", "Power control next motion", 0x1A7),
        }.Select(v => v.From(100)),
    ];

    /// <summary>All values, in the order MQTT lists them. One key may have a variant per protocol version.</summary>
    public static IReadOnlyList<RegisterValue> Values { get; } = [.. Measurements, .. Settings];

    /// <summary>The values an inverter of this kind has, one per key.</summary>
    public static IEnumerable<RegisterValue> For(bool threePhase, ushort protocolVersion)
        => Values.Where(v => v.AppliesTo(threePhase, protocolVersion));

    private static RegisterValue In(
        string key, string name, ushort address, RegisterEncoding encoding = U16,
        Quantity quantity = Quantity.None, double scale = 1)
        => new(key, name, Input, address, encoding) { Quantity = quantity, Scale = scale };

    /// <summary>A setting or an identity value: a holding register, shown read-only.</summary>
    private static RegisterValue Set(
        string key, string name, ushort address, RegisterEncoding encoding = U16,
        Quantity quantity = Quantity.None, double scale = 1)
        => new(key, name, Holding, address, encoding) { Quantity = quantity, Scale = scale, Setting = true };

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
