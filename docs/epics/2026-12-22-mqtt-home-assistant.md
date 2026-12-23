# Epic: MQTT output with Home Assistant discovery

| | |
|---|---|
| Date | 2026-12-22 |
| Status | proposed |
| Origin | design notes in the author's Home Assistant repository. This document stands on its own |

SolaxHub is a public project that other people install from scratch. Everything in this epic
is written for any installation; nothing in it depends on one house.

File paths are relative to the repo root. Line numbers are those of commit `8abe77a` (main on
2026-12-22). "Unverified" means: read from the code or from a document, not observed on a
running inverter.

## 2. Why

- KNX is the only output today that carries both values and commands. It needs a KNX IP
  interface with a free tunnel connection, one group address per value set up by hand on both
  sides, and it puts every changed value on a slow bus once per second (`README.md:35`).
- UDP carries values only, one port per value. The dashboard is read-only.
- Most people who run a Solax inverter next to Home Assistant have no KNX. MQTT with Home
  Assistant discovery is the usual way: point the hub at a broker and the device appears,
  with the right units and classes, with availability, and with controls.

## 3. Outcome and definition of done

Done when all of this holds:

1. With `MqttOptions__Enabled=true` and a broker address, Home Assistant shows one device
   "Solax inverter" with the entities of section 6.3, created by discovery. No entity, unit
   or class needs customising; the energy dashboard accepts the energy sensors as they are.
2. Only values the inverter delivers are announced (section 6.1).
3. The three commands of section 6.5 reach the inverter. Every power control command is
   forwarded, also an identical repeat. The use mode is written only when it differs from the
   value read back.
4. When the controller or the broker stops, the inverter leaves remote control by itself
   within 90 s (checked once on a real inverter). The README documents this keep-alive.
5. When the hub stops, the entities become `unavailable` (last will). When the inverter stops
   answering, they become `unavailable` after 10 s.
6. A broker that is down, slow or restarting never delays or fails a poll cycle. A failing
   output never stops another output.
7. The hub runs with any output's configuration section absent.
8. The dashboard shows MQTT enabled and connected.
9. The README documents topics, JSON keys, options and option values as a public interface.
   `CLAUDE.md` describes the code as it is. A compose example and a broker ACL example exist.
10. The build stamps the release version; discovery reports it.
11. The tests run in CI without a broker, and a GitHub release with an image tag exists.

## 4. Scope

In scope:

- an MQTT output (state, availability, discovery) and MQTT commands, following the contract
  of section 5;
- what the contract asks of the whole hub: outputs that cannot stop each other, start-up
  without optional sections, a stamped version;
- the fixes the commands need: the use-mode mapping (decision 10c);
- the dashboard pill, documentation, a compose example, a release.

Out of scope:

- removing the KNX output. It stays, off by default;
- new control values (battery current limits, export limit, the manual sub-mode, the time
  windows);
- the newer remote control register block at `0xA0` and the modes that need it;
- inverter families the hub does not read today (string inverters, Gen2/Gen3 hybrids);
- auto-detecting a battery or the number of PV strings (options for now, decision 10f);
- the broker itself.

## 5. MQTT contract

This contract is shared with the author's other hubs (DsmrHub, AlfenHub), so that somebody
who knows one knows them all. The master copy is in the design notes this epic came from; this
is a copy with the names of this hub. If the copies ever differ, the master copy wins and this
section is corrected.

### 5.1 Names

| Hub | Default topic prefix `P` | Device `D` | Device id |
|---|---|---|---|
| solax-hub | `solaxhub` | `inverter` | `solaxhub_inverter` |

- The device id is `<TopicPrefix>_<D>`. Somebody with two inverters runs two instances with
  two prefixes and gets two devices.
- Device ids and unique ids contain no serial number, so replacing a meter or an inverter
  keeps the entities. The serial goes into the device information.
- Anything that is not production (a simulator, a development instance) uses its own prefix.
  With the default prefix on a real broker it would write made-up values into real entities.

### 5.2 Options

Section `MqttOptions`, the same in every hub (environment: `MqttOptions__Host` and so on).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | switch for the whole MQTT output |
| `Host` | none | broker host, required when enabled; without it the hub logs one error and runs without MQTT |
| `Port` | `1883`, or `8883` when `UseTls` is on | |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust, for brokers with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker; two clients with one id disconnect each other in a loop |
| `TopicPrefix` | see 5.1 | |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `HeartbeatInterval` | `00:01:00` | publish state at least this often, also when nothing changed |

### 5.3 Topics

| Topic | Payload | QoS | Retained |
|---|---|---|---|
| `P/status` | `online` / `offline`; `offline` is also the last will | 1 | yes |
| `P/D/availability` | `online` while the source (meter, inverter, charger) delivers data, `offline` when it stops | 1 | yes |
| `P/D/state` | one flat JSON object with every value | 0 | yes |
| `P/D/set/<key>` | a command: a number or an option value | 1 | no |
| `<DiscoveryPrefix>/device/<device id>/config` | discovery | 1 | no |

State JSON:

- keys in `snake_case`;
- numbers as JSON numbers, in the unit the entity declares: W, kWh, V, A, Hz, VA, var, varh,
  °C, %, m³;
- a value the hub does not know is `null`, never `0`;
- an enumeration is published twice: as text in `<name>` (lower-case `snake_case` values,
  for example `"self_use"`) and as the device's raw integer in `<name>_code`;
- values are rounded to what their unit deserves (whole watts, 3 decimals for kWh), so that
  measurement noise does not make every message different;
- values that change every second by nature (uptime, the device clock, a telegram timestamp)
  stay out of the state JSON.

Publish policy: publish when the JSON differs from the last one sent, at most once per
`MinPublishInterval`, and at least once per `HeartbeatInterval`. Nothing is published to the
state topic while the source is offline.

`P/D/availability` goes `offline` when the source has delivered nothing for 10 s.

The topics and the JSON keys are a public interface: people build automations and dashboards
on them. They are documented in the hub's README. Renaming a topic, a key, an option value or
a unique id is a breaking change and needs a major version.

### 5.4 Discovery

Home Assistant device-based discovery, one message per device.

When:

- after connecting, once the first reading from the source is in (serial and model are known
  only then);
