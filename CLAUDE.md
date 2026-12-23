# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
# Build
dotnet build SolaxHub.sln

# Run all tests
dotnet test SolaxHub.sln

# Run a single test
dotnet test SolaxHub.Integration.Tests/SolaxHub.Integration.Tests.csproj --filter "FullyQualifiedName~InverterRepositoryTests"

# Run the application
dotnet run --project SolaxHub/SolaxHub.csproj

# Build Docker image (linux-amd64); published to ghcr.io via .github/workflows/ci.yml, only after tests pass
# (:unstable on push to main, :latest + version tags on a published GitHub release)
docker build -t solaxhub:test .
```

Docker config is supplied via environment variables (`Section__Key`, e.g. `ModbusOptions__Host`); no secrets are baked into the image. See README "Docker" section. The image's version comes from the build argument `VERSION` (`docker build --build-arg VERSION=1.2.3`; the workflow passes the release tag, or `0.0.0-sha-<commit>` for `:unstable`) and is what the hub reports over MQTT. Compose examples: `compose.local-broker.example.yaml`, `compose.remote-broker.example.yaml`; broker ACL: `mosquitto.acl.example`.

## Architecture Overview

SolaxHub is a .NET 10 service that bridges a **Solax solar inverter** (Modbus TCP) to several outputs: **MQTT** (with Home Assistant discovery; the default output, on unless switched off), and optionally **KNX**, **UDP** and a **live web dashboard**. It is a DDD clean architecture in four projects plus tests. The data flow is:

```
Solax inverter (Modbus TCP)
        ↓
  InverterPollingWorker (host)          connect + unlock, then every ModbusOptions.PollInterval
        ↓                               (PollOnceAsync; tells ISourceStatus whether the inverter answered):
  RefreshInverterDataCommand            handler reads IInverterRepository.ReadSnapshotAsync(),
        ↓                               refreshes the Inverter aggregate
  InverterDataRefreshed                 MediatR notification (Application/Inverter/Notifications)
        ↓
  ┌──────────────────────────────────────────┐
  │ InverterDataRefreshedKnxHandler          │  → KNX group addresses (KnxValueBufferService, IKnxClient)
  │ InverterDataRefreshedUdpHandler          │  → UDP packets
  │ InverterDataRefreshedMqttHandler         │  → immutable state into IMqttOutbox (MqttWorker publishes)
  │ InverterDataRefreshedDashboardHandler    │  → DashboardSnapshot to the SSE broadcaster
  └──────────────────────────────────────────┘
        ↓
  DrainCommandQueueAsync                runs what KNX, MQTT and the console put on IInverterCommandQueue
