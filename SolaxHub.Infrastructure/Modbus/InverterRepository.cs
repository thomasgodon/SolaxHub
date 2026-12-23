using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Modbus.Registers;

namespace SolaxHub.Infrastructure.Modbus;

internal sealed class InverterRepository : IInverterRepository
{
    private const RegisterKind Input = RegisterKind.Input;
    private const RegisterKind Holding = RegisterKind.Holding;

    // Every field one poll reads. The block reader turns them into a handful of requests.
    private static readonly RegisterField[] HoldingFields =
    [
        new(Holding, HoldingRegisters.SeriesNumber, 7),
        new(Holding, HoldingRegisters.ModbusProtocolVersion),
        new(Holding, HoldingRegisters.SolarChargerUseMode),
        new(Holding, HoldingRegisters.RegistrationCodeLan, 5),
    ];

    private static readonly RegisterField[] InputFields =
    [
        new(Input, InputRegisters.GridVoltage),
        new(Input, InputRegisters.GridCurrent),
        new(Input, InputRegisters.GridPower),
        new(Input, InputRegisters.PvVoltage1),
        new(Input, InputRegisters.PvVoltage2),
        new(Input, InputRegisters.PvCurrent1),
        new(Input, InputRegisters.PvCurrent2),
        new(Input, InputRegisters.GridFrequency),
        new(Input, InputRegisters.InverterTemperature),
        new(Input, InputRegisters.RunMode),
        new(Input, InputRegisters.PowerDc1),
        new(Input, InputRegisters.PowerDc2),
        new(Input, InputRegisters.BatteryVoltage),
        new(Input, InputRegisters.BatteryCurrent),
        new(Input, InputRegisters.BatPowerCharge1),
        new(Input, InputRegisters.BatteryCapacity),
        new(Input, InputRegisters.OutputEnergyChargeTotal, 2),
        new(Input, InputRegisters.BmsWarning),
        new(Input, InputRegisters.OutputEnergyChargeToday),
        new(Input, InputRegisters.InputEnergyChargeTotal, 2),
        new(Input, InputRegisters.InputEnergyChargeToday),
        new(Input, InputRegisters.InverterFault, 2),
        new(Input, InputRegisters.ChargerFault),
        new(Input, InputRegisters.ManagerFault),
        new(Input, InputRegisters.FeedInPower, 2),
        new(Input, InputRegisters.FeedInEnergy, 2),
        new(Input, InputRegisters.ConsumeEnergyTotal, 2),
        new(Input, InputRegisters.EpsVoltage),
        new(Input, InputRegisters.EpsCurrent),
        new(Input, InputRegisters.EpsPower),
        new(Input, InputRegisters.EpsFrequency),
        new(Input, InputRegisters.LockState),
        new(Input, InputRegisters.BatteryTemperature),
        new(Input, InputRegisters.SolarEnergyTotal, 2),
        new(Input, InputRegisters.SolarEnergyToday),
        new(Input, InputRegisters.RadiatorTemperature),
        new(Input, InputRegisters.ModbusPowerControl),
    ];

    // Per-phase grid data exists on three-phase (X3) inverters only.
    private static readonly RegisterField[] ThreePhaseInputFields =
    [
        .. InputFields,
        new(Input, InputRegisters.GridCurrentR),
        new(Input, InputRegisters.GridPowerR),
        new(Input, InputRegisters.GridCurrentS),
        new(Input, InputRegisters.GridPowerS),
        new(Input, InputRegisters.GridCurrentT),
        new(Input, InputRegisters.GridPowerT),
    ];

    private static readonly TimeSpan StatisticsInterval = TimeSpan.FromMinutes(5);

    private readonly ISolaxModbusClient _client;
    private readonly RegisterBlockReader _reader;
    private readonly ILogger<InverterRepository> _logger;

    private ushort? _protocolVersion;
    private int _loggedConnection = -1;

    // The catalogue values of the inverter at hand; they only change with the inverter.
    private (bool ThreePhase, ushort ProtocolVersion, RegisterValue[] Values)? _catalogue;
    private long _statisticsStarted = Stopwatch.GetTimestamp();
    private long _statisticsRequests;
    private int _polls;
    private double _totalMilliseconds;
    private double _slowestMilliseconds;

    public InverterRepository(ISolaxModbusClient client, ILogger<InverterRepository> logger)
    {
        _client = client;
        _logger = logger;
        _reader = new RegisterBlockReader(client, logger);
    }

    public async Task<InverterSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var image = new RegisterImage();

        // Holding registers first: the serial number says whether the per-phase registers exist,
        // the protocol version which registers of the catalogue this firmware has.
        await _reader.ReadAsync(image, Holding, HoldingFields, cancellationToken);
        string serialNumber = image.Ascii(Holding, HoldingRegisters.SeriesNumber, 7);
        bool threePhase = IsThreePhaseSerial(serialNumber);
        var catalogue = CatalogueFor(threePhase, ProtocolVersion(image) ?? 0);