- again when `<DiscoveryPrefix>/status` says `online` (Home Assistant's birth message), after
  a random delay of 1 to 5 s;
- after every discovery message the hub republishes `P/status`, `P/D/availability` and
  `P/D/state`;
- not retained. Home Assistant's documentation prefers the birth message over retained
  discovery, because retained discovery brings deleted entities back.

What:

```json
{
  "dev": { "ids": ["solaxhub_inverter"], "name": "Solax inverter", "mf": "Solax",
           "mdl": "X1-Hybrid-G4", "sn": "<serial>" },
  "o":   { "name": "SolaxHub", "sw": "2.0.0", "url": "https://github.com/thomasgodon/SolaxHub" },
  "availability": [ { "topic": "solaxhub/status" }, { "topic": "solaxhub/inverter/availability" } ],
  "availability_mode": "all",
  "state_topic": "solaxhub/inverter/state",
  "cmps": {
    "battery_power": {
      "p": "sensor",
      "unique_id": "solaxhub_inverter_battery_power",
      "name": "Battery power",
      "unit_of_measurement": "W",
      "device_class": "power",
      "state_class": "measurement",
      "value_template": "{{ value_json.battery_power }}"
    },
    "use_mode": {
      "p": "select",
      "unique_id": "solaxhub_inverter_use_mode",
      "name": "Use mode",
      "options": ["self_use", "feed_in_priority", "backup", "manual"],
      "command_topic": "solaxhub/inverter/set/use_mode",
      "value_template": "{{ value_json.use_mode }}"
    }
  }
}
```

(The option values above only show the shape; section 6.4 defines them for this hub.)

Rules:

- component key = state JSON key = the `<key>` in `set/<key>`;
- `unique_id` = `<device id>_<key>` and never changes;
- the hub does **not** set entity ids. Home Assistant derives them from the device name and
  the entity name, and the user is free to rename them;
- entity names are short, in sentence case, without the device name ("Battery power", not
  "Solax battery power");
- every entity carries the right `device_class`, `state_class` and unit, so the energy
  dashboard and long-term statistics work without any customising;
- the hub offers every value that means something to a user. The main ones are enabled; the
  rest have `"enabled_by_default": false`; technical ones have
  `"entity_category": "diagnostic"`;
- an enumeration is a `sensor` with `"device_class": "enum"` and its `options`. Its raw
  `_code` is a diagnostic sensor that is disabled by default;
- a `number` takes its limits from the device's rating or from an option, never from one
  installation; a `select` offers option values that are part of the public interface;
- a `number` or `select` has `command_topic` `P/D/set/<key>` and takes its state from the
  shared state topic, so it is never optimistic. Its state is the setpoint read back from the
  device where the device offers one;
- the README states the minimum Home Assistant version (device-based discovery).

### 5.5 Commands

- The hub connects with a clean session and subscribes to `P/D/set/+` with QoS 1. A command
  sent while the hub was offline is not delivered later.
- A retained message on a command topic is ignored.
- The payload is validated against the range or the option list. An invalid command is
  logged as a warning and changes nothing.
- A command that arrives while the source is offline is rejected and logged, not queued.
- An accepted command is applied, and the result shows up in `P/D/state`.
- Whether a repeated identical command is forwarded is defined per command in the hub's epic,
  because for some it is a keep-alive and for others it wears out flash memory.

### 5.6 Behaviour

- MQTT never blocks the source. Connecting and publishing run in a background service; the
  reading loop only hands over the latest snapshot (newest wins, no growing queue).
- Reconnect with back-off from 1 s to 30 s. After a reconnect: status, discovery,
  availability, state.
- Every output is optional and off by default. The hub runs with any output's section absent.
- TLS is off by default, because a stock broker has no certificate. When a password is sent
  over an unencrypted connection to a host that is not the hub's own machine, the hub logs
  one warning at start. The README shows both layouts: broker on the same host (loopback,
  plain) and broker elsewhere (TLS, for example behind a TLS-terminating proxy).
- One failing output never stops another.
- The build stamps the release version into the hub; that is what `o.sw` reports.
- The hub's dashboard shows MQTT enabled and connected.
- Library: MQTTnet 5.

## 6. This hub

### 6.1 Which inverter, which entities

The hub reads the hybrid register set and recognises two models by serial prefix
(`SolaxHub.Domain/Inverter/Inverter.cs:56-65`): X1-Hybrid-G4 and X3-Hybrid-G4. Everything else
resolves to `Unknown`. The code has been developed against an X1-Hybrid-G4; the three-phase
path exists but is unverified on a real X3.

The hub does not announce an entity for a value the inverter does not deliver. Four
conditions decide, shown in the "Announced when" column of section 6.3:

| Condition | How the hub knows | |
|---|---|---|
| battery | option `InverterOptions:HasBattery`, default `true` | a hybrid can run without a battery; the hub reads no "battery present" register today |
| second PV string | option `InverterOptions:PvStrings`, `1` or `2`, default `2` | cannot be detected: both strings read 0 at night |
| three-phase | the model, from the serial (`Inverter.IsThreePhase`, `Inverter.cs:32`) | per-phase values are only read then (`SolaxHub.Infrastructure/Modbus/InverterRepository.cs:175-182`) |
| control | the model is one of the two recognised Gen4 models | the use-mode codes differ per generation (section 6.4), and a wrong one is written to EEPROM |

On an unrecognised model the hub announces the measurements and the status, but no select and
no number, and it rejects every command. `mdl` is left out. See decision 10f.

The three options live in a new section `InverterOptions` (section 9.1), not in `MqttOptions`,
which is the same in every hub.

### 6.2 Device information

| Field | Value | Source |
|---|---|---|
| `ids` | `["<TopicPrefix>_inverter"]` | options |
| `name` | `Solax inverter` | fixed |
| `mf` | `Solax` | fixed |
| `mdl` | `X1-Hybrid-G4` or `X3-Hybrid-G4`; left out for an unrecognised model | `Inverter.Type` (`Inverter.cs:56-65`) |
| `sn` | the serial number, trimmed | `Inverter.SerialNumber`, 14 ASCII bytes (`InverterRepository.cs:19-21`); whether it carries padding is unverified |
| `o.name`, `o.url` | `SolaxHub`, `https://github.com/thomasgodon/SolaxHub` | fixed |
| `o.sw` | the release version | stamped by the build (decision 10g) |

Serial and model are known only after the first successful poll, so discovery waits for it.
The hub reads no firmware version from the inverter.

### 6.3 Entities

One table of everything the hub offers. The key is the state JSON key, the discovery
component key and the last part of the `unique_id`.

"Source" is a property of the `Inverter` aggregate (`Inverter.cs:12-29` and the `*State.cs`
records beside it). The domain keeps raw register units; the scaling below is the one the
dashboard handler uses today
(`SolaxHub.Infrastructure/Dashboard/Notifications/InverterDataRefreshedDashboardHandler.cs:67-100`)
and should be shared with it, not written twice.

Abbreviations: `meas` = `measurement`, `tot_inc` = `total_increasing`, `diag` =
`entity_category: diagnostic`. Announced when: `always`, `battery`, `pv2`, `1ph`, `3ph`,
`control` (section 6.1).

**Enabled by default**

| Key | Platform | Name | Unit | Device class | State class | Category | Source | Conversion and rounding | Announced when |
|---|---|---|---|---|---|---|---|---|---|
| `pv_power` | sensor | PV power | W | power | meas | | `Solar.Power1 + Solar.Power2` | none, whole W | always |
| `pv_power1` | sensor | PV 1 power | W | power | meas | | `Solar.Power1` | none | always |
| `pv_power2` | sensor | PV 2 power | W | power | meas | | `Solar.Power2` | none | pv2 |
| `battery_power` | sensor | Battery power | W | power | meas | | `Battery.Power` | none; the inverter's own sign, see decision 10d | battery |
| `battery_capacity` | sensor | Battery state of charge | % | battery | meas | | `Battery.Capacity` | none, 0 to 100 | battery |
| `house_load` | sensor | House load | W | power | meas | | `HouseLoad` (= `InverterPower` − `Grid.FeedInPower`) | none | always |
| `inverter_power` | sensor | Inverter power | W | power | meas | | `InverterPower` | none | always |
| `feed_in_power` | sensor | Feed-in power | W | power | meas | | `Grid.FeedInPower` | none; positive = export, negative = import | always |
| `solar_energy_today` | sensor | Solar energy today | kWh | energy | tot_inc | | `Solar.EnergyToday` | none; 0.1 kWh steps | always |
| `solar_energy_total` | sensor | Solar energy total | kWh | energy | tot_inc | | `Solar.EnergyTotal` | none; 0.1 kWh steps | always |
| `battery_output_energy_today` | sensor | Battery discharge energy today | kWh | energy | tot_inc | | `Battery.OutputToday` | none; 0.1 kWh steps | battery |
| `battery_input_energy_today` | sensor | Battery charge energy today | kWh | energy | tot_inc | | `Battery.InputToday` | none; 0.1 kWh steps | battery |
| `battery_output_energy_total` | sensor | Battery discharge energy total | kWh | energy | tot_inc | | `Battery.OutputTotal` | none; 0.1 kWh steps | battery |
| `battery_input_energy_total` | sensor | Battery charge energy total | kWh | energy | tot_inc | | `Battery.InputTotal` | none; 0.1 kWh steps | battery |
| `feed_in_energy_total` | sensor | Feed-in energy total | kWh | energy | tot_inc | | `Grid.FeedInEnergy` | none; 0.01 kWh steps | always |
| `consume_energy_total` | sensor | Grid consumption energy total | kWh | energy | tot_inc | | `Grid.ConsumeEnergy` | none; 0.01 kWh steps | always |
| `inverter_status` | sensor | Inverter status | | enum | | | `Status` | text, section 6.4 | always |
| `power_control_mode` | select | Power control mode | | | | | `PowerControlMode`, read back | text, section 6.4 | control |
| `power_control_power_target` | number | Power control target | W | power | | | `IPowerControlStateService` (held by the hub) | whole W; `null` until commanded (decision 10e) | control |
| `use_mode` | select | Use mode | | | | | `UseMode`, read back | text, section 6.4 | control |

**Disabled by default**

| Key | Platform | Name | Unit | Device class | State class | Category | Source | Conversion and rounding | Announced when |
|---|---|---|---|---|---|---|---|---|---|
| `pv_voltage1`, `pv_voltage2` | sensor | PV 1 voltage, PV 2 voltage | V | voltage | meas | | `Solar.Voltage1`, `Voltage2` | ÷ 10, 1 decimal | always, pv2 |
| `pv_current1`, `pv_current2` | sensor | PV 1 current, PV 2 current | A | current | meas | | `Solar.Current1`, `Current2` | ÷ 10, 1 decimal | always, pv2 |
| `battery_voltage` | sensor | Battery voltage | V | voltage | meas | | `Battery.Voltage` | ÷ 10, 1 decimal | battery |
| `battery_current` | sensor | Battery current | A | current | meas | | `Battery.Current` | ÷ 10, 1 decimal; same sign as `battery_power` | battery |
| `battery_temperature` | sensor | Battery temperature | °C | temperature | meas | diag | `Battery.Temperature` | ÷ 10, 1 decimal | battery |
| `grid_voltage` | sensor | Grid voltage | V | voltage | meas | | `InverterVoltage` | none, whole V | 1ph |
| `grid_current` | sensor | Grid current | A | current | meas | | `Grid.Current` | ÷ 10, 1 decimal | 1ph |
| `grid_frequency` | sensor | Grid frequency | Hz | frequency | meas | | `Grid.Frequency` | ÷ 100, 2 decimals | always |
| `grid_current_l1`, `_l2`, `_l3` | sensor | Grid current L1, L2, L3 | A | current | meas | | `Grid.PhaseR`, `PhaseS`, `PhaseT` `.Current` | ÷ 10, 1 decimal | 3ph |
| `grid_power_l1`, `_l2`, `_l3` | sensor | Grid power L1, L2, L3 | W | power | meas | | `Grid.PhaseR`, `PhaseS`, `PhaseT` `.Power` | none | 3ph |
| `eps_voltage` | sensor | EPS voltage | V | voltage | meas | | `Eps.Voltage` | ÷ 10, 1 decimal; `null` without backup output | always |
| `eps_current` | sensor | EPS current | A | current | meas | | `Eps.Current` | ÷ 10, 1 decimal; `null` without backup output | always |
| `eps_power` | sensor | EPS power | VA | apparent_power | meas | | `Eps.Power` | none; `null` without backup output | always |
| `eps_frequency` | sensor | EPS frequency | Hz | frequency | meas | | `Eps.Frequency` | ÷ 100, 2 decimals; `null` without backup output | always |
| `inverter_temperature` | sensor | Inverter temperature | °C | temperature | meas | diag | `InverterTemperature` | none, whole °C | always |
| `radiator_temperature` | sensor | Radiator temperature | °C | temperature | meas | diag | `RadiatorTemperature` | none, whole °C | always |
| `lock_state` | sensor | Lock state | | enum | | diag | `LockState` | text, section 6.4 | always |
| `has_fault` | binary_sensor | Fault | | problem | | diag | `Faults.HasFault` | on when `true` | always |
| `inverter_fault_code` | sensor | Inverter fault code | | | | diag | `Faults.InverterFault` | raw integer, bits not decoded | always |
| `charger_fault_code` | sensor | Charger fault code | | | | diag | `Faults.ChargerFault` | raw integer | always |
| `manager_fault_code` | sensor | Manager fault code | | | | diag | `Faults.ManagerFault` | raw integer | always |
| `bms_warning_code` | sensor | BMS warning code | | | | diag | `Faults.BmsWarning` | raw integer | battery |
| `inverter_status_code` | sensor | Inverter status code | | | | diag | `Status` | raw register value, section 6.4 | always |
| `lock_state_code` | sensor | Lock state code | | | | diag | raw lock-state register | raw register value | always |
| `use_mode_code` | sensor | Use mode code | | | | diag | raw use-mode register | raw register value | always |
| `power_control_mode_code` | sensor | Power control mode code | | | | diag | `PowerControlMode` | raw register value | always |

Notes:

- **Energy sensors.** The domain holds kWh, already rounded to the register's resolution
  (`InverterRepository.cs:96-143`); MQTT publishes that value. The "today" counters fall back
  to 0 at midnight, which is what `total_increasing` is for.
- **`house_load` and `feed_in_power`** depend on the inverter's grid meter or CT. Without one
  they are not meaningful. The hub cannot tell; the README says so.
- **`eps_*`** are `null` when voltage, current and power are all 0, as the dashboard does
  (handler `:137-149`).
- **Three-phase.** `grid_voltage` and `grid_current` are the single-phase registers. Per-phase
  voltage is not read today, so a three-phase inverter gets per-phase current and power only.
- **Nothing ticks.** The hub reads no clock or uptime, so every key above belongs in the state
  JSON.
- **`has_fault`** is true when any of the four codes is non-zero, including the BMS warning
  (`SolaxHub.Domain/Inverter/FaultState.cs:12`). Whether a healthy system ever reports a
  non-zero warning is unverified, which is why it is disabled by default.

### 6.4 Enumerations

Text values are lower-case `snake_case` forms of Solax's own terms. `<name>_code` is the
**value of the inverter's register**, not a number the hub invents: it is what Solax's
protocol documents, the inverter's own display and other tools use, so a user can look it up.
See decision 10h for what that means for the code.

A register value without a text gives `null` in `<name>` and the number in `<name>_code`.

**`inverter_status`** (input register `0x0009`; names from
`SolaxHub.Domain/Inverter/InverterStatus.cs:3-19`)

| Code | Value | | Code | Value |
|---|---|---|---|---|
| 0 | `wait` | | 7 | `eps` |
| 1 | `check` | | 8 | `self_test` |
| 2 | `normal` | | 9 | `idle` |
| 3 | `fault` | | 10 | `standby` |
| 4 | `permanent_fault` | | 11 | `pv_wake_up_bat` |
| 5 | `update` | | 12 | `gen_check` |
| 6 | `eps_check` | | 13 | `gen_run` |

**`lock_state`** (input register `0x0054`)

| Code | Value |
|---|---|
| 0 | `locked` |
| 1 | `unlocked` |
| 2 | `unlocked_advanced` |

The hub unlocks the inverter by itself on every connect
(`SolaxHub/Workers/InverterPollingWorker.cs:65-69`). The lock state is not a command.

**`use_mode`** (read: input register `0x008B`; write: holding register `0x001F`; Gen4 codes
per `thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/use-modes.md:61-72`)

| Code | Value | Offered as an option |
|---|---|---|
| 0 | `self_use` | yes |
| 1 | `feed_in_priority` | yes |
| 2 | `backup` | yes |
| 3 | `manual` | yes |
| 4, 5 | none (`null`): peak shaving and smart schedule per the same reference | no, see decision 10c |

**`power_control_mode`** (read: input register `0x0100`; write: block at `0x007C`; names per
`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/vpp.md:9-22`)

| Code | Value | Offered as an option |
|---|---|---|
| 0 | `disabled` | yes |
| 1 | `power_control` | yes; uses the power target |
| 5 | `push_power_zero` | yes |
| 6 | `self_consume_charge_discharge` | yes |
| 7 | `self_consume_charge_only` | yes |
| 12 | `max_output` | only if decision 10b confirms it |
| 2, 3, 4, 8, 9, 11 | none (`null`) | no: these modes need parameters the hub does not write (`InverterRepository.cs:235-260`) |

### 6.5 Commands

Topic: `<TopicPrefix>/inverter/set/<key>`. Announced and accepted only under the `control`
condition of section 6.1.

| Key | Platform | Payload | Validation | How applied | Identical repeat | State |
|---|---|---|---|---|---|---|
| `power_control_mode` | select | an option value of section 6.4 | exactly one of the offered values | remember the mode; enqueue `SetPowerControlCommand(mode, held target or 0)` | **always forwarded** | read back from the inverter (`InverterRepository.cs:145-147`) |
| `power_control_power_target` | number, min `-M`, max `+M`, step 1, W | a number | within `-M` to `+M`; rounded to whole W | remember the target; enqueue `SetPowerControlCommand(held mode, target)` | **always forwarded** | the value the hub holds. This repo's register reference lists no read-back for the target |
| `use_mode` | select | an option value of section 6.4 | exactly one of the offered values | enqueue `SetInverterUseModeCommand` | **not forwarded**: written only when it differs from the value read back | read back from the inverter (`InverterRepository.cs:132-134`) |

`M` is the option `InverterOptions:PowerControlMaxPower`. An option and not the inverter's
rating, for three reasons: the hub reads no rated power today and this repo's register
reference lists no register for it; guessing it from the serial prefix would be unverified;
and the limit that matters is often the grid connection, not the inverter. The default is
30000 W, the range of the protocol
(`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/vpp.md:204`); the README tells the user to set it to
the inverter's rating or lower. See decision 10f.

The power target is the grid port power in `power_control` mode: **positive = import from the
grid, negative = export** (`InverterRepository.cs:240-249`). In the other modes the inverter
does not use it; the hub keeps it and sends 0.

All three follow the path that exists: enqueue on `IInverterCommandQueue`, execute on the poll
thread after the next successful refresh (`InverterPollingWorker.cs:46-48, 59-63`). The MQTT
thread never talks Modbus. A command shows up in the state topic one or two polls later.

Rules from the contract that matter here:

- a retained command is ignored;
- a command while `<TopicPrefix>/inverter/availability` is `offline` is rejected and logged.
  The command queue is unbounded and is only drained after a successful poll
  (`SolaxHub.Infrastructure/Inverter/InverterCommandQueue.cs:8-9`), so without this rule the
  keep-alive repeats of section 6.6 would pile up while the inverter is unreachable and be
  replayed in a burst;
- the session is clean, so nothing is delivered late after a reconnect.

**Why the use mode is different.** The use-mode register is stored in EEPROM
(`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/use-modes.md:144`: about 100,000 write cycles, a few
writes a day at most). So the hub compares with the value read back and writes only on a
difference. No use-mode write happens before the first successful poll. This comparison needs
the mapping of decision 10c to be the same in both directions.

### 6.6 Remote control keep-alive

This is a feature and is documented in the README as one.

Power control is a dead man's switch. Every power control command makes the hub write the
complete command block to the inverter with a 60 s execution time and a 90 s watchdog:

```csharp
const ushort defaultDuration = 60;
const ushort waitTimeout = 90; // watchdog: inverter exits VPP if no new command arrives within this many seconds
```

(`InverterRepository.cs:237-238`.) These writes are not stored in EEPROM
(`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/vpp.md:3`), so repeating them costs nothing.

What a controller must do:

- to hold a mode other than `disabled`, publish to `set/power_control_mode` (or to
  `set/power_control_power_target`) **at least every 30 s**. Each message, also an identical
  one, is one write to the inverter and restarts both timers;
- to end remote control at once, publish `disabled`.

What happens when the controller stops, for whatever reason (it crashed, the broker is down,
the network is gone, the hub is down): no command reaches the inverter any more, and the
inverter leaves remote control by itself, **at most 90 s after the last command**, and goes
back to its use mode. The read-back in `power_control_mode` shows it.

The hub never repeats a command by itself. If it did, the inverter would stay in a mode after
the controller that asked for it is gone.

Unverified on a real inverter: whether the mode ends after the 60 s execution time or after
the 90 s watchdog, and what the mode register reads afterwards. With a repeat every 30 s or
faster it does not matter. Story 5 checks it once.

For Home Assistant users the README gives an automation that publishes the mode on a time
pattern. Whether selecting an option that is already selected makes Home Assistant publish it
again is unverified; `mqtt.publish` to the command topic always does.

### 6.7 Source availability

`<TopicPrefix>/inverter/availability`:

- `online` after the first successful poll;
- `offline` when 10 s pass without a successful poll;
- `online` again on the next successful poll.

Today a failed poll publishes nothing: the worker logs a warning and tries again
(`InverterPollingWorker.cs:50-53`), no notification goes out, and every output keeps its last
values. So the 10 s timer lives in the MQTT background service, not in the notification
handler, which is not called when a poll fails.

While the source is offline no state is published and commands are rejected. The retained
state stays as it was; Home Assistant shows the entities as `unavailable`, because both
availability topics must say `online`.

One poll is about 45 Modbus requests in a row, each with a 10 s read timeout
(`SolaxHub.Infrastructure/Modbus/Client/SolaxModbusClient.cs:24`). A single hanging request is
enough to reach the 10 s limit. That is accepted: the data is stale then.

## 7. Current state and what must change

| Today | Evidence | What must change |
|---|---|---|
| No MQTT at all: no package, no code | `SolaxHub.Infrastructure/SolaxHub.Infrastructure.csproj:9-19` | add MQTTnet 5 and a `Mqtt` folder in Infrastructure |
| An output is a MediatR handler for `InverterDataRefreshed`, found by assembly scan, that returns early when its `Enabled` option is false. There is no output interface | `SolaxHub.Infrastructure/Knx/Notifications/InverterDataRefreshedKnxHandler.cs:26-33`, `SolaxHub.Infrastructure/DependencyInjection.cs:20` | follow the same pattern: `InverterDataRefreshedMqttHandler` |
| Handlers run one after the other on the poll thread (no notification publisher is configured, so MediatR's default applies; not checked against the MediatR 14.3.0 source). A handler that throws ends the cycle: the handlers after it do not run and the command queue is not drained | `SolaxHub.Application/DependencyInjection.cs:14`, `InverterPollingWorker.cs:45-53` | one failing output must not stop another (story 1) |
| The notification carries the live, mutable `Inverter` aggregate | `Inverter.cs:34-54` | the MQTT handler builds an immutable state object on the poll thread and hands that over |
| Commands are queued and executed on the poll thread after a successful refresh. The queue is unbounded | `InverterCommandQueue.cs:8-9`, `InverterPollingWorker.cs:46-48` | reuse it; reject commands while the source is offline |
| The KNX client drops a write that is identical to the previous one on the same group address, for ever | `SolaxHub.Infrastructure/Knx/Client/KnxClient.cs:119-124, 134-144` | not copied to MQTT; decision 10a for KNX itself |
| Use-mode read and write use different numberings | `InverterRepository.cs:223-227, 279-286` | decision 10c |
| The enums do not hold the register values: the status has 100 added, the lock state holds the unlock passwords, the use mode is renumbered and collapses unknown values | `InverterRepository.cs:67-70, 272-286`, `SolaxHub.Domain/Inverter/LockState.cs:3-8` | decision 10h |
| Mode and target are held in memory and start at Disabled / 0 after a restart | `SolaxHub.Application/PowerControl/PowerControlStateService.cs:7-8` | decision 10e |
| A failed poll publishes nothing; there is no "inverter offline" signal | `InverterPollingWorker.cs:50-53` | section 6.7 |
| The hub cannot run without the `KnxOptions` section: the group-address dictionaries are `null` then, and the KNX value buffer, which the KNX handler needs on every notification, reads `.Count` on one. Found by reading the code, not by running it | `SolaxHub.Infrastructure/Knx/Options/KnxOptions.cs:13-14`, `SolaxHub.Infrastructure/Knx/Services/KnxValueBufferService.cs:50` | default the dictionaries to empty (story 1) |
| All outputs are already off by default, except the dashboard in `appsettings.json` | `KnxOptions.cs:5`, `SolaxHub/appsettings.json:13-16, 24, 31` | nothing |
| The dashboard shows Modbus, KNX and UDP | `SolaxHub.Application/Dashboard/DashboardSnapshot.cs:113-134`, `SolaxHub/wwwroot/index.html:177-179, 307-312` | add MQTT |
| The build stamps no version | `SolaxHub/SolaxHub.csproj`, `Dockerfile:18` | decision 10g |
| No compose file in the repo; the README has `docker run` examples only | `README.md:187-215` | add a compose example |
| README says power control is "re-sent every poll cycle". It is sent once since commit `92f8577` | `README.md:102-103, 153` | correct it; describe the keep-alive |
| README and `CLAUDE.md` describe an Azure IoT Hub output. There is no such code | `README.md:3, 191`, `CLAUDE.md:29-62` | remove |
| `CLAUDE.md`'s architecture section describes an older code base (.NET 9, one project, `SolaxDataArrivedNotification`, `KnxReceiverWorker`) | `CLAUDE.md:29-62` | rewrite that section |
| The comments disagree about the sign of the battery power | decision 10d | correct them |
| No tests for the KNX write handler, the UDP handler, the command queue or the polling worker | `SolaxHub.Integration.Tests/` | the command rules get tests (story 5) |

## 8. Stories

In build order. Each one can be merged on its own; MQTT stays off by default, so merging early
changes nothing for a running hub.

Type and file names are suggestions that follow the existing layout
(`SolaxHub.Infrastructure/<Output>/{Options,Client,Workers,Notifications,Services}`).

Rule for all tests: **no real broker.** The MQTT client sits behind an interface of our own
(story 2) and is mocked, in the style of `SolaxHub.Integration.Tests/Fixtures/SolaxHubFixture.cs`
(real DI, `ReplaceWithMock<T>()`). Builders, policies and validation are pure classes and are
tested directly, as `KnxValueBufferServiceTests` does. Time comes from `TimeProvider`, so
tests do not sleep.

### Story 1: outputs are independent and optional

**Goal.** One failing output never stops another, and the hub runs with any output's section
absent. Both are contract rules for the whole hub and are worth having before MQTT arrives.

**What changes.**

- a notification publisher that runs every handler inside its own try/catch and logs a
  failure, registered where MediatR is set up (`SolaxHub.Application/DependencyInjection.cs:14`,
  `SolaxHub.Infrastructure/DependencyInjection.cs:20`). MediatR lets you plug in a publisher;
  check the exact API of 14.3.0, and what happens with two `AddMediatR` calls;
- `KnxOptions.cs:13-14` and `SolaxHub.Infrastructure/Udp/Options/UdpOptions.cs:7`: the
  dictionaries default to empty.

**Acceptance.**

- A handler that throws is logged with its name; the other handlers still run; the command
  queue is still drained in that cycle.
- The hub starts and polls with the `KnxOptions`, `UdpOptions`, `DashboardOptions` and
  `MqttOptions` sections removed from the configuration.

**Tests.** A fixture with an extra handler that always throws: the dashboard broadcaster still
receives the snapshot. A fixture built from a configuration without the optional sections:
publishing `InverterDataRefreshed` does not throw.

### Story 2: MQTT client as a background service

**Goal.** The hub connects to the broker, says it is alive, and reconnects by itself, without
ever touching the poll loop.

**What changes.**

- `SolaxHub.Infrastructure/SolaxHub.Infrastructure.csproj`: package `MQTTnet` 5.x.
- new `SolaxHub.Infrastructure/Mqtt/Options/MqttOptions.cs` (section 5.2; `TopicPrefix`
  defaults to `solaxhub`, `ClientId` to the topic prefix, `Port` to 1883 or 8883 depending
  on `UseTls`, so `Port` is nullable in the class).
- new `Mqtt/Client/IMqttBrokerClient.cs` and its MQTTnet implementation: `IsConnected`,
  connect (clean session, last will, TLS settings), publish (topic, payload, QoS, retain),
  subscribe, a message callback that also passes the retain flag. Nothing else in the code
  base references MQTTnet.
- a small pure function "is this host the hub's own machine": `localhost`, a loopback
  address or `host.docker.internal` (the same rule in every hub, from the shared contract).
  Nothing else counts, because the hub cannot know more. A broker that runs as another
  container on the same machine and is reached by its compose service name gets the warning
  below too; the README says that it can be ignored in that layout.
- new `Mqtt/Services/IMqttOutbox.cs`: a slot for one state object, newest wins.
- new `Mqtt/Workers/MqttWorker.cs` (`BackgroundService`): connect, publish
  `<TopicPrefix>/status`, reconnect loop.
- `SolaxHub.Infrastructure/DependencyInjection.cs`: bind the options; register the worker
  only when enabled, as is done for KNX (`:33-38`).
- `SolaxHub/appsettings.json`: an `MqttOptions` block with the defaults, `Enabled: false`.

To my knowledge MQTTnet 5 no longer ships a managed client, so the reconnect loop is our own.
Check the MQTTnet documentation before starting.

**Acceptance.**

- `Enabled` false, or the section absent: no worker, no connection attempt, no error.
- `Enabled` true without `Host`: one error in the log; the hub runs without MQTT.
- On connect: clean session; last will `<TopicPrefix>/status` = `offline` (QoS 1, retained);
  then `online` (QoS 1, retained). On a clean shutdown the hub publishes `offline` itself.
- `Port` not set: 1883 without TLS, 8883 with TLS. A `Port` that is set always wins.
- TLS, when `UseTls` is on:
  - the broker's certificate is checked against the system's trusted CAs, including the host
    name;
  - with `CaCertificatePath`, a certificate issued by that CA is accepted too. A path that
    does not exist or cannot be read is one clear error, and the hub runs without MQTT;
  - a certificate that fails the check ends the connection attempt with a log line that says
    why; the hub keeps retrying with the back-off;
  - `AllowUntrustedCertificates` skips the check. The hub logs one warning at start that the
    broker's identity is not verified.
- Without TLS, with a password, and a `Host` that is not the hub's own machine (`localhost`,
  a loopback address, `host.docker.internal`): one warning at start that the password travels
  unencrypted. No warning without a password, with TLS, or on the own machine. It is logged
  once, not on every reconnect.
- Broker unreachable at start or lost later: retries after 1, 2, 4, … up to 30 s; the poll
  loop and the other outputs carry on at their normal pace.
- The password appears in no log line at any level.

**Tests.** Options binding and defaults: `ClientId` follows `TopicPrefix`; the port for the
four combinations of `UseTls` and an explicit `Port`. The connection settings the worker hands
to the mocked client: TLS on or off, the CA path, the "skip the check" flag only when
`AllowUntrustedCertificates` is true. The "own machine" function as a `[Theory]`
(`localhost`, `127.0.0.1`, `::1`, a LAN address, a host name). The plain-password warning as a
`[Theory]` over password, TLS and host, and that it is logged once across reconnects. A CA
path that does not exist → one error, no connection attempt. The back-off sequence (a pure
function). The worker with a mocked client: connect → `online` published, with the right will
and a clean session; a failing connect → next attempt after the back-off; a publish that
throws → reconnect, no exception escapes; no `Host` → one error, no attempt. The outbox: two
objects put in, one taken out, and it is the newer.

The certificate check itself is MQTTnet's and the platform's; it is not unit-tested here. Try
it once by hand against a broker with a certificate from a private CA: accepted with
`CaCertificatePath`, refused without.

### Story 3: the state topic and source availability

**Goal.** `<TopicPrefix>/inverter/state` and `<TopicPrefix>/inverter/availability` carry the
inverter's values.

**Before starting:** decisions 10d, 10f and 10h.

**What changes.**

- the raw register values for use mode and lock state reach the domain
  (`SolaxHub.Domain/Inverter/InverterSnapshot.cs`, `Inverter.cs`,
  `InverterRepository.cs:128-134`), per decision 10h.
- new options class for `InverterOptions` (`HasBattery`, `PvStrings`,
  `PowerControlMaxPower`).
- new `Mqtt/State/MqttEntityCatalog.cs`: one table of all entities of section 6.3 (key,
  platform, name, unit, classes, enabled by default, category, "announced when", value
  getter, options, limits). The state builder, discovery (story 4) and command validation
  (story 5) all read this table, so a key cannot exist in one and be missing in another.
- new `Mqtt/State/MqttStateBuilder.cs`: `Inverter` + power control state + options → the
  flat JSON.
- new `Mqtt/Notifications/InverterDataRefreshedMqttHandler.cs`: returns early when disabled;
  builds the state; puts it in the outbox; records "poll succeeded now".
- new `Mqtt/State/MqttPublishPolicy.cs`.
- `MqttWorker`: takes from the outbox, applies the policy, publishes (QoS 0, retained); runs
  the 10 s availability timer of section 6.7.
- the unit scaling moves out of `InverterDataRefreshedDashboardHandler.cs:67-100` into
  something both handlers use.

The power values change on almost every poll, so expect about one state message per second.

**Acceptance.**

- The JSON has exactly the keys of section 6.3 whose "announced when" condition holds, in
  `snake_case`, numbers as numbers, in the units and with the rounding of that table.
- Every enumeration appears as text and as `_code`; the code is the register value; a value
  without a text gives `null` text and the number in the code.
- `eps_*` are `null` without backup output; `power_control_power_target` follows decision
  10e.
- No battery keys with `HasBattery` false; no `*2` keys with `PvStrings` 1; per-phase keys
  only on a three-phase model.
- No state is published before the first successful poll, and none while the source is
  offline.
- Publish on change, at most once per `MinPublishInterval`, at least once per
  `HeartbeatInterval`.
- Availability as in section 6.7.
- A handler call takes no network time.

**Tests.** The builder: an `Inverter` refreshed from a hand-made `InverterSnapshot` gives the
exact expected JSON; one test per capability (no battery, one string, three-phase,
unrecognised model); one for the `null` cases. The enumeration tables of section 6.4 in both
directions. The policy with a fake `TimeProvider`: unchanged JSON → nothing until the
heartbeat; changes faster than the minimum interval → one message per interval, and it is the
newest; source offline → nothing. Availability: no poll for 10 s → `offline`; next poll →
`online`. Through the fixture: publishing `InverterDataRefreshed` with MQTT enabled fills the
outbox, with MQTT disabled it stays empty (the pattern of
`SolaxHub.Integration.Tests/Dashboard/DashboardSnapshotTests.cs`).

### Story 4: Home Assistant discovery

**Goal.** Home Assistant creates the device and its entities by itself, correct without any
customising.

**What changes.**

- new `Mqtt/Discovery/MqttDiscoveryBuilder.cs`: catalogue + options + serial and model + the
  hub's version → the device discovery JSON of section 5.4.
- `MqttWorker`: subscribe to `<DiscoveryPrefix>/status`; send discovery after connecting once
  the first reading is in, and again 1 to 5 s (random) after `online` arrives there; after
  each discovery republish status, availability and state.

**Acceptance.**

- One message on `<DiscoveryPrefix>/device/<TopicPrefix>_inverter/config`, QoS 1, not
  retained.
- Device information as in section 6.2. `o.sw` is the hub's version.
- Exactly the entities of section 6.3 whose condition holds, with the names, units, classes,
  default enablement and categories of that table.
- `unique_id` = `<TopicPrefix>_inverter_<key>`. No `object_id`, no `default_entity_id`.
- `inverter_status` and `lock_state` are sensors with `device_class` `enum` and the option
  lists of section 6.4. The `_code` sensors are diagnostic and disabled.
- The selects list exactly the offered option values; the number has min `-M`, max `+M`,
  step 1, unit W; all three have `command_topic` `<TopicPrefix>/inverter/set/<key>` and read
  their state from the state topic.
- On an unrecognised model: no select, no number, no `mdl`.
- `DiscoveryEnabled` false: no discovery; state and availability are still published.
- A second instance with another `TopicPrefix` gives a second device, with no id in common.
- In Home Assistant (manual check): the device appears with sensible entity names; the
  energy dashboard accepts the energy sensors; restarting Home Assistant brings the entities
  back within seconds; a `null` use mode shows as `unknown`.

**Tests.** The builder output against expected JSON for one sensor, one enum sensor, one
select, the number, one diagnostic and one disabled entity. Capabilities: the entity set for
no battery, one string, three-phase, unrecognised model. A changed `TopicPrefix` changes the
device id, the unique ids and every topic. With a mocked client and a fake delay: the birth
message → discovery, then status, availability, state, in that order; no first reading yet →
no discovery.

### Story 5: commands

**Goal.** A controller sets the power control mode, the power target and the use mode over
MQTT, with the rules of sections 6.5 and 6.6.

**Before starting:** decisions 10a, 10b, 10c and 10e.

**What changes.**

- new `Mqtt/Commands/MqttCommandHandler.cs`: topic → key; validate against the catalogue;
  apply.
- `MqttWorker`: subscribe to `<TopicPrefix>/inverter/set/+` (QoS 1) after every connect; pass
  each message with its retain flag to the handler.
- `InverterRepository.cs:223-227, 279-286`: one pair of mapping functions for the use mode,
  so that write is the inverse of read (decision 10c).
- `SolaxHub.Application/PowerControl/IPowerControlStateService.cs` and its implementation:
  mode and target can be "not set yet" (decision 10e).
- if decision 10a says so: the command rules move into one service that the MQTT handler,
  the KNX handler (`SolaxHub.Infrastructure/Knx/Requests/Handlers/KnxWriteValueRequestHandler.cs:47-67`)
  and the console (`SolaxHub/Workers/ConsoleCommandWorker.cs:43-98`) all call.

**Acceptance.**

- A retained message is ignored. An unknown key, a value that is not an offered option, a
  non-number, or a number outside `-M` to `+M` is logged as a warning and changes nothing.
- A command while the source is offline is rejected and logged; nothing is queued.
- `power_control_mode`: each accepted message leads to exactly one `SetPowerControlAsync`
  call, also when it repeats the previous one. Ten identical messages → ten calls.
- `power_control_power_target`: the same, and the new value is in the state topic after the
  next poll.
- `use_mode`: equal to the value read back → no write; different → one `SetUseModeAsync`. No
  write before the first successful poll.
- For each use mode, the value written is the value that reads back as the same mode.
- The MQTT callback returns without waiting for Modbus.
- Nothing in the hub sends a power control command on a timer.
- On a real inverter:
  - publish a mode every 10 s → the read-back stays on that mode for several minutes;
  - stop publishing → the read-back leaves that mode within 90 s. Note after how many
    seconds, and what the mode register reads then;
  - each offered option value is accepted and read back as itself (this settles 10b and 10c).

**Tests.** A `[Theory]` over payloads for the validation rules. The repeat rules through the
fixture: send messages to the handler, drain the real `IInverterCommandQueue` in the test, and
verify the calls on the mocked `IInverterRepository` (the fixture already replaces it,
`SolaxHubFixture.cs:31`). Source offline → no call. Option value ↔ code in both directions.
The use-mode round trip for all four values.

### Story 6: dashboard

**Goal.** The dashboard shows MQTT enabled and connected.

**What changes.** `SolaxHub.Application/Dashboard/DashboardSnapshot.cs:113-134` (a
`MqttConnectionDto` with `Enabled` and `Connected`),
`InverterDataRefreshedDashboardHandler.cs:110-115`, `SolaxHub/wwwroot/index.html:177-179`
and `:307-312`.

**Acceptance.** A fourth pill "MQTT": disabled / connected / disconnected, following the KNX
pill.

**Tests.** `DashboardSnapshotTests`: the snapshot JSON contains `"mqtt"` with both fields.

This story depends only on story 2 and may be done right after it.

> **Note, 2026-12-23: replaced.** The connection state no longer travels in the snapshot, and
> the pills changed. A snapshot is only published after a successful poll, so the pills froze on
> their last value (usually "connected") when the inverter stopped answering. Now:
>
> - `GET /api/status` serves the source (Modbus) and every **enabled** output, built when asked
>   for; the page polls it every 3 s. `ConnectionsDto` and its records are gone from
>   `DashboardSnapshot`; the status types are in `SolaxHub.Application/Status/` (`ISourceStatus`,
>   `IOutputStatus`, `HubStatus`), one `IOutputStatus` per output in Infrastructure.
> - An output that is switched off has no pill. A connected one has a normal pill; an enabled
>   one that is not connected has the same pill greyed, with "connecting…" or, without a host,
>   "not configured". UDP, which has no connection, is "on". No pill is red.
> - "Modbus connected" means that the most recent poll was answered, not the Modbus library's
>   own flag.
> - Tests: `HubStatusTests`; `DashboardSnapshotTests` now checks that the snapshot holds no
>   connection state.
>
> The file and line references above describe the code as it was when this story was written.

### Story 7: documentation, examples, version, release

**Goal.** Someone who has never seen this hub can run it with MQTT from the README alone.

**What changes.**

- `README.md`, a section "MQTT and Home Assistant" with:
  - the options of sections 9.1 and 9.2;
  - the two layouts of section 9.3, each with its compose example: broker on the same
    machine over loopback without TLS, and broker elsewhere with TLS (for example behind a
    TLS-terminating reverse proxy). With them: when to use `CaCertificatePath`, why
    `AllowUntrustedCertificates` is the last resort, and what the plain-password warning
    means;
  - the topics, with QoS and retain;
  - every JSON key with its unit and meaning, and the sign conventions in one table (battery
    power, feed-in power, power target);
  - the option values and codes of section 6.4;
  - the commands and the keep-alive of section 6.6, with an example automation;
  - what makes the entities `unavailable`;
  - the minimum Home Assistant version for device-based discovery (**to be looked up**);
  - the statement that topics, keys, option values and unique ids are a public interface and
    only change with a major version;
  - the warning that a development instance must use its own `TopicPrefix`;
  - a short note "Coming from the KNX output" (section 11).
- `README.md`, the corrections listed in section 7; KNX and UDP described as optional outputs.
- `CLAUDE.md`: the architecture section rewritten for the code as it is, with MQTT; the rule
  about the public interface; the rule about the development prefix.
- new `compose.local-broker.example.yaml` and `compose.remote-broker.example.yaml`, and a
  broker ACL example (sections 9.3 and 9.4).
- the version: `Dockerfile:18` and `.github/workflows/ci.yml` pass the release tag into
  `dotnet publish` (decision 10g).
- the wrong comments about the battery power sign (decision 10d).
- a GitHub release from `main` with a `v*` tag; the workflow publishes `:latest`,
  `:<version>` and `:<major>.<minor>` (`.github/workflows/ci.yml:93-98`).

Note: a commit that only touches `*.md` or `docs/**` does not start the workflow
(`ci.yml:12-16`). The release does.

**Acceptance.** A hub started from either compose example with only the Modbus and MQTT
settings filled in appears in Home Assistant. With the ACL example in place the hub works, and
its user cannot publish outside its own topics. `o.sw` in the discovery message equals the
release tag. Every key in the catalogue is in the README (a test can compare the two).

**Tests.** The README key list against the catalogue.

## 9. Configuration

### 9.1 `MqttOptions`

| Environment variable | Default | Meaning |
|---|---|---|
| `MqttOptions__Enabled` | `false` | switch for the whole MQTT output. **Changed after this epic was built: the default is now `true`** (MQTT is the hub's default output); where this document says MQTT is off by default, the README is right |
| `MqttOptions__Host` | none | broker host; required when enabled. Since the default changed: without it, one warning (not an error) and no MQTT |
| `MqttOptions__Port` | `1883`, or `8883` when `UseTls` is on | |
| `MqttOptions__Username`, `MqttOptions__Password` | none | the password is never logged |
| `MqttOptions__UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `MqttOptions__CaCertificatePath` | none | a private CA to trust, for brokers with a self-signed certificate; a path inside the container |
| `MqttOptions__AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `MqttOptions__ClientId` | the topic prefix | must be unique on the broker |
| `MqttOptions__TopicPrefix` | `solaxhub` | also the first part of the device id; one per inverter |
| `MqttOptions__DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `MqttOptions__DiscoveryPrefix` | `homeassistant` | |
| `MqttOptions__MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `MqttOptions__HeartbeatInterval` | `00:01:00` | publish state at least this often |

### 9.2 `InverterOptions` (new, this hub only)

| Environment variable | Default | Meaning |
|---|---|---|
| `InverterOptions__HasBattery` | `true` | `false`: no battery entities |
| `InverterOptions__PvStrings` | `2` | `1`: no entities for the second string |
| `InverterOptions__PowerControlMaxPower` | `30000` | W; the power target accepts `-M` to `+M`. Set it to the inverter's rating or to what the grid connection allows |

### 9.3 Compose examples

Two files, one per layout. The password comes from an environment file or a secret, never
from a file in version control.

**Layout A: the broker runs on the same machine** (`compose.local-broker.example.yaml`). No
TLS; the traffic never leaves the machine. The hub shares the host's network, so `127.0.0.1`
is the host and the dashboard port needs no mapping.

```yaml
services:
  solaxhub:
    image: ghcr.io/thomasgodon/solaxhub:<version>
    restart: unless-stopped
    network_mode: host                       # 127.0.0.1 is the host; dashboard on :8080
    environment:
      ModbusOptions__Host: "inverter.example.lan"
      ModbusOptions__Port: "502"
      ModbusOptions__UnitIdentifier: "1"
      DashboardOptions__Enabled: "true"
      DashboardOptions__Port: "8080"
      MqttOptions__Enabled: "true"
      MqttOptions__Host: "127.0.0.1"         # port 1883 by default
      MqttOptions__Username: "solaxhub"
      MqttOptions__Password: "${SOLAXHUB_MQTT_PASSWORD}"
      InverterOptions__PowerControlMaxPower: "5000"
      # InverterOptions__HasBattery: "false"
      # InverterOptions__PvStrings: "1"
```

If the broker is a service in the same compose project instead, drop `network_mode`, map the
dashboard port, and use the service name as the host. The traffic still stays on the machine,
but the hub cannot know that and logs its plain-password warning once.

**Layout B: the broker runs elsewhere** (`compose.remote-broker.example.yaml`). TLS, for
example to a broker behind a TLS-terminating reverse proxy.

```yaml
services:
  solaxhub:
    image: ghcr.io/thomasgodon/solaxhub:<version>
    restart: unless-stopped
    ports:
      - "8080:8080"                          # dashboard
    environment:
      ModbusOptions__Host: "inverter.example.lan"
      ModbusOptions__Port: "502"
      ModbusOptions__UnitIdentifier: "1"
      DashboardOptions__Enabled: "true"
      DashboardOptions__Port: "8080"
      MqttOptions__Enabled: "true"
      MqttOptions__Host: "mqtt.example.com"
      MqttOptions__UseTls: "true"            # port 8883 by default
      MqttOptions__Username: "solaxhub"
      MqttOptions__Password: "${SOLAXHUB_MQTT_PASSWORD}"
      # Only for a broker certificate from a private CA:
      # MqttOptions__CaCertificatePath: "/certs/ca.crt"
      InverterOptions__PowerControlMaxPower: "5000"
    # volumes:
    #   - ./ca.crt:/certs/ca.crt:ro
```

`network_mode: host` is a Linux Docker feature; whether the hub behaves under it has not been
tried.

### 9.4 Broker ACL example (Mosquitto)

```
# the hub
user solaxhub
topic readwrite solaxhub/#
topic write homeassistant/device/solaxhub_inverter/config
topic read homeassistant/status

# the controller, for example Home Assistant
user homeassistant
topic read solaxhub/#
topic write solaxhub/inverter/set/#
topic readwrite homeassistant/#
```

Without topic permissions, every client of the broker can send commands to the inverter. With
another `TopicPrefix` or `DiscoveryPrefix`, change the lines to match.

## 10. Decisions for the maintainer

### 10a. The KNX write path drops identical repeats

**Evidence.**

- The KNX client drops a write whose bytes equal the previous write on the same group
  address. The remembered value never expires (`KnxClient.cs:119-124, 134-144`, commit
  `aa10547`).
- Commands are sent to the inverter once, not per poll (commit `92f8577`;
  `InverterPollingWorker.cs:59-63` only drains the queue).
- Each command carries a 60 s execution time and a 90 s watchdog (`InverterRepository.cs:237-238`).
- The README still promises that the hub re-sends by itself (`README.md:102-103, 153`).

**What the code says should happen on KNX.** The first write of a mode reaches the inverter.
Every identical repeat is dropped. So a KNX controller cannot keep a mode alive by repeating
it: the inverter leaves remote control 60 to 90 s later, and the same mode cannot be armed
again without sending another value in between. A write of a *different* power target does
pass and re-sends the block with the held mode, so in power control mode with a moving target
the target acts as the keep-alive. In the modes without a target nothing does.

**Unverified at runtime.** I read the code; I did not watch an inverter.

**How to verify.** With KNX enabled, write the same mode every 10 s and

1. count the log lines "Setting power control mode to …"
   (`KnxWriteValueRequestHandler.cs:57`): one per write, or one in total;
2. watch "power control mode" on the dashboard: does it fall back after 60 to 90 s.

**Recommendation.** Give both outputs the same rules, the ones of section 6.5: one command
service that MQTT, KNX and the console call. Replace the "for ever" filter in the KNX client
by a short window (drop an identical telegram within 1 s), which still swallows the echoes
the filter was written for. Then the keep-alive of section 6.6 is true for KNX as well, and
the README describes one behaviour. This changes what KNX users get, so it goes into the
release notes.

If you would rather not touch KNX in this epic: leave the filter, and say in the README that
the keep-alive only works over MQTT.

### 10b. Power control mode 12, and which modes are offered

**Evidence.** The enum stops at 8 (`SolaxHub.Domain/Inverter/PowerControlMode.cs:3-14`). The
hub writes the legacy block at `0x7C` (`InverterRepository.cs:232, 246`), which this repo's
reference documents for modes 0 to 7 only
(`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/vpp.md:87-88`); the same file calls modes 11 and 12
unverified (`:26`). `README.md:114` lists mode 12 as supported. Today the KNX byte is cast to
the enum without a check (`KnxWriteValueRequestHandler.cs:56`), so any number, 12 included, is
written to the register as it is. Whether the inverter accepts 12 there is unverified.

**Recommendation.** A public interface should only offer what is known to work.

- Offer `disabled`, `power_control`, `push_power_zero`, `self_consume_charge_discharge`,
  `self_consume_charge_only`. The hub writes everything these need.
- Do not offer modes 2, 3, 4 and 8, although the enum names them: the hub writes none of
  their parameters, so selecting them would run them with zeros.
- Test mode 12 once on a real inverter before story 5: write it, read the mode register. If
  it reads back 12, offer `max_output` and give 12 a name in the enum. If not, leave it out
  and remove it from the README. Adding an option later is not a breaking change; removing
  one is.

### 10c. The use-mode mapping

**Evidence.**

- Read (`InverterRepository.cs:279-286`): register value 1 → `FeedInPriority`, 3 →
  `ForceTimeUse`.
- Write (`InverterRepository.cs:223-227`): the enum's own number, and the enum says
  `ForceTimeUse = 1`, `FeedInPriority = 3` (`SolaxHub.Domain/Inverter/InverterUseMode.cs:3-10`).
- This repo's reference says that on Gen4 both registers use 1 = feed-in priority and
  3 = manual, that "force time use" does not exist on Gen4, and that the enum's numbering is
  the Gen2/Gen3 one (`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/use-modes.md:50-72`).

**What the code says should happen today** (unverified on an inverter): asking for
`FeedInPriority` writes 3, which is manual mode on Gen4, and it reads back as `ForceTimeUse`.
Asking for `ForceTimeUse` writes 1, which is feed-in priority, and it reads back as
`FeedInPriority`. No test covers the mapping. KNX and the console are affected today.

**Why it matters here.** "Write the use mode only when it differs from the read-back" needs
the same mapping in both directions. With today's mapping a repeated command never matches,
and every repeat is an EEPROM write.

**Recommendation.**

1. One pair of mapping functions, Gen4 numbering, write = inverse of read. This fixes KNX and
   the console too, and goes into the release notes as a behaviour change.
2. Call register value 3 what it is on Gen4: `manual`. Rename the enum member; the KNX byte
   values in the README table (`README.md:84-91`) stay as they are, with the names corrected.
3. Offer four options: `self_use`, `feed_in_priority`, `backup`, `manual`. Values 4 and 5
   (peak shaving and smart schedule per the reference) are shown as `null` with the number in
   `use_mode_code`. Writing them is unverified, the register is EEPROM-backed, and adding
   options later breaks nothing. The price: an inverter that was put in one of those modes
   from the Solax app shows `unknown` in the select.
4. Only offer the select on a recognised Gen4 model (section 6.1).
5. A second guard against EEPROM wear: do not write a use mode that is identical to the last
   one written while the read-back has not changed since.

### 10d. The sign of the battery power

**Evidence.** The value is the raw signed register `0x0016`, passed on unchanged
(`InverterRepository.cs:88-90`). What its sign means is stated four times, two each way:

- positive = discharge: `SolaxHub.Domain/Inverter/BatteryState.cs:4`, `README.md:41`;
- positive = charge: `SolaxHub.Application/Dashboard/DashboardSnapshot.cs:54`, and
  `BatteryState.cs:11` for the current.

This repo's register reference says positive = charging, negative = discharging
(`thomasgodon/claude-skills: plugins/solax-power/skills/solax-power/references/battery.md:10`, `register-reference.md:34`), and the
register is named `BatPowerCharge1` (`SolaxHub.Infrastructure/Modbus/Registers/InputRegisters.cs:19`).

**Recommendation.** Publish the inverter's own value: **positive = charging**. It is what the
protocol and other Solax tools use, and KNX and UDP already send it that way, so nothing
changes for existing users. Confirm it once on a real inverter while the battery is clearly
charging, then correct `BatteryState.cs:4` and `README.md:41` in story 7, and put a sign
table in the README. The sign is part of the public interface from the first release on.

### 10e. After a hub restart

**Evidence.** `PowerControlStateService.cs:7-8`: mode and target are two integers in memory,
0 after a start.

**What the state topic shows then.**

- `power_control_mode` is read back from the inverter, so it is true: still the old mode for
  up to 90 s, and whatever the inverter reports after its watchdog (presumably 0; unverified).
- `power_control_power_target` has no read-back. Publishing 0 would present something the hub
  does not know as a fact.

**Recommendation.**

1. Publish `power_control_power_target` as `null` until the first target command. The
   contract says so ("a value the hub does not know is `null`"). The README tells
   controllers to send the target again when it is unknown.
2. A mode command before any target sends 0 W, as today
   (`KnxWriteValueRequestHandler.cs:59`). In `power_control` mode that means "no exchange
   with the grid" until a target arrives. Documented.
3. A target command before any mode command since the start: remember the value, write
   nothing. Today it writes the block with mode 0 (`KnxWriteValueRequestHandler.cs:66`), which
   switches remote control off if the inverter was still in a mode from before the restart.

Not recommended: saving mode and target to disk and replaying them at start. That is a
keep-alive that does not come from the controller.

### 10f. Models, capabilities and the power target limit

| Question | Evidence | Recommendation |
|---|---|---|
| How does the hub know there is no battery, or one PV string? | no such register is read (`InputRegisters.cs`); two strings read 0 at night either way | options `HasBattery` and `PvStrings` now. Auto-detection can be added later without breaking anything, with the options as an override |
| What does an unrecognised model get? | only two models are recognised (`Inverter.cs:56-65`); the use-mode codes differ per generation (`use-modes.md:50-72`) | measurements and status, no controls, commands rejected. Controls for another model are added when someone has tested them on it |
| Where do the power target's limits come from? | no rated power is read; the protocol's range is ±30,000 W (`vpp.md:204`) | option `PowerControlMaxPower`, default 30000. Whether the inverter clamps a target above its rating by itself is unverified; check it in story 5 |
| Are the 60 s and 90 s timers options? | constants in `InverterRepository.cs:237-238` | keep them constants. The keep-alive is documented with these numbers; making them configurable invites a watchdog of hours |

### 10g. Version stamping

**Evidence.** No `<Version>` in `SolaxHub/SolaxHub.csproj`; `Dockerfile:18` passes none; the
workflow knows the release tag (`.github/workflows/ci.yml:93-98`). So the assembly presumably
reports 1.0.0 (not built to check).

**Recommendation.** A build argument in the Dockerfile, set by the workflow from the release
tag and passed to `dotnet publish` as the version. An `:unstable` image gets
`0.0.0-<short commit>`. The hub reads it from the assembly; discovery reports it in `o.sw`,
and the dashboard and the start-up log line can show it too.

### 10h. `_code` is the register value

**Evidence.** The contract says `<name>_code` is the device's raw integer. Today's enums are
not that:

| Value | Register | In the code today |
|---|---|---|
| status | 0 to 13 | 100 added (`InverterRepository.cs:67-70`); KNX sends 100 to 113 |
| lock state | 0, 1, 2 | the enum holds the unlock passwords 2014 and 6868 (`LockState.cs:3-8`); KNX sends 0, 1, 2 (`SolaxHub.Infrastructure/Knx/Extensions/KnxExtensions.cs:14-19`), UDP sends the passwords |
| use mode | 0 to 5 | renumbered, and everything above 3 becomes `Unknown` (`InverterRepository.cs:279-286`) |
| power control mode | 0 to 12 | cast as it is (`InverterRepository.cs:145-147`) |

**Recommendation.** Yes, the register value, for all four. It is the number a user finds in
Solax's documents and in other tools; the hub's internal numbers mean nothing outside this
code. To do that, the snapshot carries the raw value for use mode and lock state next to the
enum (story 3). The status code is the enum value minus 100. KNX and UDP keep sending what
they send today; changing them is not part of this epic.

### 10i. One failing output never stops another

**Evidence.** Section 7, third row. By reading the code: an exception in the UDP handler (for
example a host name that does not resolve,
`SolaxHub.Infrastructure/Udp/Notifications/InverterDataRefreshedUdpHandler.cs:28-30`) ends the
poll cycle before later handlers run and before commands are executed.

**Recommendation.** A notification publisher with a try/catch per handler (story 1), in
sequence as today. Running the handlers in parallel is possible too, because they only read
the aggregate while the poll thread waits; it is not needed for this epic.

## 11. Release and upgrade notes

**Version.** MQTT is an addition and off by default: a hub that is upgraded and not
reconfigured behaves as before, with two exceptions that the release notes must name:

- the use-mode mapping is corrected (decision 10c). On KNX and the console, asking for
  feed-in priority now sets feed-in priority;
- if decision 10a is taken: identical KNX power control writes are forwarded again.

From this release on, the topics, JSON keys, option values and unique ids are a public
interface. Changing one needs a major version.

**Before the release, on a real inverter** (the manual checks of stories 4 and 5): the
keep-alive timing, each offered option value, mode 12, the battery power sign, a target above
the rating.

**"Coming from the KNX output"** (a short section in the README):

1. Enable MQTT next to KNX. Both outputs run side by side; the MQTT device appears in Home
   Assistant beside whatever shows the KNX values.
2. Compare the values. They differ where the table below says so.
3. During this time, send commands from one side only. Both sides set the same mode and
   target in the hub, so two controllers would fight.
4. Move automations and dashboards to the MQTT entities, then set `KnxOptions__Enabled` to
   `false`.

What differs between the two outputs:

| | KNX output | MQTT output |
|---|---|---|
| Names | option keys such as `HouseLoad`, one group address each | JSON keys such as `house_load` in one message. `InverterUseMode` is `use_mode`, `ConsumeEnergy` is `consume_energy_total` |
| Energy | Wh, 4-byte integer (DPT 13.010) | kWh, decimal |
| Power | W, 4-byte float | W, whole number. Same value, same sign |
| Battery state of charge | one byte, percent × 2.55 rounded down, so up to 0.4 % low after decoding | 0 to 100 |
| Inverter status | one byte, 100 to 113 | text; `inverter_status_code` is 0 to 13 (the KNX value minus 100) |
| Lock state | one byte, 0 / 1 / 2 | text; `lock_state_code` is the same 0 / 1 / 2 |
| Use mode | one byte: 0 self use, 1 force time use, 2 back up, 3 feed-in priority, 4 unknown | text: `self_use`, `feed_in_priority`, `backup`, `manual`; `use_mode_code` is the register value: 0, 1 = feed-in priority, 2, 3 = manual. KNX 3 is MQTT `feed_in_priority`; KNX 1 is MQTT `manual`; KNX 4 is `null` |
| Power control mode | one byte, the register value, any number accepted | text, only the offered values accepted; `power_control_mode_code` is the same number |
| Power target | 4-byte float, cut to whole W, no limits, no state | number, limited to ± `PowerControlMaxPower`; its state is in the state topic, `null` until set |
| Identical repeated command | dropped (unless decision 10a changes it) | forwarded for power control; use mode only on a difference |
| Hub or inverter down | the last value stays on the bus | the entities become `unavailable`; commands are rejected |
| Values not on KNX | | `pv_power`, `pv_power2`, `feed_in_power`, `feed_in_energy_total`, and everything in the "disabled by default" table |

## 12. Risks

| Risk | Answer |
|---|---|
| The controller or the broker dies while a mode is active | the inverter's own watchdog ends it within 90 s. This only works because the hub adds no keep-alive of its own; a test in story 5 guards "one command, one write, nothing on a timer" |
| A user expects a mode to hold without repeating it | the README section on the keep-alive, with an example automation; the read-back shows the truth |
| Home Assistant does not publish a select option that is already selected | unverified; the README example uses `mqtt.publish`, which always publishes |
| EEPROM wear on the use-mode register | written only on a difference with the read-back, after decision 10c; the second guard of 10c |
| An option value is offered that the inverter does not accept | each offered value is checked once on a real inverter before the release (story 5) |
| A power target far above what the inverter or the grid connection can take | `PowerControlMaxPower`; what the inverter does with a target above its rating is checked in story 5 |
| Entities for hardware that is not there (no battery, one string) | `InverterOptions`; documented next to the compose example |
| The three-phase path has never run on a real X3 | said so in the README; per-phase entities are disabled by default |
| A QoS 1 command is delivered twice | harmless for power control (the same block is written again); the use mode is protected by the read-back comparison |
| A retained message on a command topic | ignored, with a test |
| Any broker client can command the inverter | the ACL example of section 9.4; the README says why |
| The broker password, and with it the right to command the inverter, crosses the network in clear text | TLS for a broker that is not on the same machine (layout B); one warning at start when a password is sent unencrypted to another host |
| `AllowUntrustedCertificates` is switched on to make an error go away and stays on | `CaCertificatePath` is the documented way for a private CA; a warning at every start while the check is off |
| A development instance writes test values into real entities | its own `TopicPrefix`; stated in README and `CLAUDE.md` |
| A slow or unreachable broker stalls the poll loop | the handler only fills a one-place slot; tests in stories 2 and 3 |
| One output's failure stops the others or the commands | story 1 |
| Availability flaps when one Modbus request hangs for 10 s | accepted: the data is stale then (section 6.7) |
| MQTTnet 5 differs from what this epic assumes (no managed client) | the client sits behind our own interface, so one class is affected |
| A key or option value turns out badly named after the release | it is a public interface then. Review section 6.3 and 6.4 before story 3, not after the release |
