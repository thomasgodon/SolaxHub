using SolaxHub.Domain.Inverter;

namespace SolaxHub.Application.Inverter;

/// <summary>
/// The domain records keep raw register units (0.1 V, 0.1 A, 0.01 Hz, whole °C). These are the one
/// place where they are scaled to display units, shared by every output that shows them (the
/// dashboard, MQTT).
/// </summary>
public static class InverterUnitExtensions
{
    public static double Voltage1Volts(this SolarState solar) => Tenths(solar.Voltage1);
    public static double Current1Amps(this SolarState solar) => Tenths(solar.Current1);
    public static double Voltage2Volts(this SolarState solar) => Tenths(solar.Voltage2);
    public static double Current2Amps(this SolarState solar) => Tenths(solar.Current2);

    /// <summary>Both PV strings together, watts.</summary>
    public static int TotalPower(this SolarState solar) => solar.Power1 + solar.Power2;

    public static double VoltageVolts(this BatteryState battery) => Tenths(battery.Voltage);
    public static double CurrentAmps(this BatteryState battery) => Tenths(battery.Current);
    /// <summary>The battery temperature register counts whole degrees.</summary>
    public static double TemperatureCelsius(this BatteryState battery) => battery.Temperature;

    public static double FrequencyHertz(this GridState grid) => Hundredths(grid.Frequency);
    public static double CurrentAmps(this GridState grid) => Tenths(grid.Current);
    public static double CurrentAmps(this GridPhase phase) => Tenths(phase.Current);

    /// <summary>False when the inverter reports no backup output at all (voltage, current and power all 0).</summary>
    public static bool HasOutput(this EpsState eps) => eps.Voltage != 0 || eps.Power != 0 || eps.Current != 0;

    public static double VoltageVolts(this EpsState eps) => Tenths(eps.Voltage);
    public static double CurrentAmps(this EpsState eps) => Tenths(eps.Current);
    public static double FrequencyHertz(this EpsState eps) => Hundredths(eps.Frequency);

    // Rounded, so 0.1 units do not come out as 110.80000000000001.
    private static double Tenths(int raw) => Math.Round(raw / 10.0, 1);
    private static double Hundredths(int raw) => Math.Round(raw / 100.0, 2);
}
