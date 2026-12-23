# SolaxHub

SolaxHub is a .NET Worker Service that bridges a **Solax solar inverter** (via Modbus TCP) to **MQTT** (with Home Assistant discovery), and optionally to **KNX** home automation and **UDP**. It polls the inverter on a configurable interval, publishes the data to all enabled outputs, and accepts commands from MQTT, KNX or the console. It can also serve a **built-in live web dashboard** showing all values in real time. MQTT is the default output: it is on, and only needs the host of your broker. KNX and UDP are off until they are enabled.

## Configuration

All settings live in `appsettings.json`.

### Modbus (inverter connection)

```json
"ModbusOptions": {
  "Host": "192.168.1.100",
  "Port": 502,
  "UnitIdentifier": 1,
  "PollInterval": "0.00:00:01"
}
```

Only the Modbus section is required. Every output (MQTT, KNX, UDP, dashboard) is optional: KNX, UDP and the dashboard can be left out altogether when you do not use them. MQTT is on by default, so without a broker host the hub logs one warning at start and runs without MQTT; set `MqttOptions__Enabled` to `false` when you do not use it. An output that fails (a host that does not resolve, a bus that is down) is logged and never stops the other outputs or the poll cycle.

How a poll works:

- The hub polls, then waits `PollInterval` before the next poll, so one cycle is the poll time plus the interval.
- Registers are read in blocks of up to 100, not one request per value: a poll is a handful of requests, also now that it reads the whole register catalogue (see "State keys").
- The serial number and the Modbus protocol version are read first: they decide which registers of the catalogue this inverter has.
- When the inverter's firmware refuses a block, the hub splits it until it has found the part that is refused, logs that once as a warning, and reads around it from then on. Only the values in that part are missing. This is forgotten when the connection is made again, so a firmware update is picked up.
- A value the outputs cannot do without (for example the state of charge) is not optional: when the inverter does not deliver it, that poll fails and nothing is published.
- Every 5 minutes the hub logs how many requests a poll needs and how long it takes.
- With debug logging for `SolaxHub.Infrastructure.Modbus.InverterRepository`, the hub logs every register it read, raw, once per connection (the serial number and the registration code left out). That is what to add to a report about a wrong value.

## KNX Integration

KNX is off by default and needs no configuration while it is off: the shipped `appsettings.json` has no `KnxOptions` section. To use it, add the section, enable it and fill in your tunnel connection details:

```json
"KnxOptions": {
  "Enabled": true,
  "Host": "192.168.1.10",
  "Port": 3671,
  "IndividualAddress": "1.1.100"
}
```

### Read group addresses

SolaxHub writes these values to the KNX bus every poll cycle (only when the value has changed). A value that could not be written — e.g. because the bus was not connected yet at startup, or the write failed — is retried on the next poll until it is delivered.

| Key | Description | DPT | Encoding |
|-----|-------------|-----|----------|
| `HouseLoad` | House power consumption | 14.056 | 4-byte IEEE 754 float, W |
| `InverterPower` | Inverter AC output power | 14.056 | 4-byte IEEE 754 float, W |
| `BatteryPower` | Battery power, the inverter's own sign (positive = charging, negative = discharging) | 14.056 | 4-byte IEEE 754 float, W |
| `BatteryCapacity` | State of charge | 5.001 | 1-byte scaled: `value × 2.55` → 0–255 |
| `InverterUseMode` | Current use mode | 5.010 | 1-byte raw enum (see table below) |
| `PvPower1` | Solar string 1 power | 14.056 | 4-byte IEEE 754 float, W |
| `ConsumeEnergy` | Cumulative grid consumption | 13.010 | 4-byte signed integer, Wh |
| `InverterStatus` | Inverter status code | 5.010 | 1-byte raw enum |
| `SolarEnergyToday` | Solar energy generated today | 13.010 | 4-byte signed integer, Wh |
| `SolarEnergyTotal` | Total solar energy generated | 13.010 | 4-byte signed integer, Wh |
| `BatteryOutputEnergyToday` | Battery discharge energy today | 13.010 | 4-byte signed integer, Wh |
| `BatteryInputEnergyToday` | Battery charge energy today | 13.010 | 4-byte signed integer, Wh |
| `BatteryOutputEnergyTotal` | Total battery discharge energy | 13.010 | 4-byte signed integer, Wh |
| `BatteryInputEnergyTotal` | Total battery charge energy | 13.010 | 4-byte signed integer, Wh |
| `PowerControlMode` | Active power control mode | 5.010 | 1-byte raw enum |
| `LockState` | Inverter lock state (0 = locked, 1 = unlocked, 2 = unlocked advanced) | 5.010 | 1-byte |

Configure each key with a KNX group address string, or leave blank to skip it:

```json
"ReadGroupAddresses": {
  "HouseLoad": "1/0/1",
  "InverterPower": "1/0/2",
  "BatteryCapacity": "1/0/3"
}
```

### Write group addresses

SolaxHub listens for KNX `ValueWrite` telegrams on these addresses and sends the corresponding command to the inverter.

| Key | Description | DPT | Encoding |
|-----|-------------|-----|----------|
| `InverterUseMode` | Set inverter use mode | 5.010 | 1-byte enum value (see table below) |
| `PowerControlMode` | Set VPP power control mode | 5.010 | 1-byte integer: `0` = Disabled, `1`–`12` = VPP mode number |
| `PowerControlPowerTarget` | Set VPP power target | 14.056 | 4-byte IEEE 754 float, W |

```json
"WriteGroupAddresses": {
  "InverterUseMode": "1/1/1",
  "PowerControlMode": "1/1/2",
  "PowerControlPowerTarget": "1/1/3"
}
```

#### InverterUseMode byte values

| Value | Mode |
|-------|------|
| `0` | Self Use |
| `1` | Force Time Use |
| `2` | Back Up |
| `3` | Feed In Priority |

Known limitation on Gen4 inverters (X1/X3-Hybrid-G4): this table is how the hub numbers the mode it **reads**. A value that is **written** goes to the inverter as it is, and the inverter's own numbering is 0 self use, 1 feed-in priority, 2 backup, 3 manual. So writing `3` sets manual and writing `1` sets feed-in priority. The MQTT `use_mode` reads and writes the same values and does not have this problem.

### Power control behaviour

**VPP power control (`PowerControlMode` + `PowerControlPowerTarget`)**

Direct VPP (Virtual Power Plant) control via Solax register block (0x7C–0x88). Commands are **not stored in EEPROM** — safe for frequent writes.

Flow:
1. Write a mode number (`1`–`12`) to `PowerControlMode` to arm the controller.
2. Write the desired watt target (float) to `PowerControlPowerTarget` — stored in `IPowerControlStateService`.
3. Each value received is sent to the inverter **once**, after the next poll. SolaxHub does not repeat it.
4. Write `0` to `PowerControlMode` to disable — SolaxHub sends a Disabled command.

The inverter leaves remote control by itself when it hears nothing for a while (the hub writes each command with a 60 s execution time and a 90 s watchdog), and goes back to its use mode. Holding a mode therefore needs a controller that keeps repeating it. **That does not work over KNX:** a telegram with the same value as the previous one on the same group address is dropped by the hub, so a repeated mode never reaches the inverter. To hold a mode, use MQTT (see "Keeping remote control on" below).

Mode determines the meaning of the watt target:

| Mode | Name | Target parameter |
|------|------|-----------------|
| 0 | Disabled | — |
| 1 | Power Control Mode | `GridWTarget` — grid port active power (positive = import, negative = export) |
| 5 | Push Power Zero Mode | *(no target needed)* |
| 6 | Self-Consume Charge/Discharge | *(no target needed)* |
| 7 | Self-Consume Charge Only | *(no target needed)* |
| 12 | Max Output Mode | *(no target needed)* |

