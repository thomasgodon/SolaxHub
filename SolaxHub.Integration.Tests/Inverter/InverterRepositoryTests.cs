using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Modbus;
using SolaxHub.Infrastructure.Modbus.Client;
using SolaxHub.Infrastructure.Modbus.Registers;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Inverter;

/// <summary>
/// The register mapping: which register, which width, signed or not, which scale. The repository
/// reads in blocks, so the tests fill a register bank and look at the snapshot, not at requests.
/// Values are given as the bytes on the wire (two per register, high byte first).
/// </summary>
public class InverterRepositoryTests
{
    private static InverterRepository BuildRepository(ISolaxModbusClient client)
        => new(client, NullLogger<InverterRepository>.Instance);

    private static async Task<InverterSnapshot> ReadAsync(ModbusRegisterBank bank)
    {
        var snapshot = await BuildRepository(bank.Client).ReadSnapshotAsync(CancellationToken.None);
        bank.Mock.VerifyAll();
        return snapshot;
    }

    [Fact]
    public async Task Given_BatteryCapacity_Register_Should_Parse_Correctly()
    {
        // Arrange
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.BatteryCapacity, 0, 50);

        // Act
        var snapshot = await ReadAsync(bank);

        // Assert
        snapshot.Battery.Capacity.Should().Be(50);
    }

    [Theory]
    [InlineData(255, 59, -197)]
    public async Task Given_BatteryPower_Register_Should_Parse_Correctly(byte hi, byte lo, int expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.BatPowerCharge1, hi, lo);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.Power.Should().Be(expected);
    }

    [Theory]
    [InlineData(0x08, 0xFC, 230)]   // raw 2300 (0.1 V) → 230 V
    [InlineData(0x09, 0x20, 234)]   // raw 2336 → 233.6 → 234 V
    public async Task Given_GridVoltage_Register_Should_Decode_U16_In_Whole_Volts(byte hi, byte lo, int expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.GridVoltage, hi, lo);

        var snapshot = await ReadAsync(bank);

        snapshot.InverterVoltage.Should().Be((ushort)expected);
    }

    [Theory]
    [InlineData(0x00, 0x64, 100)]
    [InlineData(0xFF, 0x38, -200)]   // signed: the inverter draws from the grid side
    public async Task Given_GridPower_Register_Should_Decode_S16(byte hi, byte lo, int expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.GridPower, hi, lo);

        var snapshot = await ReadAsync(bank);

        snapshot.InverterPower.Should().Be(expected);
    }

    [Fact]
    public async Task Given_Pv_Voltage_And_Current_Registers_Should_Decode_Full_U16()
    {
        // Arrange — values above 255 prove both bytes are used
        var bank = new ModbusRegisterBank()
            .SetInputBytes(InputRegisters.PvVoltage1, 0x0E, 0x10)    // 3600 → 360.0 V
            .SetInputBytes(InputRegisters.PvCurrent1, 0x00, 0x7B)    // 123 → 12.3 A
            .SetInputBytes(InputRegisters.PvVoltage2, 0x0C, 0x80)    // 3200 → 320.0 V
            .SetInputBytes(InputRegisters.PvCurrent2, 0x01, 0x2C);   // 300 → 30.0 A

        // Act
        var snapshot = await ReadAsync(bank);

        // Assert
        snapshot.Solar.Voltage1.Should().Be(3600);
        snapshot.Solar.Current1.Should().Be(123);
        snapshot.Solar.Voltage2.Should().Be(3200);
        snapshot.Solar.Current2.Should().Be(300);
    }

    [Theory]
    [InlineData(0, InverterStatus.WaitMode)]
    [InlineData(1, InverterStatus.CheckMode)]
    [InlineData(2, InverterStatus.NormalMode)]
    [InlineData(4, InverterStatus.PermanentFaultMode)]
    [InlineData(9, InverterStatus.IdleMode)]
    [InlineData(13, InverterStatus.GenRunMode)]
    public async Task Given_RunMode_Register_Should_Parse_InverterStatus(byte rawValue, InverterStatus expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.RunMode, 0, rawValue);

        var snapshot = await ReadAsync(bank);

        snapshot.Status.Should().Be(expected);
    }

    [Theory]
    [InlineData(0, LockState.Locked)]
    [InlineData(1, LockState.Unlocked)]
    [InlineData(2, LockState.UnlockedAdvanced)]
    public async Task Given_LockState_Register_Should_Parse_Correctly(byte rawValue, LockState expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.LockState, 0, rawValue);

        var snapshot = await ReadAsync(bank);

        snapshot.LockState.Should().Be(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]   // not a known state: the enum falls back to Locked, the raw code is kept
    public async Task Given_LockState_Register_Should_Keep_The_Raw_Code(byte rawValue)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.LockState, 0, rawValue);

        var snapshot = await ReadAsync(bank);

        snapshot.LockStateCode.Should().Be(rawValue);
    }

    [Theory]
    [InlineData(0, InverterUseMode.SelfUse)]
    [InlineData(1, InverterUseMode.FeedInPriority)]
    [InlineData(2, InverterUseMode.BackUp)]
    [InlineData(3, InverterUseMode.ForceTimeUse)]
    [InlineData(4, InverterUseMode.Unknown)]
    [InlineData(5, InverterUseMode.Unknown)]
    public async Task Given_UseMode_Register_Should_Keep_The_Raw_Code_Next_To_The_Enum(byte rawValue, InverterUseMode expected)
    {
        var bank = new ModbusRegisterBank().SetHolding(HoldingRegisters.SolarChargerUseMode, rawValue);

        var snapshot = await ReadAsync(bank);

        // The enum (what KNX and UDP send) is unchanged; the raw code is what MQTT publishes.
        snapshot.UseMode.Should().Be(expected);
        snapshot.UseModeCode.Should().Be(rawValue);
    }

    [Fact]
    public async Task Given_A_Value_In_Input_Register_0x8B_Should_Not_Take_It_For_The_Use_Mode()
    {
        // Arrange — on a real inverter input 0x8B stays 0 whatever the mode; here it is the odd one out
        var bank = new ModbusRegisterBank()
            .SetInput(0x008B, 3)
            .SetHolding(HoldingRegisters.SolarChargerUseMode, 1);

        // Act
        var snapshot = await ReadAsync(bank);

        // Assert
        snapshot.UseMode.Should().Be(InverterUseMode.FeedInPriority);
        snapshot.UseModeCode.Should().Be(1);
    }

    [Fact]
    public async Task Given_A_Refused_Use_Mode_Register_Should_Fail_The_Poll()
    {
        // Arrange — KNX, UDP and the MQTT "write only when different" check all need the use mode
        var bank = new ModbusRegisterBank();
        bank.RefusedHolding.Add(HoldingRegisters.SolarChargerUseMode);

        // Act
        var act = () => BuildRepository(bank.Client).ReadSnapshotAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<RegisterUnavailableException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Given_A_Use_Mode_Code_Should_Write_That_Very_Value_To_The_Use_Mode_Register(ushort code)
    {
        // Arrange
        var clientMock = new Mock<ISolaxModbusClient>();
        clientMock.Setup(c => c.WriteSingleRegisterAsync(
                WriteRegisters.SolarChargerUseMode,
                It.Is<byte[]>(b => BitConverter.ToUInt16(b) == code),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var repo = BuildRepository(clientMock.Object);

        // Act
        await repo.SetUseModeCodeAsync(code, CancellationToken.None);

        // Assert — one write, the register value unchanged (no renumbering through the enum)
        clientMock.VerifyAll();
        clientMock.Verify(c => c.WriteSingleRegisterAsync(
            It.IsAny<ushort>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x19 }, 2.5)]   // raw 25 → 2.5 kWh
    [InlineData(new byte[] { 0x01, 0x2C }, 30.0)]  // raw 300 → 30.0 kWh (a one-byte read would give 4.4)
    public async Task Given_SolarEnergyToday_Register_Should_Decode_BigEndian_U16_Scale_0_1(byte[] wireBytes, double expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.SolarEnergyToday, wireBytes);

        var snapshot = await ReadAsync(bank);

        snapshot.Solar.EnergyToday.Should().Be(expected);
    }

    [Fact]
    public async Task Given_SolarEnergyTotal_Register_Should_Decode_SwappedWord_Scale_0_1()
    {
        // reg0 (low word) = 0xA37B, reg1 (high word) = 0x0001
        // raw = 0x0001_A37B = 107387 → × 0.1 = 10738.7 kWh
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.SolarEnergyTotal, 0xA3, 0x7B, 0x00, 0x01);

        var snapshot = await ReadAsync(bank);

        snapshot.Solar.EnergyTotal.Should().Be(10738.7);
    }

    [Fact]
    public async Task Given_FeedInEnergy_Register_Should_Decode_SwappedWord_Scale_0_01()
    {
        // reg0 (low word) = 0x2710, reg1 (high word) = 0x0000 → raw = 10000 → × 0.01 = 100.0 kWh
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.FeedInEnergy, 0x27, 0x10, 0x00, 0x00);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.FeedInEnergy.Should().Be(100.0);
    }

    [Fact]
    public async Task Given_ConsumeEnergyTotal_Register_Should_Decode_SwappedWord_Scale_0_01()
    {
        // reg0 (low word) = 0x86A0, reg1 (high word) = 0x0001 → raw = 0x0001_86A0 = 100000 → × 0.01 = 1000.0 kWh
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.ConsumeEnergyTotal, 0x86, 0xA0, 0x00, 0x01);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.ConsumeEnergy.Should().Be(1000.0);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0xF4, 0x00, 0x00 }, 500)]      // exporting 500 W
    [InlineData(new byte[] { 0xFD, 0xFB, 0xFF, 0xFF }, -517)]     // importing 517 W: both words carry the sign
    public async Task Given_FeedInPower_Registers_Should_Decode_SwappedWord_S32(byte[] wireBytes, int expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.FeedInPower, wireBytes);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.FeedInPower.Should().Be(expected);
    }

    // Battery lifetime totals are U32 (LSB register first), ×0.1 kWh. A single-register U16 read
    // wrapped at 6553.5 kWh (seen in production: 6525.4 → 3.2 kWh).
    public static TheoryData<byte[], double> BatteryEnergyTotalCases => new()
    {
        { new byte[] { 0xFE, 0xE6, 0x00, 0x00 }, 6525.4 },        // raw 65254 (< 65536): low word only
        { new byte[] { 0x29, 0x61, 0x00, 0x01 }, 7612.9 },        // raw 0x0001_2961 = 76129 (> 65535)
        { new byte[] { 0x00, 0x00, 0x80, 0x00 }, 214748364.8 },   // raw 0x8000_0000 = 2^31: must not go negative
        { new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 429496729.5 },   // raw 0xFFFF_FFFF = uint.MaxValue
    };

    [Theory]
    [MemberData(nameof(BatteryEnergyTotalCases))]
    public async Task Given_BatteryOutputEnergyTotal_Registers_Should_Decode_SwappedWord_U32_Scale_0_1(byte[] wireBytes, double expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.OutputEnergyChargeTotal, wireBytes);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.OutputTotal.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(BatteryEnergyTotalCases))]
    public async Task Given_BatteryInputEnergyTotal_Registers_Should_Decode_SwappedWord_U32_Scale_0_1(byte[] wireBytes, double expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.InputEnergyChargeTotal, wireBytes);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.InputTotal.Should().Be(expected);
    }

    [Fact]
    public async Task Given_Neighbouring_Battery_Counters_Should_Not_Bleed_Into_Each_Other()
    {
        // 0x1D-0x1E discharge total, 0x1F BMS warning, 0x20 discharge today, 0x21-0x22 charge total, 0x23 charge today
        var bank = new ModbusRegisterBank()
            .SetInput(InputRegisters.OutputEnergyChargeTotal, 32330, 0)
            .SetInput(InputRegisters.BmsWarning, 7)
            .SetInput(InputRegisters.OutputEnergyChargeToday, 12)
            .SetInput(InputRegisters.InputEnergyChargeTotal, 10804, 1)
            .SetInput(InputRegisters.InputEnergyChargeToday, 15);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.OutputTotal.Should().Be(3233.0);
        snapshot.Faults.BmsWarning.Should().Be(7);
        snapshot.Battery.OutputToday.Should().Be(1.2);
        snapshot.Battery.InputTotal.Should().Be(7634.0);
        snapshot.Battery.InputToday.Should().Be(1.5);
    }

    [Fact]
    public async Task Given_PvPower2_Register_Should_Decode_BigEndian_U16()
    {
        // raw 0x0BB8 = 3000 W
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.PowerDc2, 0x0B, 0xB8);

        var snapshot = await ReadAsync(bank);

        snapshot.Solar.Power2.Should().Be(3000);
    }

    [Fact]
    public async Task Given_BatteryVoltage_Register_Should_Decode_S16_Raw()
    {
        // raw 0x1400 = 5120 → /10 = 512.0 V on Gen4 (handler scales; repo stores raw 0.1V units)
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.BatteryVoltage, 0x14, 0x00);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.Voltage.Should().Be(5120);
    }

    [Theory]
    [InlineData(0x00, 0x32, (short)50)]    // raw 50 → 5.0 A
    [InlineData(0xFF, 0x9C, (short)-100)]  // raw -100 → -10.0 A (discharging)
    public async Task Given_BatteryCurrent_Register_Should_Decode_S16(byte hi, byte lo, short expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.BatteryCurrent, hi, lo);

        var snapshot = await ReadAsync(bank);

        snapshot.Battery.Current.Should().Be(expected);
    }

    [Fact]
    public async Task Given_BatteryTemperature_Register_Should_Decode_Whole_Signed_Degrees()
    {
        // Input 0x18: 22 °C as 0x0016; a frost reading is negative
        var warm = await ReadAsync(new ModbusRegisterBank().SetInput(0x0018, 22));
        var frost = await ReadAsync(new ModbusRegisterBank().SetInput(0x0018, 0xFFFD));

        warm.Battery.Temperature.Should().Be(22);
        frost.Battery.Temperature.Should().Be(-3);
    }

    [Fact]
    public async Task Given_GridFrequency_Register_Should_Decode_U16()
    {
        // raw 0x1388 = 5000 → /100 = 50.00 Hz (handler scales; repo stores raw 0.01Hz units)
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.GridFrequency, 0x13, 0x88);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.Frequency.Should().Be(5000);
    }

    [Theory]
    [InlineData(0x00, 0x28, (short)40)]    // raw 40 → 40 °C
    [InlineData(0xFF, 0xFB, (short)-5)]    // raw -5 → -5 °C
    public async Task Given_InverterTemperature_Register_Should_Decode_Signed(byte hi, byte lo, short expected)
    {
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.InverterTemperature, hi, lo);

        var snapshot = await ReadAsync(bank);

        snapshot.InverterTemperature.Should().Be(expected);
    }

    [Fact]
    public async Task Given_EpsFrequency_Register_Should_Decode_U16()
    {
        // raw 0x1388 = 5000 → /100 = 50.00 Hz
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.EpsFrequency, 0x13, 0x88);

        var snapshot = await ReadAsync(bank);

        snapshot.Eps.Frequency.Should().Be(5000);
    }

    [Fact]
    public async Task Given_InverterFault_Register_Should_Decode_SwappedWord_U32()
    {
        // reg0 (low word) = 0x0002, reg1 (high word) = 0x0001 → raw = 0x0001_0002 = 65538
        var bank = new ModbusRegisterBank().SetInputBytes(InputRegisters.InverterFault, 0x00, 0x02, 0x00, 0x01);

        var snapshot = await ReadAsync(bank);

        snapshot.Faults.InverterFault.Should().Be(65538u);
        snapshot.Faults.HasFault.Should().BeTrue();
    }

    [Fact]
    public async Task Given_Serial_And_Registration_Code_Should_Decode_Ascii_As_Sent()
    {
        var bank = new ModbusRegisterBank()
            .SetHoldingText(HoldingRegisters.SeriesNumber, TestSnapshots.X1Serial)
            .SetHoldingText(HoldingRegisters.RegistrationCodeLan, "SXABCDEFGH");

        var snapshot = await ReadAsync(bank);

        snapshot.SerialNumber.Should().Be(TestSnapshots.X1Serial);
        snapshot.RegistrationCode.Should().Be("SXABCDEFGH");
    }

    [Fact]
    public async Task Given_A_Single_Phase_Serial_Should_Not_Read_The_Phase_Registers()
    {
        var bank = new ModbusRegisterBank().SetHoldingText(HoldingRegisters.SeriesNumber, TestSnapshots.X1Serial);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.PhaseR.Should().BeNull();
        bank.Requests.Should().NotContain(r =>
            r.Kind == RegisterKind.Input && r.Address <= InputRegisters.GridCurrentR && InputRegisters.GridCurrentR < r.End);
    }

    [Fact]
    public async Task Given_A_Three_Phase_Serial_Should_Decode_Current_And_Power_Per_Phase()
    {
        var bank = new ModbusRegisterBank()
            .SetHoldingText(HoldingRegisters.SeriesNumber, "H34A10I1234567")
            .SetInput(InputRegisters.GridCurrentR, 21).SetInput(InputRegisters.GridPowerR, 480)
            .SetInput(InputRegisters.GridCurrentS, 0xFFF6).SetInput(InputRegisters.GridPowerS, 0xFF38)   // -1.0 A, -200 W
            .SetInput(InputRegisters.GridCurrentT, 5).SetInput(InputRegisters.GridPowerT, 110);

        var snapshot = await ReadAsync(bank);

        snapshot.Grid.PhaseR.Should().Be(new GridPhase(21, 480));
        snapshot.Grid.PhaseS.Should().Be(new GridPhase(-10, -200));
        snapshot.Grid.PhaseT.Should().Be(new GridPhase(5, 110));
    }

    [Fact]
    public async Task Given_One_Poll_Should_Need_A_Handful_Of_Requests_Not_One_Per_Value()
    {
        var bank = new ModbusRegisterBank();

        await ReadAsync(bank);

        // One request per value used to be 40, and the register catalogue has more than doubled the values.
        bank.Requests.Should().HaveCountLessThanOrEqualTo(14, "that is {0}", string.Join(", ", bank.Requests));
        bank.Requests.Should().OnlyContain(r => r.Count <= RegisterBlockReader.MaxBlockSize);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    public async Task Given_The_Protocol_Version_Register_Should_Carry_It_In_The_Snapshot(ushort version)
    {
        var bank = new ModbusRegisterBank().SetHolding(HoldingRegisters.ModbusProtocolVersion, version);

        var snapshot = await ReadAsync(bank);

        snapshot.ModbusProtocolVersion.Should().Be(version);
    }

    [Fact]
    public async Task Given_A_Firmware_Without_Protocol_Version_And_Registration_Code_Should_Still_Deliver_Everything_Else()
    {
        // Arrange — two optional registers this firmware does not have
        var bank = new ModbusRegisterBank()
            .SetHoldingText(HoldingRegisters.SeriesNumber, TestSnapshots.X1Serial)
            .SetInput(InputRegisters.BatteryCapacity, 77);
        bank.RefusedHolding.Add(HoldingRegisters.ModbusProtocolVersion);
        bank.RefusedHolding.Add(HoldingRegisters.RegistrationCodeLan);

        // Act
        var snapshot = await ReadAsync(bank);

        // Assert
        snapshot.ModbusProtocolVersion.Should().BeNull();
        snapshot.RegistrationCode.Should().BeEmpty();
        snapshot.SerialNumber.Should().Be(TestSnapshots.X1Serial);
        snapshot.Battery.Capacity.Should().Be(77);
    }

    [Fact]
    public async Task Given_A_Refused_Register_The_Outputs_Need_Should_Fail_The_Poll_And_Name_It()
    {
        // Arrange — the state of charge is not optional
        var bank = new ModbusRegisterBank();
        bank.RefusedInput.Add(InputRegisters.BatteryCapacity);

        // Act
        var act = () => BuildRepository(bank.Client).ReadSnapshotAsync(CancellationToken.None);

        // Assert
        (await act.Should().ThrowAsync<RegisterUnavailableException>()).WithMessage("*input register 0x001C*");
    }

    [Fact]
    public async Task Given_A_Broken_Connection_Should_Fail_The_Poll_With_That_Error()
    {
        var bank = new ModbusRegisterBank { TransportFailure = new IOException("connection reset") };

        var act = () => BuildRepository(bank.Client).ReadSnapshotAsync(CancellationToken.None);

        await act.Should().ThrowAsync<IOException>();
        bank.Requests.Should().HaveCount(1, "a dead connection is not probed register by register");
    }
}
