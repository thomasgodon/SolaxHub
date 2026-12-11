# Solax Battery Management

---

## Key Monitoring Registers (Input, FC04)

| Register | Name | Type | Unit | Scale | Notes |
|---|---|---|---|---|---|
| 0x1C | Battery SOC | U16 | % | 1 | 0% may be communication error — verify with voltage |
| 0x16 | Battery Power | S16 | W | 1 | Positive=charging, negative=discharging |
| 0x14 | Battery Voltage | S16 | V | /10 (Gen3+); /100 (Gen2) | Verified /10 on X1 Hybrid G4 (raw 1108 = 110.8 V) |
| 0x15 | Battery Current | S16 | A | /10 (Gen3+) or /100 (Gen2) | Positive=charging — see scaling note |
| 0x18 | Battery Temperature (Charger) | S16 | °C | 1 | |
| 0x55 | Battery Temperature | U16 | °C | /10 | |
| 0x1F | BMS Warning Code | U16 | code | 1 | |
| 0x1D-0x1E | Battery Energy Discharged Total | U32 | kWh | /10 | Swapped word order (0x1D = LSB); a U16 read of 0x1D alone wraps at 6553.5 kWh |
| 0x20 | Battery Energy Discharged Today | U16 | kWh | /10 | |
| 0x21-0x22 | Battery Energy Charged Total | U32 | kWh | /10 | Swapped word order (0x21 = LSB); a U16 read of 0x21 alone wraps at 6553.5 kWh |
| 0x23 | Battery Energy Charged Today | U16 | kWh | /10 | |

---

## Key Configuration Registers (Holding, FC03/FC06)

| Register | Name | Range | Unit | Scale | Gen |
|---|---|---|---|---|---|
| 0x24 | Battery Charge Max Current | 0-250 | A | /10 (Gen3+), /100 (Gen2) | All |
| 0x25 | Battery Discharge Max Current | 0-250 | A | /10 (Gen3+), /100 (Gen2) | All |
| 0x20 | Battery Min Capacity (Gen2-3) | 10-100 | % | 1 | Gen2-3 |
| 0x61 | Self-Use Discharge Min SOC | 10-100 | % | 1 | Gen4+ |
| 0x65 | Feed-In Discharge Min SOC | — | % | 1 | Gen4+ |
| 0x67 | Backup Discharge Min SOC | — | % | 1 | Gen4+ |
| 0xE0 | Battery Charge Upper SOC | 0-100 | % | 1 | Gen4+ |
| 0x63 | Self-Use Nightcharge Upper SOC | — | % | 1 | Gen4+ |
| 0x64 | Feed-In Nightcharge Upper SOC | — | % | 1 | Gen4+ |
| 0x66 | Backup Nightcharge Upper SOC | — | % | 1 | Gen4+ |
| 0xA4 | Max Charge Capacity | 0-100 | % | 1 | All |
| 0x56 | Battery Awaken | — | — | 1 | Gen4+ |
| 0xC5 | Self-Use Backup SOC | — | % | 1 | Gen4-5 |

---

## Scaling Factor Change (Gen2 vs Gen3+)

Battery charge/discharge current registers (0x24, 0x25) use different scaling:
- **Gen2:** Raw value / 100 = Amps (0.01A resolution)
- **Gen3+:** Raw value / 10 = Amps (0.1A resolution)

Always check the generation before interpreting current values. A raw value of 100 means 1.00A on Gen2 or 10.0A on Gen3+.

---

## BMS Protection

The BMS communicates with the inverter via **CAN bus** and calculates real-time max charge/discharge current.

- User-configurable limits (0x24/0x25) can be further restricted by BMS in real-time based on cell voltages, temperature, and SOH
- When the lowest cell voltage drops below the cutoff threshold (CLOW), discharge ramps to 0.02C then 0A; SOC resets to 3%
- If any cell reaches absolute minimum (CMIN), BMS signals Error 2; SOC resets to 1%
- When SOC reaches the configured minimum discharge threshold, inverter enters Idle Mode (status 9)

---

## Battery Wake

Register 0x56 (Gen4+): Write to wake a sleeping battery. Required if battery entered deep sleep due to prolonged idle or low SOC.

---

## SOC Validation

A reading of 0% SOC may indicate:
1. A communication error (most common)
2. Genuinely empty battery

Before acting on 0% SOC, verify battery voltage is reasonable. If voltage is valid (e.g., above 40V for a 48V system), treat 0% SOC as an error and use the last known value.

---

## Lock/Unlock

All write operations to battery configuration registers require prior unlock. → See SKILL.md > Lock/Unlock Quick Reference.

Lock state may auto-revert after timeout or inverter reboot. Always re-check before writing.
