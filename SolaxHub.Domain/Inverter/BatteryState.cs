namespace SolaxHub.Domain.Inverter;

public record BatteryState(
    int Power,             // Watts, the inverter's own sign (positive=charging, negative=discharging)
    byte Capacity,         // 0-100%
    double OutputToday,    // kWh
    double InputToday,     // kWh
    double OutputTotal,    // kWh
    double InputTotal,     // kWh
    short Voltage = 0,     // 0.1V units (Gen3/Gen4; Gen2 LV is 0.01V)
    short Current = 0,     // 0.1A units (positive=charging)
    short Temperature = 0  // whole degrees C, signed
);
