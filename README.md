# SolaxHub

SolaxHub is a .NET Worker Service that bridges a **Solax solar inverter** (via Modbus TCP) to **KNX** home automation, **Azure IoT Hub**, and **UDP**. It polls the inverter on a configurable interval, publishes the data to all enabled integrations, and accepts power-control commands from KNX or the console. It can also serve a **built-in live web dashboard** showing all values in real time.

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

Only the Modbus section is required. Every output (KNX, UDP, dashboard) is optional: leave its whole section out when you do not use it. An output that fails (a host that does not resolve, a bus that is down) is logged and never stops the other outputs or the poll cycle.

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
| `BatteryPower` | Battery power (positive = discharge) | 14.056 | 4-byte IEEE 754 float, W |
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

### Power control behaviour

**VPP power control (`PowerControlMode` + `PowerControlPowerTarget`)**

Direct VPP (Virtual Power Plant) control via Solax register block (0x7C–0x88). Commands are **not stored in EEPROM** — safe for frequent writes.

Flow:
1. Write a mode number (`1`–`12`) to `PowerControlMode` to arm the controller.
2. Write the desired watt target (float) to `PowerControlPowerTarget` — stored in `IPowerControlStateService`.
3. SolaxHub **automatically re-sends** the command every poll cycle. No client-side loop needed.
4. Write `0` to `PowerControlMode` to disable — SolaxHub sends a Disabled command immediately and stops re-sending.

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

SolaxHub can connect to an MQTT broker. MQTT is off by default.

### Options

Section `MqttOptions` (environment: `MqttOptions__Host` and so on).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | switch for the whole MQTT output |
| `Host` | none | broker host; required when enabled. Without it the hub logs one error and runs without MQTT |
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

State JSON: keys in `snake_case`; numbers as JSON numbers in W, kWh, V, A, Hz, VA, °C and %; a value the hub does not know is `null`, never `0`. An enumeration is published twice: as text in `<name>` (for example `"self_use"`) and as the inverter's register value in `<name>_code`.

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

### Home Assistant discovery

With `DiscoveryEnabled` (the default) Home Assistant creates one device, "Solax inverter", with all its entities by itself: no entity, unit or class needs customising, and the energy dashboard accepts the energy sensors as they are.

- One device-based discovery message on `<DiscoveryPrefix>/device/<TopicPrefix>_inverter/config` (QoS 1, not retained).
- It is sent after connecting, once the first reading from the inverter is in (serial and model are known only then), and again 1 to 5 s after Home Assistant announces itself on `<DiscoveryPrefix>/status`. After every discovery message the hub publishes status, availability and state again.
- The device id is `<TopicPrefix>_inverter` and every `unique_id` is `<TopicPrefix>_inverter_<key>`. They contain no serial number, so replacing the inverter keeps the entities. Two inverters: run two instances with two prefixes.
- The hub sets no entity ids; Home Assistant derives them from the device and entity names, and you are free to rename them.
- Only values the installation has are announced (`InverterOptions`, and the model read from the serial number). On a model the hub does not recognise, the measurements are announced but no controls.
- The main entities are enabled; the rest are disabled by default and can be enabled in Home Assistant.

### Connection

- The hub connects with a clean session and publishes `<TopicPrefix>/status` = `online` (QoS 1, retained). The same topic carries `offline` as the last will, and the hub publishes `offline` itself on a clean shutdown.
- A broker that is down, slow or restarting never delays a poll: MQTT runs in its own background service. It reconnects by itself after 1, 2, 4, … up to 30 s.
- When a password is sent without TLS to a host that is not the hub's own machine (`localhost`, a loopback address, `host.docker.internal`), the hub logs one warning at start. A broker that runs as another container on the same machine and is reached by its service name gets this warning too; it can be ignored in that layout.

---

## Live dashboard

SolaxHub can host a single-page web dashboard that shows all inverter values (solar, battery, grid, inverter status) plus each integration's connection state, updating **live on every poll** — no manual refresh. The host pushes updates to the browser over **Server-Sent Events**, so the page reflects each poll cycle (~1 s) the moment it lands.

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
| `/events` | Server-Sent Events stream of the latest snapshot JSON |

The header shows one pill per connection: Modbus (connected / disconnected), KNX and MQTT (disabled / connected / disconnected) and UDP (enabled / disabled). The MQTT pill is the connection to the broker.

Open `http://<host>:8080/` on the LAN. The dashboard is **read-only** and has **no authentication** — intended for trusted local networks only. When `Enabled` is `false`, no web server is started and the host behaves as a plain worker service.

---

## Console commands

When running interactively, SolaxHub accepts these commands:

```
set power-control <mode> [watts]   Set VPP power control mode (re-sent every poll cycle)
set use-mode <name>                Set inverter use mode: self-use | feed-in | backup | force-time | solar-only
```

### `set power-control`

Sets the VPP mode and (for mode 1) the watt target. The command is re-sent to the inverter **every poll cycle** automatically — the inverter stays in the requested mode without any client-side keep-alive loop.

```
set power-control 0            Disable power control (immediate + stops periodic sending)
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

The image ships with structural defaults only — **no secrets are baked in**. Provide all real settings as environment variables at run time using .NET's double-underscore (`__`) convention to map onto `appsettings.json` sections. Array elements use a numeric index (e.g. `IotHubOptions__IotDevices__0__...`).

Only the Modbus connection is required. KNX, UDP, IoT Hub, and Application Insights are all optional — when disabled or left blank they are skipped at startup:

```bash
# Minimal run — just the inverter connection
docker run --rm \
  -e ModbusOptions__Host=192.168.1.100 \
  -e ModbusOptions__Port=502 \
  -e ModbusOptions__UnitIdentifier=1 \
  ghcr.io/thomasgodon/solaxhub:latest
```

Add optional integrations as needed:

```bash
  -e KnxOptions__Enabled=true \
  -e KnxOptions__Host=192.168.1.10 \
  -e KnxOptions__IndividualAddress=1.1.100 \
  -e DashboardOptions__Enabled=true \
  -e DashboardOptions__Port=8080 \
  -e IotHubOptions__IotDevices__0__DeviceId=my-device \
  -e IotHubOptions__IotDevices__0__IdScope=0ne00000000 \
  -e IotHubOptions__IotDevices__0__PrimaryKey=*** \
  -e IotHubOptions__IotDevices__0__SecondaryKey=*** \
  -e OpenTelemetry__ApplicationInsights__ConnectionString="InstrumentationKey=..."
```

To reach the live dashboard from outside the container, publish its port: add `-p 8080:8080` to the `docker run` command (the image `EXPOSE`s `8080`).

The container runs with `ASPNETCORE_ENVIRONMENT` unset, so it loads the Production config layer plus these environment overrides; `appsettings.Development.json` is never present in the image.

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