```

**Commands to the inverter** never run where they arrive. KNX (`KnxWriteValueRequestHandler`), MQTT (`MqttCommandHandler`) and the console (`ConsoleCommandWorker`) enqueue a delegate on `IInverterCommandQueue`; the poll thread runs the queue after each successful refresh, so only one thread talks Modbus. A failed poll publishes no notification and drains nothing. Power control is sent once per command, never repeated by the hub (`IPowerControlStateService` only remembers the last mode and target).

**Reading the inverter** (`SolaxHub.Infrastructure/Modbus/`): `InverterRepository.ReadSnapshotAsync` lists every value it wants as a `RegisterField` (kind, address, width), `RegisterBlockReader` turns the list into a few requests (blocks of at most 100 registers, spanning gaps of at most 16) and fills a `RegisterImage`; the repository then decodes domain values out of the image (`U16`/`S16`/`U32`/`S32`, 32-bit = low word first). A block the firmware refuses (`RegisterRangeRefusedException`, thrown by `SolaxModbusClient` for the Modbus "illegal function/address/value" codes only) is halved until the refused range is found; that range is remembered, left out and never spanned again until the next reconnect (`ISolaxModbusClient.ConnectionCount`). A field is never read in part. A register the existing outputs need throws `RegisterUnavailableException` when absent, which fails the poll; optional ones are checked with `image.Has(...)`. Time-outs and broken connections are not refusals: they fail the poll. Holding registers are read first because the serial number decides whether the X3 per-phase registers are asked for, and the Modbus protocol version (holding 0x82) which catalogue registers the firmware has. Tests use `ModbusRegisterBank` (an in-memory register map behind a mocked `ISolaxModbusClient`).

**The register catalogue** (`Modbus/Registers/RegisterCatalog.cs`): every value of the Gen4 map that has no property of its own on the aggregate is one `RegisterValue` line (key, name, kind, address, encoding, quantity, scale, texts, battery / three-phase / protocol-version scope). The repository reads the ones that apply to the inverter at hand, decodes each one that was delivered into an `InverterReading` (a number in its unit, or a text) and puts them in `InverterSnapshot.Readings` / `Inverter.Readings` by key; a refused register is simply a missing key. `MqttEntityCatalog` turns every catalogue value into a read-only sensor (`MqttEntity.Reading`), announced only when the key was delivered (`MqttCapabilities.Readings`, compared by content so discovery is not re-sent every poll). **Its keys and texts are a public interface like the rest of the MQTT catalogue.** To add a value: one line in `RegisterCatalog`, one row in the README table (`MqttReadmeTests` compares). What was checked on a real inverter and what comes only from the public map is written in the class comment. With debug logging the repository logs every register it read, raw, once per connection (`RegisterImage.Dump`; serial number and registration code masked).

**KNX** has one background worker, `KnxConnectionWorker` (keeps the tunnel connected; registered only when `KnxOptions.Enabled`). `KnxClient` receives group telegrams: read requests are answered from `KnxValueBufferService` (in-memory cache of the latest values), writes become `KnxWriteValueRequest`s; a write identical to the previous one on the same group address is dropped. `ReadGroupAddresses` = inverter data → bus, `WriteGroupAddresses` = bus → inverter commands.

**MQTT output** (`SolaxHub.Infrastructure/Mqtt/`, epic `docs/epics/2026-12-22-mqtt-home-assistant.md`): `MqttWorker` (a `BackgroundService`, registered only when `MqttOptions.Enabled`, which is the default, also with no `MqttOptions` section at all) owns the broker connection — connect with last will, `<TopicPrefix>/status`, reconnect with back-off 1–30 s. It is driven one turn at a time through `RunOnceAsync`, which is what the tests call (mocked `IMqttBrokerClient`, fake `TimeProvider`, no broker). Only `MqttNetBrokerClient` references MQTTnet. **On without a broker host** (`MqttOptions.IsActive` is false; the state of a hub that was never given a broker) is not a fault: the worker logs one warning that says how to set the host or switch MQTT off and ends, the handler builds nothing, and the dashboard shows a greyed pill "not configured" (`MqttOutputStatus.Configured` is false). An unreadable CA file is still one error. The poll loop never talks to the broker: `InverterDataRefreshedMqttHandler` builds an immutable `MqttInverterState` with `MqttStateBuilder`, reports the poll to `MqttSourceMonitor` (inverter offline = no successful poll for 10 s) and fills `IMqttOutbox` (one slot, newest wins). The worker publishes availability and state (`MqttPublishPolicy`: on change, at most once per `MinPublishInterval`, at least once per `HeartbeatInterval`). `MqttEntityCatalog` is the one table of all entities (key, platform, unit, classes, "announced when", value getter); state, discovery and command validation all read it. **Its keys, the option values in `MqttEnumerations` and the topics in `MqttTopics` are a public interface: renaming one is a breaking change.** `MqttDiscoveryBuilder` writes the Home Assistant device-based discovery message from the same catalogue; the worker sends it after the first reading, after every reconnect, 1–5 s after Home Assistant's birth message, and when the device or its entity set changes. `HubVersion` (registered by the host from its own assembly) is what discovery reports as `o.sw`. **Commands:** the worker subscribes to `<TopicPrefix>/inverter/set/+` after every connect and hands each message to `MqttCommandHandler`, which validates against the catalogue and only enqueues on `IInverterCommandQueue` (never Modbus in the callback; rejected while the inverter is offline, on a retained message, or on an unrecognised model). Power control commands are always forwarded, also identical repeats (that is the keep-alive; the hub repeats nothing by itself). `use_mode` is EEPROM-backed: written only when it differs from the read-back code, through `SetInverterUseModeCodeCommand` → `IInverterRepository.SetUseModeCodeAsync` (raw Gen4 register value; the `InverterUseMode` enum path used by KNX and the console is numbered differently and is left as it is). `InverterOptions` (`HasBattery`, `PvStrings`, `PowerControlMaxPower`) says what the installation has. Unit scaling shared with the dashboard lives in `InverterUnitExtensions` (Application).

**Outputs are independent:** `IsolatingNotificationPublisher` (Application) runs every notification handler in its own try/catch, and every output's options section may be absent.

**Live dashboard:** the host project uses the `Microsoft.NET.Sdk.Web` SDK (`WebApplication` host) so it can optionally serve a single-page web dashboard. When `DashboardOptions.Enabled` is true, `Program.cs` binds Kestrel to `DashboardOptions.Port` and `MapDashboard()` (`SolaxHub/Dashboard/DashboardEndpoints.cs`) serves `wwwroot/index.html`, a `/events` Server-Sent Events stream and `/api/status`. A MediatR notification handler — `InverterDataRefreshedDashboardHandler` in `SolaxHub.Infrastructure/Dashboard/Notifications/` — projects each refresh into a `DashboardSnapshot` (Application layer) and publishes it via `IInverterSnapshotBroadcaster` (Application singleton), which fans the JSON out to all SSE subscribers. The snapshot holds what the inverter said and **nothing about connections**. When disabled, no port is bound and the host behaves as a plain worker service. The snapshot carries the full set of values read from the inverter: PV strings 1 & 2, battery (power/SOC/voltage/current/temperature/energy), grid (power/frequency/current/energy, plus per-phase L1/L2/L3 on three-phase X3 inverters), inverter & radiator temperatures, EPS/backup output, and raw fault/warning codes. Domain records store raw register units; the handler scales them to display units. Per-phase grid data is only read/emitted when the serial prefix indicates a three-phase (X3) inverter, and EPS is emitted as `null` when there is no backup output.

**Connection status on the dashboard** (`SolaxHub.Application/Status/`): a snapshot is only published after a successful poll, so it cannot say that the inverter stopped answering. The status is therefore served on its own, built at the moment it is asked for: `GET /api/status` writes `HubStatus.From(ISourceStatus, IEnumerable<IOutputStatus>).ToJson()` (`{"source":{"name","connected"},"outputs":[{"name","configured","connected","connectionless"}]}`, no host names, no credentials), and the page polls it every 3 s. `ISourceStatus` ("Modbus") is **"the most recent poll was answered"**, reported by `InverterPollingWorker.PollOnceAsync` after every cycle (false until the first answer, false when connecting or reading fails; a queued command that fails after an answered read does not change it). It is deliberately not `ISolaxModbusClient.IsConnected`, which stays true on a connection that no longer answers. Each output registers one `IOutputStatus` in `AddInfrastructure` (`KnxOutputStatus`, `UdpOutputStatus`, `MqttOutputStatus`; **the registration order KNX, UDP, MQTT is the order of the pills**): `Enabled` (not enabled = left out of the status, no pill), `Configured` (has a host; KNX is always configured), `Connected`, `Connectionless` (UDP: nothing to be connected, shown as "on"). The page (`index.html`, `renderStatus`) shows a normal pill with a green dot when connected and the same pill greyed (`.pill.idle`) otherwise, with the word "connecting…", "not configured" or, for Modbus, "not connected"; no pill is ever red, and when the request itself fails every pill is greyed with "unknown". Pills are built with `createElement` / `textContent`. A new output needs an `IOutputStatus` and nothing in the page. `HubStatusTests` pins the JSON per output and state, the order, and the Modbus flag through the worker (`PollOnceAsync`, mocked `ISolaxModbusClient` and `IInverterRepository`); the host project exposes its internals to the test project for that. No test sees the page or the endpoint itself: after changing either, look at the page in a browser.

**Health check:** `SolaxHub.Application/Health/HubHeartbeat` holds the last sign of life of the hub's own loops. `InverterPollingWorker` calls `Watch` when it is built and `Beat` every cycle. `GET /health` (`SolaxHub/Health/HealthEndpoint`, mapped with the dashboard) answers 200, or 503 naming the stalled loop; the limit is 2 minutes or three times the loop's normal pause. The Dockerfile's `HEALTHCHECK` runs `dotnet SolaxHub.dll --healthcheck` (`HealthProbe`): it reads the same configuration, asks `/health` on the dashboard port and starts nothing else; with the dashboard off it returns 0.

- **It is about the hub, not about its connections.** Beat on every pass, failed ones included. Never let an offline device or broker make it unhealthy: Traefik drops the route of an unhealthy container, and the dashboard with it.
- A new long-running loop that the hub cannot do without gets its own `Watch` and `Beat`.
- Tests: `HealthTests` (heartbeat, the real endpoint on a loopback port, the probe's exit codes).
- `/health` is left out of the OpenTelemetry traces (`ObservabilityExtensions`).

**MQTT rules that are easy to break:**
- Topics (`MqttTopics`), JSON keys (`MqttEntityCatalog`), option values (`MqttEnumerations`) and unique ids are a **public interface**. Adding is fine; renaming or removing needs a major version. The README lists every key and option value, and `MqttReadmeTests` compares it with the catalogue.
- A development or test instance that connects to a real broker **must use its own `TopicPrefix`** (for example `solaxhub_dev`); with the default prefix it writes into the real Home Assistant entities. Tests never use a broker (`IMqttBrokerClient` is mocked).
- The MQTT password is never logged, at any level. The broker certificate is always checked when `UseTls` is on.
- The hub adds no keep-alive of its own: one power control command is one write, nothing on a timer.

**Projects:**
- `SolaxHub.Domain/` — no NuGet dependencies: the `Inverter` aggregate, value records (`BatteryState`, `SolarState`, `GridState`, `EpsState`, `FaultState`), enums, `IInverterRepository`. Records hold raw register units.
- `SolaxHub.Application/` — MediatR commands and notifications, `IInverterCommandQueue`, `IPowerControlStateService`, `InverterOptions`, `DashboardSnapshot` + broadcaster, `Status/` (`ISourceStatus`, `IOutputStatus`, `HubStatus`), `IsolatingNotificationPublisher`, `HubVersion`. Composition: `AddApplication(configuration)`.
- `SolaxHub.Infrastructure/` — `Modbus/` (`ISolaxModbusClient`, `InverterRepository`: all register reads and writes), `Knx/`, `Udp/`, `Mqtt/`, `Dashboard/` (the notification handler). Composition: `AddInfrastructure(configuration)`. Internals are visible to the test project.
- `SolaxHub/` — the host (`Microsoft.NET.Sdk.Web`): `Program.cs`, `Workers/InverterPollingWorker`, `Workers/ConsoleCommandWorker`, `Dashboard/DashboardEndpoints`, `wwwroot/index.html`, `Extensions/` (`AddSolaxHub()` composition root, observability).
- `SolaxHub.Integration.Tests/` — xUnit; `SolaxHubFixture` wires the real DI with mocks for `IInverterRepository`, `IKnxClient` and `IMqttBrokerClient`. `InverterRepositoryTests` test the register mapping and `RegisterBlockReaderTests` the block reading, both against `ModbusRegisterBank`; `MqttWorkerHarness` drives the MQTT worker without a broker.

**Configuration** (`appsettings.json`, or environment variables `Section__Key`): `ModbusOptions` (host, port, unit identifier, poll interval; the only required section), `InverterOptions` (what the installation has), `MqttOptions`, `KnxOptions`, `UdpOptions`, `DashboardOptions`. Every output is gated by an `Enabled` flag and its whole section may be absent. KNX, UDP and the dashboard are off unless enabled (the dashboard is on in the shipped `appsettings.json`); **MQTT is on unless disabled** (`MqttOptions.Enabled` defaults to `true` in the class and in `appsettings.json`), and does nothing until it has a `Host`. Handlers return early when their output is disabled.

**Solax domain knowledge** (register reference, use modes, VPP remote control) is the `solax-power` skill. It lives in the plugin marketplace `thomasgodon/claude-skills` (`/plugin marketplace add thomasgodon/claude-skills`, `/plugin install solax-power@thomasgodon`), not in this repository. What was checked on a real inverter goes into that skill's `references/register-reference.md` as well as into `RegisterCatalog`.

## General
- Target .NET 10.0 for all projects.
- Enable nullable reference types and implicit usings.
- Use dependency injection for all services and clients.
- Use MediatR for request/response and command/query patterns.
- Follow CQRS (Command Query Responsibility Segregation) principles.
- Implement event-driven architecture using MediatR notifications.

## Architecture Patterns

### CQRS Pattern
- Separate Commands (write operations) from Queries (read operations)
- Commands implement `IRequest` (void return)
- Queries implement `IRequest<TResult>` (typed return)
- All handlers reside in dedicated `Handlers` folders

### MediatR Usage
- Commands: `IRequestHandler<TCommand>`
- Queries: `IRequestHandler<TQuery, TResult>`
- Notifications: `INotificationHandler<TNotification>`
- Inject `ISender` for requests and `IPublisher` for notifications

### Event-Driven Architecture
- Use `INotification` for domain events
- Support multiple notification handlers for the same event
- Implement pub-sub pattern for cross-cutting concerns

## Naming Conventions

### General
- Use `PascalCase` for class, interface, and method names.
- Prefix interfaces with `I` (e.g., `ISolaxPollingService`).
- Use `camelCase` for local variables and parameters.
- Suffix test classes with `Tests`.

### Handlers
- Command handlers: `{CommandName}CommandHandler`
- Query handlers: `{QueryName}QueryHandler`
- Notification handlers: `{Domain}{NotificationName}NotificationHandler`

### Requests/Responses
- Commands: `{Action}{Entity}Command` (e.g., `SetBatteryDischargeMaxCurrentCommand`)
- Queries: `Get{Property}Query` (e.g., `GetBatteryCapacityQuery`)
- Notifications: `{Entity}DataArrivedNotification`

### Services & Clients
- Service interfaces: `I{Domain}{Purpose}Service`
- Client interfaces: `I{Domain}Client`
- Extension methods: `{Domain}Extensions`

### Configuration
- Options classes: `{Domain}Options`
- Configuration sections match class names exactly

## Project Structure

### Organization
- Place background/worker services in a `Workers` folder and inherit from `BackgroundService`
- Place integration tests in the `SolaxHub.Integration.Tests` project
- Use `Fixtures` for test setup and dependency configuration
- Group related functionality in domain folders (e.g., `Solax`, `Knx`, `IotHub`)

### Folder Structure
```
Domain/
├── Commands/
│   └── Handlers/
├── Queries/
│   └── Handlers/
├── Notifications/
│   └── Handlers/
├── Models/
├── Services/
├── Extensions/
└── Workers/
```

## Data Models

### Record Types
- Use `record` types for immutable data models
- Use `required` properties for mandatory fields
- Use `init` accessors for initialization-only properties
- Implement computed properties for derived values

### Enums
- Use descriptive enum names with explicit values
- Create extension methods for enum conversions
- Use pattern matching for enum-to-value conversions

### Value Objects
- Create strongly-typed wrappers for domain values
- Ensure immutability by design
- Provide conversion methods between related types

## Service Layer

### Client Abstraction
- Use interface-based client abstractions
- Implement async operations with `CancellationToken`
- Manage connection state properly
- Follow resource disposal patterns

### Service Composition
- Orchestrate services via dependency injection
- Handle cross-cutting concerns via notification handlers
- Ensure thread-safe operations for stateful services

### Buffer/Cache Patterns
- Use thread-safe operations with `Lock`
- Implement value comparison to prevent unnecessary updates
- Use dictionary-based caching strategies

## Configuration

### Options Pattern
- Use strongly-typed configuration with `IOptions<T>`
- Mark required properties with `required` keyword
- Provide default values for optional settings
- Name configuration sections to match option class names

### Service Registration
- Use modular registration via extension methods
- Create domain-specific `ServiceCollectionExtensions`
- Manage service lifetimes consistently (Singleton for stateful services)
- Bind configuration in extension methods

### Feature Flags
- Use boolean `Enabled` properties in options
- Implement early exit patterns when features disabled
- Apply conditional service execution

## Testing

### Test Framework
- Use xUnit for unit and integration tests
- Use Moq for mocking dependencies
- Use FluentAssertions for assertions
- Follow AAA pattern (Arrange, Act, Assert)

### Test Organization
- Create base test classes for shared functionality
- Use fixture pattern for test setup and teardown
- Organize tests by domain

### Naming & Structure
- Name test methods with `Given_When_Then` or similar descriptive patterns
- Use `[Fact]` for single-case tests and `[Theory]` with `[InlineData]` for parameterized tests
- Verify all mocks in assertions using `VerifyAll()`

### Mock Strategy
- Mock all external dependencies
- Use service replacement via `ReplaceWithMock<T>()` extension
- Use singleton mock lifetime for stateful scenarios
- Provide explicit test data for boundary conditions

## Async & Await
- Use async/await for all I/O-bound operations
- Suffix async methods with `Async`
- Pass `CancellationToken` to all async methods
- Handle cancellation gracefully in background services

## Error Handling & Logging

### Exception Handling
- Use try-catch blocks with specific exception logging
- Provide contextual error messages with structured logging
- Implement graceful degradation (return null/empty instead of throwing)
- Never swallow exceptions without logging

### Connection Resilience
- Check connection state before operations
- Implement retry logic in background workers
- Provide DNS resolution fallback patterns

### Validation
- Use `Math.Clamp()` for numeric bounds validation
- Implement null checks with early returns
- Use type validation with pattern matching

### Logging Patterns
- Use structured logging with `ILogger<T>`
- Apply appropriate log levels (Trace, Debug, Information, Warning, Error)
- Use named parameters in log messages
- Integrate with OpenTelemetry for observability

### Activity Tracing
- Use static `ActivitySource` fields in classes
- Follow consistent naming: `ActivitySource ActivitySource = new(nameof(ClassName))`
- Use `using` statements for activity scope management

## Background Services

### Worker Pattern
- Inherit from `BackgroundService`
- Implement consistent polling loops with configurable intervals
- Handle graceful cancellation token processing
- Use `Stopwatch` for timing operations

### Resource Management
- Properly dispose of connections and resources
- Implement connection state checking
- Handle reconnection scenarios gracefully

## Integration Patterns

### Protocol Abstraction
- Create domain-specific clients (Modbus, KNX, IoT Hub)
- Use unified data models across protocols
- Implement extension methods for data transformation

### Message Transformation
- Provide type-safe conversions between domains
- Normalize enums for different systems
- Handle byte-level data manipulation patterns

## Documentation & Comments
- Use XML documentation for public APIs
- Add comments for complex logic or non-obvious code
- Document configuration options and their purposes

## Observability

### OpenTelemetry Integration
- Configure Azure Monitor integration for traces, metrics, and logs
- Set up resource configuration with service naming
- Use structured logging with OpenTelemetry

### Activity Instrumentation
- Implement consistent activity naming and scoping
- Track performance in critical paths
- Enable distributed tracing capabilities

## Miscellaneous
- Use `required` properties for record types where appropriate
- Use `internal` for types not intended for public use
- Use `readonly` for fields that are not reassigned
- Store configuration in `appsettings.json` and use `IOptions<T>` for access
- Implement feature flags using boolean `Enabled` properties
- Use consistent lifetime management for dependency injection