Additional modes (4, 8, 9, 11) will be supported in future updates.

---

## MQTT and Home Assistant

SolaxHub can connect to an MQTT broker: it publishes every inverter value in one JSON message, announces itself to Home Assistant, and accepts commands. MQTT is the default output: it is on, and the only thing it needs is `MqttOptions__Host`. Until that is set the hub logs one warning at start and runs without MQTT.

- **Home Assistant:** the hub uses device-based MQTT discovery. Use Home Assistant 2024.12 or newer. (Not confirmed against Home Assistant's release notes: the feature arrived in 2024.11 or 2024.12.) Any other MQTT client can use the topics below without discovery.
- **Public interface:** the topics, the JSON keys, the option values and the unique ids are what automations and dashboards are built on. They only change with a new major version of the hub. New keys can be added at any time.
- **Development and test instances must use their own `TopicPrefix`** (for example `solaxhub_dev`). An instance with the default prefix on the same broker writes its values into the real entities and takes over the real device.

### Getting started

Two layouts, each with a compose file. Fill in the inverter host, the broker and the password; the rest can stay.

| Layout | File | Connection |
|---|---|---|
| The broker runs on the same machine as the hub | [`compose.local-broker.example.yaml`](compose.local-broker.example.yaml) | no TLS; the traffic never leaves the machine |
| The broker runs elsewhere | [`compose.remote-broker.example.yaml`](compose.remote-broker.example.yaml) | TLS (`UseTls`), for example to a broker behind a TLS-terminating reverse proxy |

- **The password** comes from the environment or an `.env` file (`SOLAXHUB_MQTT_PASSWORD=...`), never from a file in version control. The hub never logs it.
- **TLS:** the broker's certificate is always checked, including the host name. A certificate from a public CA needs nothing more.
- **`CaCertificatePath`:** for a broker with a certificate from your own CA (a self-signed broker). Mount the CA certificate into the container and set the path. The check stays on.
- **`AllowUntrustedCertificates`:** the last resort. The connection is still encrypted, but nothing proves that the other side is your broker, so the password can be given to anyone who sits in between. The hub logs a warning at every start while it is on.
- **The plain-password warning:** logged once at start when a password is sent without TLS to a host that is not the hub's own machine. Anyone on that network path can read the password, and with it send commands to the inverter. Use TLS, or put the broker on the same machine.
- **Topic permissions:** without them, every client of the broker can send commands to the inverter. [`mosquitto.acl.example`](mosquitto.acl.example) gives the hub and the controller exactly what they need.
- `InverterOptions` (below) says what the installation has: no battery, one PV string, and the limit of the power target.

### Options

Section `MqttOptions` (environment: `MqttOptions__Host` and so on).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | switch for the whole MQTT output; `false`: no MQTT at all. The default was `false` up to and including 1.6.0 |
| `Host` | none | broker host, the one option MQTT needs. Without it the hub logs one warning and runs without MQTT |
| `Port` | `1883`, or `8883` when `UseTls` is on | a port that is set always wins |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked, including the host name |
| `CaCertificatePath` | none | a private CA to trust as well (PEM or DER), for a broker with a self-signed certificate. A path that cannot be read is one error, and the hub runs without MQTT |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is. Logs a warning at every start |
| `ClientId` | the topic prefix | must be unique on the broker; two clients with one id disconnect each other in a loop |
| `TopicPrefix` | `solaxhub` | first part of every topic; one per inverter |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `HeartbeatInterval` | `00:01:00` | publish state at least this often |

Section `InverterOptions` tells the hub what it cannot read from the inverter, so that only values the installation really has are published:

| Key | Default | Meaning |
|---|---|---|
| `HasBattery` | `true` | `false`: no battery values |
| `PvStrings` | `2` | `1`: no values for the second PV string |
| `PowerControlMaxPower` | `30000` | W; the power target accepts `-M` to `+M`. Set it to the inverter's rating, or lower when the grid connection allows less |

### Topics

| Topic | Payload | QoS | Retained |
|---|---|---|---|
| `<TopicPrefix>/status` | the hub: `online` / `offline`; `offline` is also the last will | 1 | yes |
| `<TopicPrefix>/inverter/availability` | `online` while the inverter delivers data, `offline` when 10 s pass without a successful poll | 1 | yes |
| `<TopicPrefix>/inverter/state` | one flat JSON object with every value | 0 | yes |
| `<TopicPrefix>/inverter/set/<key>` | a command for the inverter (the hub subscribes) | 1 | no |

The state is published when it differs from the last one sent, at most once per `MinPublishInterval` and at least once per `HeartbeatInterval`. The power values change on almost every poll, so expect about one message per second. Nothing is published to the state topic before the first successful poll or while the inverter is offline.

### State keys

`<TopicPrefix>/inverter/state` is one flat JSON object. Keys are `snake_case`; numbers are JSON numbers; a value the hub does not know is `null`, never `0`. The four enumerations of the first table are published twice: as text in `<name>` (for example `"self_use"`) and as the inverter's own register value in `<name>_code`. A key is only there when the installation has it ("When").

In Home Assistant every key is one entity, and every entity is enabled. The technical ones (temperatures, lock state, fault flag and codes, every `_code`, limits and states of the battery management, the remote control read-backs) are marked as diagnostic, so Home Assistant lists them under "Diagnostic" on the device page; so is every setting. On one device that makes about 170 entities for a single-phase inverter with older firmware and up to about 290 for a three-phase one with current firmware; the discovery message is 40 to 70 kB.

<!-- mqtt-keys:start -->

| Key | Unit | Meaning | When |
|---|---|---|---|
| `pv_power` | W | PV power, both strings together | always |
| `pv_power1` | W | PV string 1 power | always |
| `pv_power2` | W | PV string 2 power | two PV strings |
| `battery_power` | W | battery power; positive = charging | battery |
| `battery_capacity` | % | battery state of charge, 0 to 100 | battery |
| `house_load` | W | what the house uses (inverter power minus feed-in power) | always |
| `inverter_power` | W | AC output power of the inverter | always |
| `feed_in_power` | W | power at the grid connection; positive = export | always |
| `solar_energy_today` | kWh | solar energy today; back to 0 at midnight | always |
| `solar_energy_total` | kWh | solar energy, lifetime | always |
| `battery_output_energy_today` | kWh | energy discharged from the battery today | battery |
| `battery_input_energy_today` | kWh | energy charged into the battery today | battery |
| `battery_output_energy_total` | kWh | energy discharged from the battery, lifetime | battery |
| `battery_input_energy_total` | kWh | energy charged into the battery, lifetime | battery |
| `feed_in_energy_total` | kWh | energy exported to the grid, lifetime | always |
| `consume_energy_total` | kWh | energy imported from the grid, lifetime | always |
| `inverter_status` | text | what the inverter is doing; values below | always |
| `power_control_mode` | text | remote control mode, read back from the inverter; values below. Command | recognised model |
| `power_control_power_target` | W | the power target the hub holds; `null` until one is sent after a hub start. Command | recognised model |
| `use_mode` | text | use mode, read back from the inverter; values below. Command | recognised model |
| `pv_voltage1` | V | PV string 1 voltage | always |
| `pv_voltage2` | V | PV string 2 voltage | two PV strings |
| `pv_current1` | A | PV string 1 current | always |
| `pv_current2` | A | PV string 2 current | two PV strings |
| `battery_voltage` | V | battery voltage | battery |
| `battery_current` | A | battery current; same sign as `battery_power` | battery |
| `battery_temperature` | °C | battery temperature | battery |
| `grid_voltage` | V | grid voltage | single-phase |
| `grid_current` | A | grid current | single-phase |
| `grid_frequency` | Hz | grid frequency | always |
| `grid_current_l1` | A | grid current, phase L1 | three-phase |
| `grid_current_l2` | A | grid current, phase L2 | three-phase |
| `grid_current_l3` | A | grid current, phase L3 | three-phase |
| `grid_power_l1` | W | grid power, phase L1 | three-phase |
| `grid_power_l2` | W | grid power, phase L2 | three-phase |
| `grid_power_l3` | W | grid power, phase L3 | three-phase |
| `eps_voltage` | V | backup (EPS) output voltage; `null` without backup output | always |
| `eps_current` | A | backup (EPS) output current; `null` without backup output | always |
| `eps_power` | VA | backup (EPS) output power; `null` without backup output | always |
| `eps_frequency` | Hz | backup (EPS) output frequency; `null` without backup output | always |
| `inverter_temperature` | °C | inverter temperature | always |
| `radiator_temperature` | °C | radiator temperature | always |
| `lock_state` | text | lock state of the inverter; values below. The hub unlocks it by itself | always |
| `has_fault` | `true` / `false` | `true` when any of the four codes below is not 0 | always |
| `inverter_fault_code` | number | inverter fault bits as the inverter reports them, not decoded | always |
| `charger_fault_code` | number | charger fault code, not decoded | always |
| `manager_fault_code` | number | manager fault code, not decoded | always |
| `bms_warning_code` | number | battery management warning code, not decoded | battery |
| `inverter_status_code` | number | register value behind `inverter_status` | always |
| `lock_state_code` | number | register value behind `lock_state` | always |
| `use_mode_code` | number | register value behind `use_mode` | always |
| `power_control_mode_code` | number | register value behind `power_control_mode` | always |

The register catalogue: every other value of the Gen4 hybrid register map, read-only. "Register" is where the hub reads it.

Measurements and states:

| Key | Unit | Meaning | Register | When |
|---|---|---|---|---|
| `yield_energy_today` | kWh | yield today | input 0x50 | always |
| `yield_energy_total` | kWh | yield total | input 0x52 | always |
| `feed_in_energy_today` | kWh | feed-in energy today | input 0x98 | always |
| `consume_energy_today` | kWh | grid consumption energy today | input 0x9A | always |
| `eps_yield_energy_today` | kWh | EPS yield today | input 0x90 | always |
| `eps_yield_energy_total` | kWh | EPS yield total | input 0x8E | always |
| `echarge_energy_today` | kWh | E-charge today | input 0x91 | battery |
| `echarge_energy_total` | kWh | E-charge total | input 0x92 | battery |
| `battery_remaining_energy` | Wh | battery remaining energy | input 0x118 | battery, protocol up to 99 |
| `battery_chargeable_energy` | Wh | battery chargeable energy | input 0x116 | battery |
| `battery_state_of_health` | % | battery state of health | input 0xBF | battery, protocol 100 and up |
| `battery_capacity_bms` | Wh | battery capacity (BMS) | input 0x26 | battery, protocol 100 and up |
| `battery_installed_capacity` | Wh | battery installed capacity | input 0x3A | battery, protocol 100 and up |
| `bms_charge_max_current` | A | BMS charge current limit | input 0x24 | battery |
| `bms_discharge_max_current` | A | BMS discharge current limit | input 0x25 | battery |
| `battery_max_charge_power` | W | battery charge power limit | input 0xA2 | battery, protocol 100 and up |
| `battery_max_discharge_power` | W | battery discharge power limit | input 0xA4 | battery, protocol 100 and up |
| `battery_cell_temperature_high` | °C | battery cell temperature high | input 0xBA | battery |
| `battery_cell_temperature_low` | °C | battery cell temperature low | input 0xBB | battery |
| `battery_cell_voltage_high` | V | battery cell voltage high | input 0xBC | battery |
| `battery_cell_voltage_low` | V | battery cell voltage low | input 0xBD | battery |
| `bms_connect_state` | text | BMS connection: `disconnected`, `connected` | input 0x17 | battery |
| `bdc_status` | text | battery converter status: `discharge`, `charge`, `stop` | input 0x19 | battery |
| `grid_status` | text | grid status: `on_grid`, `off_grid` | input 0x1A | always |
| `grid_meter_voltage` | V | grid voltage at the meter | input 0xC9 | protocol 100 and up |
| `grid_meter_current` | A | grid current at the meter | input 0xCD | protocol 100 and up |
| `grid_meter_frequency` | Hz | grid frequency at the meter | input 0xC8 | protocol 100 and up |
| `grid_reactive_power` | var | grid reactive power | input 0xC0 or input 0xD2 | always |
| `grid_power_factor` | % | grid power factor | input 0xC4 | protocol 100 and up |
| `meter_1_communication_state` | text | meter 1 communication: `communication_error`, `normal` | input 0xB8 | always |
| `meter_2_communication_state` | text | meter 2 communication: `communication_error`, `normal` | input 0xB9 | always |
| `meter_2_power` | W | meter 2 power | input 0xA8 | always |
| `meter_2_export_energy_today` | kWh | meter 2 export energy today | input 0xAE | always |
| `meter_2_import_energy_today` | kWh | meter 2 import energy today | input 0xB0 | always |
| `meter_2_export_energy_total` | kWh | meter 2 export energy total | input 0xAA | always |
| `meter_2_import_energy_total` | kWh | meter 2 import energy total | input 0xAC | always |
| `pv_power_raw` | W | PV power (raw) | input 0x32 | protocol 100 and up |
| `on_grid_power` | W | on-grid power | input 0x34 | protocol 100 and up |
| `off_grid_power` | W | off-grid power | input 0x36 | protocol 100 and up |
| `mppt_count` | number | MPPT count | input 0x1B | protocol 100 and up |
| `bus_voltage` | V | DC bus voltage | input 0x66 | always |
| `dc_fault_value` | V | DC fault value | input 0x67 | always |
| `overload_fault_value` | number | overload fault value | input 0x68 | always |
| `battery_voltage_fault_value` | V | battery voltage fault value | input 0x69 | always |
| `grid_mode_runtime` | h | grid mode runtime | input 0x88 | always |
| `eps_mode_runtime` | h | EPS mode runtime | input 0x8A | always |
| `time_count_down` | number | time count down | input 0x13 | always |
| `ev_charger_communication_state` | text | EV charger communication: `disconnected`, `connected` | input 0xA0 | protocol 100 and up |
| `adapt_box_communication_state` | text | adapter box communication: `disconnected`, `connected` | input 0xA1 | protocol 100 and up |
| `power_control_target_finished` | text | power control target finished: `unfinished`, `finished` | input 0x101 | always |
| `power_control_active_power_target` | W | power control active power target | input 0x102 | always |
| `power_control_reactive_power_target` | var | power control reactive power target | input 0x104 | always |
| `power_control_active_power` | W | power control active power | input 0x106 | always |
| `power_control_reactive_power` | var | power control reactive power | input 0x108 | always |
| `power_control_active_power_upper` | W | power control active power upper limit | input 0x10A | always |
| `power_control_active_power_lower` | W | power control active power lower limit | input 0x10C | always |
| `power_control_reactive_power_upper` | var | power control reactive power upper limit | input 0x10E | always |
| `power_control_reactive_power_lower` | var | power control reactive power lower limit | input 0x110 | always |
| `power_control_charge_discharge_power` | W | power control charge/discharge power | input 0x114 | always |
| `grid_voltage_l1` | V | grid voltage L1 | input 0x6A | three-phase |
| `grid_voltage_l2` | V | grid voltage L2 | input 0x6E | three-phase |
| `grid_voltage_l3` | V | grid voltage L3 | input 0x72 | three-phase |
| `grid_frequency_l1` | Hz | grid frequency L1 | input 0x6D | three-phase |
| `grid_frequency_l2` | Hz | grid frequency L2 | input 0x71 | three-phase |
| `grid_frequency_l3` | Hz | grid frequency L3 | input 0x75 | three-phase |
| `eps_voltage_l1` | V | EPS voltage L1 | input 0x76 | three-phase |
| `eps_voltage_l2` | V | EPS voltage L2 | input 0x7A | three-phase |
| `eps_voltage_l3` | V | EPS voltage L3 | input 0x7E | three-phase |
| `eps_current_l1` | A | EPS current L1 | input 0x77 | three-phase |
| `eps_current_l2` | A | EPS current L2 | input 0x7B | three-phase |
| `eps_current_l3` | A | EPS current L3 | input 0x7F | three-phase |
| `eps_active_power_l1` | W | EPS active power L1 | input 0x78 | three-phase |
| `eps_active_power_l2` | W | EPS active power L2 | input 0x7C | three-phase |
| `eps_active_power_l3` | W | EPS active power L3 | input 0x80 | three-phase |
| `eps_power_l1` | VA | EPS power L1 | input 0x79 | three-phase |
| `eps_power_l2` | VA | EPS power L2 | input 0x7D | three-phase |
| `eps_power_l3` | VA | EPS power L3 | input 0x81 | three-phase |
| `feed_in_power_l1` | W | feed-in power L1 | input 0x82 | three-phase |
| `feed_in_power_l2` | W | feed-in power L2 | input 0x84 | three-phase |
| `feed_in_power_l3` | W | feed-in power L3 | input 0x86 | three-phase |
| `meter_2_power_l1` | W | meter 2 power L1 | input 0xB2 | three-phase |
| `meter_2_power_l2` | W | meter 2 power L2 | input 0xB4 | three-phase |
| `meter_2_power_l3` | W | meter 2 power L3 | input 0xB6 | three-phase |
| `grid_reactive_power_l1` | var | grid reactive power L1 | input 0xC1 or input 0xDE | three-phase |
| `grid_reactive_power_l2` | var | grid reactive power L2 | input 0xC2 or input 0xE0 | three-phase |
| `grid_reactive_power_l3` | var | grid reactive power L3 | input 0xC3 or input 0xD4 | three-phase |
| `grid_power_factor_l1` | % | grid power factor L1 | input 0xC5 | three-phase, protocol 100 and up |
| `grid_power_factor_l2` | % | grid power factor L2 | input 0xC6 | three-phase, protocol 100 and up |
| `grid_power_factor_l3` | % | grid power factor L3 | input 0xC7 | three-phase, protocol 100 and up |
| `grid_meter_voltage_l1` | V | grid voltage at the meter L1 | input 0xCA | three-phase, protocol 100 and up |
| `grid_meter_voltage_l2` | V | grid voltage at the meter L2 | input 0xCB | three-phase, protocol 100 and up |
| `grid_meter_voltage_l3` | V | grid voltage at the meter L3 | input 0xCC | three-phase, protocol 100 and up |
| `grid_meter_current_l1` | A | grid current at the meter L1 | input 0xCE | three-phase, protocol 100 and up |
| `grid_meter_current_l2` | A | grid current at the meter L2 | input 0xCF | three-phase, protocol 100 and up |
| `grid_meter_current_l3` | A | grid current at the meter L3 | input 0xD0 | three-phase, protocol 100 and up |

Settings and identity, read back from the inverter. They cannot be changed over MQTT: that stays with the Solax app.

| Key | Unit | Meaning | Register | When |
|---|---|---|---|---|
| `manufacturer` | text | manufacturer | holding 0x07 | always |
| `model_number` | text | model number | holding 0x0E | always |
| `rated_power` | W | rated power | holding 0xBA | always |
| `machine_type` | text | machine type: `x1`, `x3` | holding 0x105 | always |
| `machine_style` | text | machine style: `hybrid`, `fit` | holding 0x107 | always |
| `inverter_id` | number | inverter id | holding 0x15 | always |
| `modbus_protocol_version` | number | modbus protocol version | holding 0x82 | always |
| `firmware_dsp` | number | DSP firmware version | holding 0x7B | protocol 100 and up |
| `firmware_arm` | number | ARM firmware version | holding 0x7C | protocol 100 and up |
| `firmware_dsp_major` | number | DSP firmware major version | holding 0x7F | always |
| `firmware_dsp_minor` | number | DSP firmware minor version | holding 0x7D | always |
| `firmware_arm_major` | number | ARM firmware major version | holding 0x80 | always |
| `firmware_arm_minor` | number | ARM firmware minor version | holding 0x83 | always |
| `dsp_hardware_version` | number | DSP hardware version | holding 0x7E | always |
| `bootloader_version` | number | bootloader version | holding 0x84 | always |
| `inverter_clock` | text | inverter clock, `YYYY-MM-DD HH:MM` | holding 0x85 | always |
| `language` | text | language: `english`, `deutsch`, `francais`, `polskie`, `espanol`, `portugues`, `italiano`, `ukrainian` | holding 0xBB | always |
| `manual_mode` | text | manual mode: `stop_charge_and_discharge`, `force_charge`, `force_discharge` | holding 0x8C | always |
| `self_use_discharge_min_soc` | % | self use minimum SOC | holding 0x93 | battery |
| `self_use_night_charge` | text | self use charge from grid: `disabled`, `enabled` | holding 0x93 | battery |
| `self_use_night_charge_upper_soc` | % | self use charge from grid up to SOC | holding 0x94 | battery |
| `self_use_backup` | number | self use backup | holding 0x11E | battery |
| `self_use_backup_soc` | % | self use backup SOC | holding 0x11F | battery |
| `feed_in_discharge_min_soc` | % | feed-in priority minimum SOC | holding 0x95 | battery |
| `feed_in_night_charge_upper_soc` | % | feed-in priority charge from grid up to SOC | holding 0x95 | battery |
| `backup_discharge_min_soc` | % | backup minimum SOC | holding 0x96 | battery |
| `backup_night_charge_upper_soc` | % | backup charge from grid up to SOC | holding 0x96 | battery |
| `charge_start_1` | text | forced charge start 1, `HH:MM` | holding 0x97 | battery |
| `charge_end_1` | text | forced charge end 1, `HH:MM` | holding 0x98 | battery |
| `discharge_start_1` | text | allowed discharge start 1, `HH:MM` | holding 0x99 | battery |
| `discharge_end_1` | text | allowed discharge end 1, `HH:MM` | holding 0x9A | battery |
| `charge_discharge_period_2` | text | charge and discharge period 2: `disabled`, `enabled` | holding 0x9B | battery |
| `charge_start_2` | text | forced charge start 2, `HH:MM` | holding 0x9C | battery |
| `charge_end_2` | text | forced charge end 2, `HH:MM` | holding 0x9D | battery |
| `discharge_start_2` | text | allowed discharge start 2, `HH:MM` | holding 0x9E | battery |
| `discharge_end_2` | text | allowed discharge end 2, `HH:MM` | holding 0x9F | battery |
| `battery_type` | text | battery type: `lead_acid`, `lithium` | holding 0x8D | battery |
| `battery_charge_max_current` | A | battery charge current limit | holding 0x90 | battery |
| `battery_discharge_max_current` | A | battery discharge current limit | holding 0x91 | battery |
| `battery_charge_upper_soc` | % | battery charge upper SOC | holding 0x10E | battery |
| `battery_charge_float_voltage` | V | battery charge float voltage | holding 0x8E | battery |
| `battery_discharge_cut_off_voltage` | V | battery discharge cut-off voltage | holding 0x8F | battery |
| `discharge_cut_off_voltage_grid_mode` | V | battery discharge cut-off voltage on grid | holding 0x113 | battery |
| `discharge_cut_off_point_different` | number | different discharge cut-off points | holding 0x111 | battery |
| `extend_bms_setting` | number | extended BMS setting | holding 0xA2 | battery |
| `battery_heating` | number | battery heating | holding 0xA3 | battery |
| `battery_heating_start_1` | text | battery heating start 1, `HH:MM` | holding 0xA4 | battery |
| `battery_heating_end_1` | text | battery heating end 1, `HH:MM` | holding 0xA5 | battery |
| `battery_heating_start_2` | text | battery heating start 2, `HH:MM` | holding 0xA6 | battery |
| `battery_heating_end_2` | text | battery heating end 2, `HH:MM` | holding 0xA7 | battery |
| `battery_to_ev_charger` | number | battery to EV charger | holding 0x10F | battery |
| `safety_code` | number | safety code | holding 0x1D | always |
| `export_control_factory_limit` | W | export control factory limit | holding 0xB5 | always |
| `export_control_user_limit` | W | export control user limit | holding 0xB6 | always |
| `main_breaker_current_limit` | A | main breaker current limit | holding 0xD7 | always |
| `grid_power_bias` | text | grid power bias: `disabled`, `grid`, `inverter` | holding 0xB2 | always |
| `bias_power` | W | bias power | holding 0x5D | protocol 100 and up |
| `meter_function` | text | meter function: `disabled`, `enabled` | holding 0x108 | always |
| `ct_meter_setting` | text | meter or CT: `meter`, `ct` | holding 0x115 | always |
| `ct_type` | text | CT type: `100a`, `200a` | holding 0x103 | always |
| `fast_ct_check` | number | fast CT check | holding 0xB3 | always |
| `meter_1_id` | number | meter 1 id | holding 0x109 | always |
| `meter_2_id` | number | meter 2 id | holding 0x10A | always |
| `meter_1_direction` | text | meter 1 direction: `positive`, `negative` | holding 0x10B | always |
| `meter_2_direction` | text | meter 2 direction: `positive`, `negative` | holding 0x10C | always |
| `drm_function` | text | DRM function: `disabled`, `enabled` | holding 0x102 | always |
| `fvrt_function` | text | FVRT function: `disabled`, `enabled` | holding 0x116 | always |
| `fvrt_voltage_upper` | V | FVRT upper voltage | holding 0x117 | always |
| `fvrt_voltage_lower` | V | FVRT lower voltage | holding 0x118 | always |
| `micro_grid` | text | micro grid: `disabled`, `enabled` | holding 0x11D | always |
| `phase_power_balance` | number | phase power balance | holding 0x106 | three-phase |
| `max_pv_output_power` | W | maximum PV output power | holding 0x5A | protocol 100 and up |
| `mppt_setting` | number | MPPT setting | holding 0xBC | protocol up to 99 |
| `pv_connection_mode` | number | PV connection mode | holding 0x11B | always |
| `shadow_fix_pv1` | text | shadow fix PV 1: `off`, `low`, `middle`, `high` | holding 0x104 | always |
| `shadow_fix_pv2` | text | shadow fix PV 2: `off`, `low`, `middle`, `high` | holding 0x114 | always |
| `eps_min_soc` | % | EPS minimum SOC | holding 0xB8 | always |
| `eps_restart_soc` | % | EPS restart SOC | holding 0xA0 | always |
| `eps_frequency_setting` | text | EPS frequency setting: `50_hz`, `60_hz` | holding 0xB9 | always |
| `eps_mute` | number | EPS mute | holding 0xB7 | always |
| `matebox` | text | matebox: `disabled`, `enabled` | holding 0x1E | always |
| `hot_standby` | number | hot standby | holding 0xA1 | always |
| `vpp_exit_idle` | number | VPP exit idle | holding 0xB4 | always |
| `shut_down` | text | shut down: `disabled`, `enabled` | holding 0x11C | always |
| `lease_mode` | number | lease mode | holding 0x120 | always |
| `device_lock` | number | device lock | holding 0x121 | always |
| `manual_mode_control` | number | manual mode control | holding 0x122 | protocol 100 and up |
| `feed_in_on_power` | number | load management feed-in on power | holding 0x123 | protocol 100 and up |
| `switch_on_soc` | % | load management switch on SOC | holding 0x124 | protocol 100 and up |
| `consume_off_power` | number | load management consume off power | holding 0x125 | protocol 100 and up |
| `switch_off_soc` | % | load management switch off SOC | holding 0x126 | protocol 100 and up |
| `minimum_per_on_signal` | number | load management minimum per on signal | holding 0x127 | protocol 100 and up |
| `maximum_per_day_on` | number | load management maximum per day on | holding 0x128 | protocol 100 and up |
| `schedule` | number | load management schedule | holding 0x129 | protocol 100 and up |
| `work_start_time_1` | text | load management work start 1, `HH:MM` | holding 0x12A | protocol 100 and up |
| `work_end_time_1` | text | load management work end 1, `HH:MM` | holding 0x12B | protocol 100 and up |
| `work_start_time_2` | text | load management work start 2, `HH:MM` | holding 0x12C | protocol 100 and up |
| `work_end_time_2` | text | load management work end 2, `HH:MM` | holding 0x12D | protocol 100 and up |
| `work_mode` | text | load management work mode: `disabled`, `manual`, `smart_save` | holding 0x12E | protocol 100 and up |
| `dry_contact_mode` | text | dry contact mode: `load_management`, `generator_control` | holding 0x12F | protocol 100 and up |
| `parallel_setting` | text | parallel setting: `free`, `master`, `slave` | holding 0x130 | protocol 100 and up |
| `generator_control` | text | generator control: `disabled`, `ats_control`, `dry_contact` | holding 0x131 | protocol 100 and up |
| `generator_max_charge` | number | generator maximum charge | holding 0x132 | protocol 100 and up |
| `generator_start_method` | text | generator start method: `reference_soc`, `immediately` | holding 0x140 | protocol 100 and up |
| `generator_switch_on_soc` | % | generator switch on SOC | holding 0x141 | protocol 100 and up |
| `generator_switch_off_soc` | % | generator switch off SOC | holding 0x142 | protocol 100 and up |
| `generator_max_run_time` | min | generator maximum run time | holding 0x143 | protocol 100 and up |
| `generator_min_rest_time` | min | generator minimum rest time | holding 0x145 | protocol 100 and up |
| `generator_start_time_1` | text | generator start 1, `HH:MM` | holding 0x146 | protocol 100 and up |
| `generator_stop_time_1` | text | generator stop 1, `HH:MM` | holding 0x147 | protocol 100 and up |
| `generator_min_power` | number | generator minimum power | holding 0x148 | protocol 100 and up |
| `generator_charge_start_1` | text | generator charge start 1, `HH:MM` | holding 0x162 | protocol 100 and up |
| `generator_charge_stop_1` | text | generator charge stop 1, `HH:MM` | holding 0x163 | protocol 100 and up |
| `generator_discharge_start_1` | text | generator discharge start 1, `HH:MM` | holding 0x164 | protocol 100 and up |
| `generator_discharge_stop_1` | text | generator discharge stop 1, `HH:MM` | holding 0x165 | protocol 100 and up |
| `generator_time_2` | number | generator period 2 | holding 0x166 | protocol 100 and up |
| `generator_charge_start_2` | text | generator charge start 2, `HH:MM` | holding 0x167 | protocol 100 and up |
| `generator_charge_stop_2` | text | generator charge stop 2, `HH:MM` | holding 0x168 | protocol 100 and up |
| `generator_discharge_start_2` | text | generator discharge start 2, `HH:MM` | holding 0x169 | protocol 100 and up |
| `generator_discharge_stop_2` | text | generator discharge stop 2, `HH:MM` | holding 0x16A | protocol 100 and up |
| `generator_charge` | number | generator charge | holding 0x16B | protocol 100 and up |
| `generator_charge_soc` | % | generator charge SOC | holding 0x16C | protocol 100 and up |
| `peak_shaving_discharge_start_1` | text | peak shaving discharge start 1, `HH:MM` | holding 0x14F | protocol 100 and up |
| `peak_shaving_discharge_stop_1` | text | peak shaving discharge stop 1, `HH:MM` | holding 0x150 | protocol 100 and up |
| `peak_shaving_discharge_start_2` | text | peak shaving discharge start 2, `HH:MM` | holding 0x151 | protocol 100 and up |
| `peak_shaving_discharge_stop_2` | text | peak shaving discharge stop 2, `HH:MM` | holding 0x152 | protocol 100 and up |
| `peak_shaving_discharge_limit_1` | W | peak shaving discharge limit 1 | holding 0x153 | protocol 100 and up |
| `peak_shaving_discharge_limit_2` | W | peak shaving discharge limit 2 | holding 0x154 | protocol 100 and up |
| `peak_shaving_charge_from_grid` | number | peak shaving charge from grid | holding 0x155 | protocol 100 and up |
| `peak_shaving_charge_limit` | W | peak shaving charge limit | holding 0x156 | protocol 100 and up |
| `peak_shaving_max_soc` | % | peak shaving maximum SOC | holding 0x157 | protocol 100 and up |
| `peak_shaving_reserved_soc` | % | peak shaving reserved SOC | holding 0x158 | protocol 100 and up |
| `ev_charger_address` | number | EV charger address | holding 0x15C | protocol 100 and up |
| `adapt_box_g2_address` | number | adapter box G2 address | holding 0x15E | protocol 100 and up |
| `ct_cycle_detection` | number | CT cycle detection | holding 0x160 | protocol 100 and up |
| `eps_mode_without_battery` | number | EPS mode without battery | holding 0x161 | protocol 100 and up |
| `power_control_readback_mode` | number | power control read-back mode | holding 0x1A0 | protocol 100 and up |
| `power_control_pv_power_limit` | W | power control PV power limit | holding 0x1A2 | protocol 100 and up |
| `power_control_battery_power_target` | W | power control battery power target | holding 0x1A4 | protocol 100 and up |
| `power_control_timeout` | s | power control timeout | holding 0x1A6 | protocol 100 and up |
| `power_control_next_motion` | number | power control next motion | holding 0x1A7 | protocol 100 and up |

<!-- mqtt-keys:end -->

- "When": `battery` and `two PV strings` follow `InverterOptions`; single-phase or three-phase and "recognised model" follow the serial number the inverter reports. Recognised models are X1-Hybrid-G4 and X3-Hybrid-G4. Another model gets every measurement but no commands.
- `house_load` and `feed_in_power` need the inverter's grid meter or CT. Without one they mean nothing; the hub cannot tell.
- A three-phase inverter gets its values per phase. The three-phase path has not run on a real X3 yet: its registers come from the public register map.
- A key of the register catalogue is there only when the inverter delivers its register, so the set differs per firmware:
  - "protocol 100 and up" / "protocol up to 99" is the Modbus protocol version the inverter reports (logged at start). Older firmware does not fill the newer registers: on an X1-Hybrid-G4 with protocol version 7 they read 0, so the hub does not offer them there.
  - A register the firmware refuses is left out (see "How a poll works").
  - Things the installation does not use (a second meter, EPS) are offered all the same and read 0.
- A text of the register catalogue is published once, without a `_code` twin. A register value that has no text is published as its number, as text (`"7"`).
- Settings: a time is `HH:MM`, an on/off or named setting is a text, a setting the register map has no names for is its number (`safety_code`, `hot_standby`, `battery_heating` and others). `inverter_clock` is published to the minute. The registration code is not published.
- Settings of things the installation does not have (generator, peak shaving, load management) are offered too, with whatever the inverter holds for them.
- The register catalogue was checked against one inverter, an X1-Hybrid-G4 3.0 with protocol version 7. The addresses, widths and scales come from the [homeassistant-solax-modbus](https://github.com/wills106/homeassistant-solax-modbus) project (Apache-2.0); what that inverter answered agreed with them wherever it fills the register.
- `yield_energy_*` is what the inverter delivered on its AC side; `solar_energy_*` is what the panels produced.
- `battery_temperature` is read from input register 0x18 since version 1.6.0. Before, it came from a register that reads 0 on an X1-Hybrid-G4.
- Energy values are in the inverter's own steps: 0.1 kWh, and 0.01 kWh for the two grid counters.

### Signs

| Key | Positive | Negative |
|---|---|---|
| `battery_power`, `battery_current` | charging | discharging |
| `feed_in_power` | exporting to the grid | importing from the grid |
| `power_control_power_target` | import from the grid | export to the grid |

`battery_power` is the inverter's own value, the same one KNX and UDP send. Mind that `feed_in_power` and the power target count in opposite directions.

### Option values and codes

A register value that has no text gives `null` in `<name>` and the number in `<name>_code`.

`inverter_status`:

| Code | Value | Code | Value |
|---|---|---|---|
| 0 | `wait` | 7 | `eps` |
| 1 | `check` | 8 | `self_test` |
| 2 | `normal` | 9 | `idle` |
| 3 | `fault` | 10 | `standby` |
| 4 | `permanent_fault` | 11 | `pv_wake_up_bat` |
| 5 | `update` | 12 | `gen_check` |
| 6 | `eps_check` | 13 | `gen_run` |

`lock_state`: 0 `locked`, 1 `unlocked`, 2 `unlocked_advanced`.

`use_mode`:

| Code | Value |
|---|---|
| 0 | `self_use` |
| 1 | `feed_in_priority` |
| 2 | `backup` |
| 3 | `manual` |
| 4, 5 | `null` (peak shaving, smart schedule): shown as a code only, cannot be set |

`power_control_mode`:

| Code | Value | Note |
|---|---|---|
| 0 | `disabled` | no remote control |
| 1 | `power_control` | holds the grid connection at the power target |
| 5 | `push_power_zero` | |
| 6 | `self_consume_charge_discharge` | |
| 7 | `self_consume_charge_only` | |
| other | `null` | shown as a code only, cannot be set |

### Commands

Publish to `<TopicPrefix>/inverter/set/<key>` (QoS 1, **not retained**; a retained command is ignored).

| Key | Payload | What the hub does |
|---|---|---|
| `power_control_mode` | `disabled`, `power_control`, `push_power_zero`, `self_consume_charge_discharge`, `self_consume_charge_only` | one write to the inverter per message, with the last target (0 W when none was sent yet) |
| `power_control_power_target` | a number in W, `-PowerControlMaxPower` to `+PowerControlMaxPower`, rounded to whole watts | one write per message, with the last mode. Before any mode was sent since the hub started, the target is only remembered and goes out with the next mode command |
| `use_mode` | `self_use`, `feed_in_priority`, `backup`, `manual` | written only when it differs from the mode the inverter reports |

- **The hub never repeats a command by itself.** The inverter leaves remote control on its own when it hears nothing for a while, so whoever controls it has to repeat the mode (or the target) for as long as the mode must stay on. Every message, also an identical one, is one write. When the controller stops, remote control ends: that is the safety.
- The use mode is stored in the inverter's EEPROM, which wears out. A repeated `use_mode` costs nothing: nothing is written while the inverter already reports that mode, and the same mode is not written twice while the reported mode has not changed.
- A command is rejected, and logged as a warning, when the payload is not one of the values above, while the inverter is offline (it is not kept for later), and on an inverter model the hub does not recognise.
- A command is carried out after the next poll; `power_control_power_target` and `use_mode` in the state topic show the result one or two polls later.
- The power target is only used in `power_control` mode: positive = import from the grid, negative = export. In the other modes the hub keeps it and sends 0.
- A mode sent before any target goes out with 0 W; in `power_control` mode that means "no exchange with the grid" until a target arrives. After a hub restart the target is unknown (`null`): send it again.
- Commands sent while the hub was not connected to the broker are not delivered later.

### Keeping remote control on

Power control is a dead man's switch, on purpose. Every power control command is written to the inverter with a 60 s execution time and a 90 s watchdog. These writes are not stored in the inverter's EEPROM, so repeating them costs nothing.

- To **hold** a mode other than `disabled`: publish `power_control_mode` (or `power_control_power_target`) **at least every 30 s**. Every message, also an identical one, is one write and restarts both timers.
- To **end** remote control at once: publish `disabled`.
- When the controller stops for whatever reason (it crashed, the broker is down, the network is gone, the hub is down), no command reaches the inverter any more. The inverter leaves remote control by itself, at most 90 s after the last command, and goes back to its use mode. `power_control_mode` in the state topic shows it.

The hub never repeats a command by itself. If it did, the inverter would stay in a mode after the controller that asked for it is gone.

Not yet measured on a real inverter: whether the mode ends after the 60 s or after the 90 s. With a repeat every 30 s or faster it does not matter.

Example for Home Assistant: hold `self_consume_charge_only` while a helper is on, and switch remote control off when the helper goes off. `mqtt.publish` always publishes; selecting an option that is already selected in the select entity may not.

```yaml
automation:
  - alias: "Solax: hold charge-only mode"
    triggers:
      - trigger: time_pattern
        seconds: "/20"
    conditions:
      - condition: state
        entity_id: input_boolean.solax_charge_only
        state: "on"
    actions:
      - action: mqtt.publish
        data:
          topic: solaxhub/inverter/set/power_control_mode
          payload: self_consume_charge_only
          qos: 1
          retain: false

  - alias: "Solax: end remote control"
    triggers:
      - trigger: state
        entity_id: input_boolean.solax_charge_only
        to: "off"
    actions:
      - action: mqtt.publish
        data:
          topic: solaxhub/inverter/set/power_control_mode
          payload: disabled
          qos: 1
          retain: false
```

### Home Assistant discovery

With `DiscoveryEnabled` (the default) Home Assistant creates one device, "Solax inverter", with all its entities by itself: no entity, unit or class needs customising, and the energy dashboard accepts the energy sensors as they are.

- One device-based discovery message on `<DiscoveryPrefix>/device/<TopicPrefix>_inverter/config` (QoS 1, not retained).
- It is sent after connecting, once the first reading from the inverter is in (serial and model are known only then), and again 1 to 5 s after Home Assistant announces itself on `<DiscoveryPrefix>/status`. After every discovery message the hub publishes status, availability and state again.
- The device id is `<TopicPrefix>_inverter` and every `unique_id` is `<TopicPrefix>_inverter_<key>`. They contain no serial number, so replacing the inverter keeps the entities. Two inverters: run two instances with two prefixes.
- The hub sets no entity ids; Home Assistant derives them from the device and entity names, and you are free to rename them.
- Only values the installation has are announced (`InverterOptions`, and the model read from the serial number). On a model the hub does not recognise, the measurements are announced but no controls.
- Every entity is announced enabled. Up to version 1.5.0 only the main ones were; Home Assistant keeps an entity it already registered as disabled that way, so after an upgrade those have to be enabled once on the device page.

### Connection

- The hub connects with a clean session and publishes `<TopicPrefix>/status` = `online` (QoS 1, retained). The same topic carries `offline` as the last will, and the hub publishes `offline` itself on a clean shutdown.
- A broker that is down, slow or restarting never delays a poll: MQTT runs in its own background service. It reconnects by itself after 1, 2, 4, … up to 30 s.
- When a password is sent without TLS to a host that is not the hub's own machine (`localhost`, a loopback address, `host.docker.internal`), the hub logs one warning at start. A broker that runs as another container on the same machine and is reached by its service name gets this warning too; it can be ignored in that layout.

### When entities are unavailable

Home Assistant shows every entity of the device as `unavailable` unless both `<TopicPrefix>/status` and `<TopicPrefix>/inverter/availability` say `online`. So:

| What you see | Cause |
|---|---|
| all entities `unavailable` | the hub is stopped, crashed or cut off from the broker (`status` = `offline`, set by the broker through the last will); or the inverter has not answered for 10 s (`availability` = `offline`): inverter off, Modbus connection lost, wrong host |
| all entities `unavailable` right after the broker restarted | the broker lost its retained messages; the hub publishes them again when it reconnects |
| one entity `unknown` | its value is `null`: no power target sent yet, no backup output, a mode without a text |
| an entity is missing | the installation does not have it (`InverterOptions`, model), or it was registered as disabled by version 1.5.0 or older (enable it in Home Assistant) |
| the device does not appear | `DiscoveryEnabled` is off, the `DiscoveryPrefix` differs from Home Assistant's, the hub's user may not publish there, or the inverter has not been read yet (discovery waits for the first reading) |

While the inverter is offline the hub publishes no state and rejects commands. The last state stays on the broker, retained.

### Coming from the KNX output

MQTT and KNX run side by side; nothing about the KNX output changed.

1. Set `MqttOptions__Host` (MQTT is on by default) next to KNX. The MQTT device appears in Home Assistant beside whatever shows the KNX values.
2. Compare the values. They differ where the table below says so.
3. During this time, send commands from one side only. Both sides set the same mode and target in the hub, so two controllers would fight.
4. Move automations and dashboards to the MQTT entities, then set `KnxOptions__Enabled` to `false` (or remove the section).

| | KNX output | MQTT output |
|---|---|---|
| Names | option keys such as `HouseLoad`, one group address each | JSON keys such as `house_load`, all in one message. `InverterUseMode` is `use_mode`, `ConsumeEnergy` is `consume_energy_total` |
| Energy | Wh, 4-byte integer | kWh, decimal |
| Power | W, 4-byte float | W, whole number. Same value, same sign |
| Battery state of charge | one byte, percent × 2.55 rounded down, so up to 0.4 % low after decoding | 0 to 100 |
| Inverter status | one byte, 100 to 113 | text; `inverter_status_code` is 0 to 13 (the KNX value minus 100) |
| Lock state | one byte, 0 / 1 / 2 | text; `lock_state_code` is the same 0 / 1 / 2 |
| Use mode, reading | one byte: 0 self use, 1 force time use, 2 back up, 3 feed-in priority, 4 unknown | text; `use_mode_code` is the inverter's value. KNX 3 is `feed_in_priority` (code 1), KNX 1 is `manual` (code 3), KNX 4 is `null` |
| Use mode, writing | the byte goes to the inverter as it is (see the limitation in the KNX section) | the text is written as the value that reads back as the same text, and only when it differs from the current mode |
| Power control mode | one byte, the register value, any number accepted | text, only the offered values accepted; `power_control_mode_code` is the same number |
| Power target | 4-byte float, cut to whole W, no limits, no state | number, limited to ± `PowerControlMaxPower`; its state is in the state topic, `null` until set |
| A target before any mode (after a hub start) | written with mode 0, which switches remote control off | remembered, not written |
| Identical repeated command | dropped, so a mode cannot be held | forwarded for power control (the keep-alive); use mode only on a difference |
| Hub or inverter down | the last value stays on the bus | the entities become `unavailable`; commands are rejected |
| Values not on KNX | | `pv_power`, `pv_power2`, `feed_in_power`, `feed_in_energy_total`, and everything in the second table of "State keys" |

---

## Live dashboard

SolaxHub can host a single-page web dashboard that shows all inverter values (solar, battery, grid, inverter status), updating **live on every poll** — no manual refresh — plus the state of the hub's connections. The host pushes the values to the browser over **Server-Sent Events**, so the page reflects each poll cycle (~1 s) the moment it lands; the connection state is asked for separately every 3 s, so it also changes while the inverter is silent.

```json
"DashboardOptions": {
  "Enabled": true,
  "Port": 8080
}
```

When enabled, the host binds Kestrel to the configured port and serves:

| Path | Purpose |
|------|---------|
| `/` | The dashboard page (dark, responsive — phone to desktop) |
| `/events` | Server-Sent Events stream of the latest snapshot JSON (the inverter's values) |
| `/api/status` | The hub's connections as JSON: Modbus, and every output that is switched on. No host names, no credentials |
| `/health` | Whether the hub itself runs, for the image's health check (see "Health check") |

The header shows a pill for the inverter and one per output that is **switched on**; an output that is switched off is not shown at all.

| Pill | Normal (green dot) | Greyed out |
|------|--------------------|------------|
| Modbus | *connected*: the inverter answered the last poll | *not connected*: it did not (unreachable, or silent) |
| KNX | *connected*: the tunnel is up | *connecting…* |
| UDP | *on*: UDP has no connection, the values are sent | *not configured*: no `Host` |
| MQTT | *connected* to the broker | *connecting…*, or *not configured*: MQTT is on (the default) but has no broker `Host` |

A greyed pill means "switched on, but not working right now". When the page cannot reach the hub itself, every pill is greyed and says *unknown*.

```json
{
  "source": { "name": "Modbus", "connected": true },
  "outputs": [
    { "name": "MQTT", "configured": true, "connected": true, "connectionless": false }
  ]
}
```

Open `http://<host>:8080/` on the LAN. The dashboard is **read-only** and has **no authentication** — intended for trusted local networks only. When `Enabled` is `false`, no web server is started and the host behaves as a plain worker service.

---

## Console commands

When running interactively, SolaxHub accepts these commands:

```
set power-control <mode> [watts]   Set VPP power control mode (sent once)
set use-mode <name>                Set inverter use mode: self-use | feed-in | backup | force-time | solar-only
```

### `set power-control`

Sets the VPP mode and (for mode 1) the watt target. The command is sent to the inverter **once**. The inverter leaves the mode by itself when no new command follows (60 s execution time, 90 s watchdog), so type the command again to keep it on, or use MQTT with a controller that repeats it.

```
set power-control 0            Disable power control
set power-control 1 500        Mode 1: GridWTarget = 500W (import from grid)
set power-control 1 -800       Mode 1: GridWTarget = -800W (export to grid)
set power-control 7            Mode 7: Self-Consume Charge Only (no watts needed)
```

### `set use-mode`

Sets the inverter's base use mode (stored in the inverter, persists across reboots).

```
set use-mode self-use      Self-consumption
set use-mode feed-in       Feed-in priority
set use-mode backup        Backup / reserve mode
set use-mode force-time    Force time use (TOU scheduling)
set use-mode solar-only    Self-consume charge only (no battery discharge)
```

---

## Build & run

```bash
dotnet build SolaxHub.sln
dotnet run --project SolaxHub/SolaxHub.csproj
```

## Docker

A `linux-amd64` Docker image is built by GitHub Actions and published to the GitHub Container Registry: `:unstable` tracks `main`, `:latest` is the most recent release.

### Configuration via environment variables

The image ships with structural defaults only — **no secrets are baked in**. Provide all real settings as environment variables at run time using .NET's double-underscore (`__`) convention to map onto `appsettings.json` sections (e.g. `MqttOptions__Host`).

Only the Modbus connection is required. KNX, UDP, the dashboard and Application Insights are optional — when disabled or left out they are skipped at startup. MQTT is on by default and needs `MqttOptions__Host`; without it the hub logs one warning and runs without MQTT. For MQTT, start from one of the compose examples (see "MQTT and Home Assistant").

```bash
# Minimal run — just the inverter connection, MQTT switched off
docker run --rm \
  -e ModbusOptions__Host=192.168.1.100 \
  -e ModbusOptions__Port=502 \
  -e ModbusOptions__UnitIdentifier=1 \
  -e MqttOptions__Enabled=false \
  ghcr.io/thomasgodon/solaxhub:latest
```

Add optional integrations as needed:

```bash
  -e KnxOptions__Enabled=true \
  -e KnxOptions__Host=192.168.1.10 \
  -e KnxOptions__IndividualAddress=1.1.100 \
  -e DashboardOptions__Enabled=true \
  -e DashboardOptions__Port=8080 \
  -e MqttOptions__Enabled=true \
  -e MqttOptions__Host=mqtt.example.com \
  -e MqttOptions__UseTls=true \
  -e MqttOptions__Username=solaxhub \
  -e MqttOptions__Password="$SOLAXHUB_MQTT_PASSWORD" \
  -e OpenTelemetry__ApplicationInsights__ConnectionString="InstrumentationKey=..."
```

To reach the live dashboard from outside the container, publish its port: add `-p 8080:8080` to the `docker run` command (the image `EXPOSE`s `8080`).

The container runs with `ASPNETCORE_ENVIRONMENT` unset, so it loads the Production config layer plus these environment overrides; `appsettings.Development.json` is never present in the image.

### Health check

The image has a Docker health check, so `docker ps` and tools such as Dockhand or Portainer show the
container as *healthy* or *unhealthy*. Every 30 s it runs the hub's own probe
(`dotnet SolaxHub.dll --healthcheck`), which asks `GET /health` on the dashboard port: 200 `healthy`,
or 503 with the name of the loop that stalled.

- **Healthy** means that the hub answers and that its polling loop moved in the last 2 minutes (or three
  times its normal pause, if that is longer).
- **Something that is offline does not make the hub unhealthy.** The dashboard shows that. It is on
  purpose: a reverse proxy such as Traefik does not route to an unhealthy container, and the
  dashboard would be gone just when you need it.
- With `DashboardOptions__Enabled=false` there is no port to ask, and the check always passes.
- Docker only reports the state; it does not restart an unhealthy container by itself.

### Building locally

```bash
docker build -t solaxhub:test .
```

### Cutting a release

The `CI` workflow (`.github/workflows/ci.yml`) publishes to `ghcr.io/thomasgodon/solaxhub`. An image is only built when the integration tests pass.

| Trigger | Image tags |
|---|---|
| Push to `main` (code changes) | `:unstable`, `:sha-<short>` |
| GitHub release published | `:latest`, `:<version>`, `:<major>.<minor>` |
| Pull request | none (tests only) |

Commits that only touch `*.md`, `.claude/`, `.mcp.json` or `docs/` skip the workflow. A release builds the commit its tag points to, so create the release from `main` with a `v*` semver tag (e.g. `v1.2.3` → `:1.2.3`, `:1.2`, `:latest`). A pre-release gets its version tag but not `:latest`. Pushing a bare git tag no longer publishes anything.

The workflow passes the version into the build (`docker build --build-arg VERSION=...`): the release tag without its `v` for a release, `0.0.0-sha-<commit>` for `:unstable`. The hub reports it to Home Assistant as the device's software version. A local `docker build` without the argument reports `0.0.0-local`.