        var holding = catalogue.Where(v => v.Kind is Holding).Select(v => v.Field).ToArray();
        if (holding.Length > 0)
            await _reader.ReadAsync(image, Holding, holding, cancellationToken);

        RegisterField[] input =
        [
            .. threePhase ? ThreePhaseInputFields : InputFields,
            .. catalogue.Where(v => v.Kind is Input).Select(v => v.Field)
        ];
        await _reader.ReadAsync(image, Input, input, cancellationToken);

        var snapshot = Decode(image, serialNumber, threePhase) with { Readings = Readings(image, catalogue, threePhase) };
        LogRegisters(image);
        RecordPoll(Stopwatch.GetElapsedTime(started), snapshot.ModbusProtocolVersion);
        return snapshot;
    }

    /// <summary>
    /// Register values to domain values. A register today's outputs cannot do without throws when
    /// the inverter did not deliver it (the poll fails, as it always did); the registration code
    /// and the protocol version may be missing.
    /// </summary>
    private static InverterSnapshot Decode(RegisterImage image, string serialNumber, bool threePhase)
    {
        // Registration code: 5 registers of ASCII
        string registrationCode = image.Has(Holding, HoldingRegisters.RegistrationCodeLan, 5)
            ? image.Ascii(Holding, HoldingRegisters.RegistrationCodeLan, 5)
            : string.Empty;

        ushort? protocolVersion = ProtocolVersion(image);

        // Grid voltage (InverterVoltage): register in 0.1 V; domain value in whole volts
        ushort inverterVoltage = (ushort)Math.Round(image.U16(Input, InputRegisters.GridVoltage) / 10.0);

        // Grid power (InverterPower), signed
        int inverterPower = image.S16(Input, InputRegisters.GridPower);

        // Run mode (InverterStatus)
        var status = (InverterStatus)(image.U16(Input, InputRegisters.RunMode) + 100);

        // Lock state and use mode: the raw register value next to the enum. The use mode is read
        // back from the holding registers: input 0x8B does not follow a mode change.
        ushort lockStateCode = image.U16(Input, InputRegisters.LockState);
        ushort useModeCode = image.U16(Holding, HoldingRegisters.SolarChargerUseMode);

        var battery = new BatteryState(
            Power: image.S16(Input, InputRegisters.BatPowerCharge1),
            Capacity: (byte)image.U16(Input, InputRegisters.BatteryCapacity),
            // Energy counters: 0.1 kWh steps; the totals are U32
            OutputToday: Math.Round(image.U16(Input, InputRegisters.OutputEnergyChargeToday) * 0.1, 2),
            InputToday: Math.Round(image.U16(Input, InputRegisters.InputEnergyChargeToday) * 0.1, 2),
            OutputTotal: Math.Round(image.U32(Input, InputRegisters.OutputEnergyChargeTotal) * 0.1, 2),
            InputTotal: Math.Round(image.U32(Input, InputRegisters.InputEnergyChargeTotal) * 0.1, 2),
            Voltage: image.S16(Input, InputRegisters.BatteryVoltage),
            Current: image.S16(Input, InputRegisters.BatteryCurrent),
            Temperature: image.S16(Input, InputRegisters.BatteryTemperature));

        var solar = new SolarState(
            Voltage1: image.U16(Input, InputRegisters.PvVoltage1),
            Current1: image.U16(Input, InputRegisters.PvCurrent1),
            Power1: image.U16(Input, InputRegisters.PowerDc1),
            EnergyToday: Math.Round(image.U16(Input, InputRegisters.SolarEnergyToday) * 0.1, 2),
            EnergyTotal: Math.Round(image.U32(Input, InputRegisters.SolarEnergyTotal) * 0.1, 2),
            Voltage2: image.U16(Input, InputRegisters.PvVoltage2),
            Current2: image.U16(Input, InputRegisters.PvCurrent2),
            Power2: image.U16(Input, InputRegisters.PowerDc2));

        var grid = new GridState(
            // Signed 32-bit: positive = export
            FeedInPower: image.S32(Input, InputRegisters.FeedInPower),
            // The two grid counters count in 0.01 kWh
            FeedInEnergy: Math.Round(image.U32(Input, InputRegisters.FeedInEnergy) * 0.01, 2),
            ConsumeEnergy: Math.Round(image.U32(Input, InputRegisters.ConsumeEnergyTotal) * 0.01, 2),
            Frequency: image.U16(Input, InputRegisters.GridFrequency),
            Current: image.S16(Input, InputRegisters.GridCurrent),
            PhaseR: threePhase ? Phase(image, InputRegisters.GridCurrentR, InputRegisters.GridPowerR) : null,
            PhaseS: threePhase ? Phase(image, InputRegisters.GridCurrentS, InputRegisters.GridPowerS) : null,
            PhaseT: threePhase ? Phase(image, InputRegisters.GridCurrentT, InputRegisters.GridPowerT) : null);

        // EPS (off-grid / backup) output
        var eps = new EpsState(
            image.U16(Input, InputRegisters.EpsVoltage),
            image.U16(Input, InputRegisters.EpsCurrent),
            image.U16(Input, InputRegisters.EpsPower),
            image.U16(Input, InputRegisters.EpsFrequency));

        // Fault / warning codes (the inverter fault is U32; the rest are U16)
        var faults = new FaultState(
            image.U32(Input, InputRegisters.InverterFault),
            image.U16(Input, InputRegisters.ChargerFault),
            image.U16(Input, InputRegisters.ManagerFault),
            image.U16(Input, InputRegisters.BmsWarning));

        return new InverterSnapshot(
            SerialNumber: serialNumber,
            Status: status,
            UseMode: useModeCode.ToInverterUseMode(),
            LockState: lockStateCode.ToLockState(),
            PowerControlMode: (PowerControlMode)image.U16(Input, InputRegisters.ModbusPowerControl),
            Battery: battery,
            Solar: solar,
            Grid: grid,
            InverterPower: inverterPower,
            InverterVoltage: inverterVoltage,
            RegistrationCode: registrationCode,
            InverterTemperature: image.S16(Input, InputRegisters.InverterTemperature),
            RadiatorTemperature: image.S16(Input, InputRegisters.RadiatorTemperature),
            Eps: eps,
            Faults: faults,
            UseModeCode: useModeCode,
            LockStateCode: lockStateCode,
            ModbusProtocolVersion: protocolVersion
        );
    }

    private static ushort? ProtocolVersion(RegisterImage image)
        => image.Has(Holding, HoldingRegisters.ModbusProtocolVersion)
            ? image.U16(Holding, HoldingRegisters.ModbusProtocolVersion)
            : null;

    private RegisterValue[] CatalogueFor(bool threePhase, ushort protocolVersion)
    {
        if (_catalogue is { } known && known.ThreePhase == threePhase && known.ProtocolVersion == protocolVersion)
            return known.Values;

        var values = RegisterCatalog.For(threePhase, protocolVersion).ToArray();
        _catalogue = (threePhase, protocolVersion, values);
        return values;
    }

    /// <summary>
    /// The catalogue values this poll delivered, by key. A value whose register the inverter
    /// refuses is left out: no output offers it.
    /// </summary>
    private static Dictionary<string, InverterReading> Readings(RegisterImage image, RegisterValue[] catalogue, bool threePhase)
    {
        var readings = new Dictionary<string, InverterReading>(catalogue.Length, StringComparer.Ordinal);
        foreach (var value in catalogue)
        {
            if (image.Has(value.Field))
                readings[value.Key] = value.Decode(image, threePhase);
        }

        return readings;
    }

    /// <summary>
    /// With debug logging, once per connection: every register the poll delivered, raw. That is
    /// what a wrong value is checked against. The serial number and the registration codes are
    /// left out (a registration code pairs the inverter with a cloud account).
    /// </summary>
    private void LogRegisters(RegisterImage image)
    {
        if (_loggedConnection == _client.ConnectionCount || _logger.IsEnabled(LogLevel.Debug) is false)
            return;

        _loggedConnection = _client.ConnectionCount;
        foreach (var line in image.Dump(Holding, a => a <= 0x0006 || a is >= 0x00AA and <= 0x00B3))
            _logger.LogDebug("Holding registers {Registers}", line);
        foreach (var line in image.Dump(Input, _ => false))
            _logger.LogDebug("Input registers {Registers}", line);
    }

    /// <summary>One grid phase (current + power) of a three-phase inverter.</summary>
    private static GridPhase Phase(RegisterImage image, ushort currentRegister, ushort powerRegister)
        => new(image.S16(Input, currentRegister), image.S16(Input, powerRegister));

    /// <summary>Three-phase (X3) inverters have serial prefix "H34"; single-phase (X1) use "H4x"/"H1x".</summary>
    private static bool IsThreePhaseSerial(string serialNumber) => serialNumber.StartsWith("H34");

    /// <summary>
    /// Says once which protocol version the inverter speaks, and every few minutes how long a poll
    /// takes and how many requests it needs: the two numbers that show whether one poll per second
    /// is within reach.
    /// </summary>
    private void RecordPoll(TimeSpan duration, ushort? protocolVersion)
    {
        if (protocolVersion != _protocolVersion)
        {
            _protocolVersion = protocolVersion;
            _logger.LogInformation("The inverter reports Modbus protocol version {ProtocolVersion}",
                protocolVersion?.ToString() ?? "unknown");
        }

        _polls++;
        _totalMilliseconds += duration.TotalMilliseconds;
        _slowestMilliseconds = Math.Max(_slowestMilliseconds, duration.TotalMilliseconds);
        _logger.LogDebug("Poll took {Duration:F0} ms", duration.TotalMilliseconds);

        if (Stopwatch.GetElapsedTime(_statisticsStarted) < StatisticsInterval)
            return;

        var requests = _reader.RequestCount - _statisticsRequests;
        _logger.LogInformation(
            "{Polls} polls: {Requests:F1} requests each, {Average:F0} ms on average, slowest {Slowest:F0} ms",
            _polls, (double)requests / _polls, _totalMilliseconds / _polls, _slowestMilliseconds);

        _statisticsStarted = Stopwatch.GetTimestamp();
        _statisticsRequests = _reader.RequestCount;
        _polls = 0;
        _totalMilliseconds = 0;
        _slowestMilliseconds = 0;
    }

    public async Task SetLockStateAsync(LockState state, CancellationToken cancellationToken)
    {
        byte[] value = BitConverter.GetBytes((ushort)state);
        await _client.WriteSingleRegisterAsync(WriteRegisters.UnlockPassword, value, cancellationToken);
    }

    public async Task SetUseModeAsync(InverterUseMode mode, CancellationToken cancellationToken)
    {
        await _client.WriteSingleRegisterAsync(WriteRegisters.SolarChargerUseMode,
            BitConverter.GetBytes((ushort)mode), cancellationToken);
    }

    public async Task SetUseModeCodeAsync(ushort code, CancellationToken cancellationToken)
    {
        // The register value as it is: what is written here is what SolarChargerUseMode reads back.
        await _client.WriteSingleRegisterAsync(WriteRegisters.SolarChargerUseMode,
            BitConverter.GetBytes(code), cancellationToken);
    }

    public async Task SetPowerControlAsync(PowerControlMode mode, int chargeDischargePower, CancellationToken cancellationToken)
    {
        var registers = BuildRegisterBlock(mode, chargeDischargePower);
        await _client.WriteMultipleRegistersAsync(WriteRegisters.PowerControl, registers, cancellationToken);
    }

    private static ushort[] BuildRegisterBlock(PowerControlMode mode, int chargeDischargePower)
    {
        const ushort defaultDuration = 60;
        const ushort waitTimeout = 90; // watchdog: inverter exits VPP if no new command arrives within this many seconds

        // Mode 1 (PowerControlMode): GridWTarget at 0x7E–0x7F (LSB first, standard word order).
        //   Positive = import from grid; battery adjusts to cover the gap.
        bool useActivePower = mode == PowerControlMode.PowerControlMode;

        return
        [
            (ushort)mode,                                                                    // 0x7C: VPP mode
            1,                                                                               // 0x7D: TargetSetType=Reset (0=invalid, 1=Reset, 2=Update cumulative)
            useActivePower ? (ushort)(chargeDischargePower & 0xFFFF) : (ushort)0,           // 0x7E: GridWTarget LSB (Mode 1)
            useActivePower ? (ushort)((chargeDischargePower >> 16) & 0xFFFF) : (ushort)0,   // 0x7F: GridWTarget MSB (Mode 1)
            0,                                                                               // 0x80: reactive power LSB
            0,                                                                               // 0x81: reactive power MSB
            defaultDuration,                                                                 // 0x82: ExecDuration (seconds)
            0,                                                                               // 0x83: target SOC
            0,                                                                               // 0x84: target energy LSB
            0,                                                                               // 0x85: target energy MSB
            0,                                                                               // 0x86: unused
            0,                                                                               // 0x87: unused
            waitTimeout,                                                                     // 0x88: WaitTimeout (watchdog, seconds)
        ];
    }

    public async Task SetBatteryMaxDischargeCurrentAsync(double amps, CancellationToken cancellationToken)
    {
        ushort scaledValue = (ushort)Math.Clamp(amps, 0, ushort.MaxValue);
        await _client.WriteSingleRegisterAsync(WriteRegisters.BatteryMaxDischargeCurrent,
            BitConverter.GetBytes(scaledValue), cancellationToken);
    }
}

file static class InverterRepositoryExtensions
{
    public static LockState ToLockState(this ushort value) => value switch
    {
        1 => LockState.Unlocked,
        2 => LockState.UnlockedAdvanced,
        _ => LockState.Locked
    };

    public static InverterUseMode ToInverterUseMode(this ushort value) => value switch
    {
        0 => InverterUseMode.SelfUse,
        1 => InverterUseMode.FeedInPriority,
        2 => InverterUseMode.BackUp,
        3 => InverterUseMode.ForceTimeUse,
        _ => InverterUseMode.Unknown
    };
}
