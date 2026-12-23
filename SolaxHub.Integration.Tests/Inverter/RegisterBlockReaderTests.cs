using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SolaxHub.Infrastructure.Modbus.Registers;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;

namespace SolaxHub.Integration.Tests.Inverter;

/// <summary>
/// The block reader: few requests for many registers, and a register the firmware does not have
/// costs a search once, not a failed poll every second.
/// </summary>
public class RegisterBlockReaderTests
{
    private const RegisterKind Input = RegisterKind.Input;
    private const RegisterKind Holding = RegisterKind.Holding;

    private static RegisterBlockReader Reader(ModbusRegisterBank bank) => new(bank.Client, NullLogger.Instance);

    private static RegisterField In(ushort address, ushort count = 1) => new(Input, address, count);

    private static async Task<RegisterImage> ReadAsync(RegisterBlockReader reader, RegisterKind kind, params RegisterField[] wanted)
    {
        var image = new RegisterImage();
        await reader.ReadAsync(image, kind, wanted, CancellationToken.None);
        return image;
    }

    [Fact]
    public async Task Given_Fields_Close_Together_Then_They_Go_Out_As_One_Request()
    {
        // Arrange
        var bank = new ModbusRegisterBank().SetInput(0x10, 11).SetInput(0x12, 22, 33).SetInput(0x1F, 44);

        // Act — given out of order on purpose
        var image = await ReadAsync(Reader(bank), Input, In(0x1F), In(0x10), In(0x12, 2));

        // Assert
        bank.Requests.Should().Equal(In(0x10, 16));
        image.U16(Input, 0x10).Should().Be(11);
        image.U32(Input, 0x12).Should().Be(22 | (33u << 16));
        image.U16(Input, 0x1F).Should().Be(44);
    }

    [Fact]
    public async Task Given_A_Wide_Gap_Then_It_Is_Not_Spanned()
    {
        var bank = new ModbusRegisterBank();
        ushort far = 0x10 + 1 + RegisterBlockReader.MaxGap + 1;

        await ReadAsync(Reader(bank), Input, In(0x10), In(far));

        bank.Requests.Should().Equal(In(0x10), In(far));
    }

    [Fact]
    public async Task Given_A_Gap_Of_Exactly_The_Limit_Then_It_Is_Spanned()
    {
        var bank = new ModbusRegisterBank();
        ushort near = 0x10 + 1 + RegisterBlockReader.MaxGap;

        await ReadAsync(Reader(bank), Input, In(0x10), In(near));

        bank.Requests.Should().Equal(In(0x10, (ushort)(RegisterBlockReader.MaxGap + 2)));
    }

    [Fact]
    public async Task Given_More_Registers_Than_One_Request_May_Carry_Then_They_Are_Split_Without_Cutting_A_Field()
    {
        // Arrange — 75 two-register fields: 150 consecutive registers
        var bank = new ModbusRegisterBank();
        var wanted = Enumerable.Range(0, 75).Select(i => In((ushort)(2 * i), 2)).ToArray();

        // Act
        await ReadAsync(Reader(bank), Input, wanted);

        // Assert
        bank.Requests.Should().Equal(In(0, 100), In(100, 50));
    }

    [Fact]
    public async Task Given_Input_And_Holding_Fields_Then_Only_The_Asked_Kind_Is_Read()
    {
        var bank = new ModbusRegisterBank().SetHolding(0x82, 100);

        var image = await ReadAsync(Reader(bank), Holding, In(0x10), new RegisterField(Holding, 0x82));

        bank.Requests.Should().Equal(new RegisterField(Holding, 0x82));
        image.U16(Holding, 0x82).Should().Be(100);
        image.Has(Input, 0x10).Should().BeFalse();
    }

    [Fact]
    public async Task Given_Two_Values_In_One_Register_Then_It_Is_Read_Once()
    {
        // Two settings can share a register (high byte, low byte).
        var bank = new ModbusRegisterBank();

        await ReadAsync(Reader(bank), Input, In(0x93), In(0x93), In(0x94));

        bank.Requests.Should().Equal(In(0x93, 2));
    }

    [Fact]
    public async Task Given_A_Register_The_Firmware_Does_Not_Have_Then_Only_That_One_Is_Missing()
    {
        // Arrange
        var bank = new ModbusRegisterBank();
        var wanted = Enumerable.Range(0x10, 8).Select(a => In((ushort)a)).ToArray();
        foreach (var field in wanted)
            bank.SetInput(field.Address, (ushort)(field.Address + 1000));
        bank.RefusedInput.Add(0x13);

        // Act
        var image = await ReadAsync(Reader(bank), Input, wanted);

        // Assert
        image.Has(Input, 0x13).Should().BeFalse();
        foreach (var field in wanted.Where(f => f.Address != 0x13))
            image.U16(Input, field.Address).Should().Be((ushort)(field.Address + 1000));
    }

    [Fact]
    public async Task Given_A_Refused_Register_Then_Later_Polls_Read_Around_It_Without_A_Failed_Request()
    {
        // Arrange
        var bank = new ModbusRegisterBank();
        var wanted = Enumerable.Range(0x10, 8).Select(a => In((ushort)a)).ToArray();
        bank.RefusedInput.Add(0x13);
        var reader = Reader(bank);
        await ReadAsync(reader, Input, wanted);
        bank.Requests.Clear();

        // Act
        var image = await ReadAsync(reader, Input, wanted);

        // Assert — two blocks, neither touches 0x13
        bank.Requests.Should().Equal(In(0x10, 3), In(0x14, 4));
        image.Has(Input, 0x13).Should().BeFalse();
        image.Has(Input, 0x14, 4).Should().BeTrue();
    }

    [Fact]
    public async Task Given_A_Refused_Multi_Register_Field_Then_It_Is_Never_Read_In_Halves()
    {
        // Arrange — a 32-bit value the firmware does not have
        var bank = new ModbusRegisterBank();
        bank.RefusedInput.Add(0x21);
        bank.RefusedInput.Add(0x22);
        var reader = Reader(bank);

        // Act
        var image = await ReadAsync(reader, Input, In(0x20), In(0x21, 2), In(0x23));

        // Assert
        image.Has(Input, 0x21, 2).Should().BeFalse();
        image.Has(Input, 0x20).Should().BeTrue();
        image.Has(Input, 0x23).Should().BeTrue();
        bank.Requests.Should().NotContain(r => r == In(0x21) || r == In(0x22));
    }

    [Fact]
    public async Task Given_A_Refused_Gap_Between_Two_Fields_Then_Both_Are_Read_And_The_Gap_Is_Not_Spanned_Again()
    {
        // Arrange — nothing wanted is refused, only an address in between
        var bank = new ModbusRegisterBank().SetInput(0x10, 1).SetInput(0x18, 2);
        bank.RefusedInput.Add(0x14);
        var reader = Reader(bank);

        // Act
        var first = await ReadAsync(reader, Input, In(0x10), In(0x18));
        bank.Requests.Clear();
        var second = await ReadAsync(reader, Input, In(0x10), In(0x18));

        // Assert
        first.U16(Input, 0x10).Should().Be(1);
        first.U16(Input, 0x18).Should().Be(2);
        second.U16(Input, 0x18).Should().Be(2);
        bank.Requests.Should().Equal(In(0x10), In(0x18));
    }

    [Fact]
    public async Task Given_Refusals_Then_The_Search_Is_Bounded()
    {
        // Arrange — one bad register among 100
        var bank = new ModbusRegisterBank();
        var wanted = Enumerable.Range(0, 100).Select(a => In((ushort)a)).ToArray();
        bank.RefusedInput.Add(57);

        // Act
        await ReadAsync(Reader(bank), Input, wanted);

        // Assert — halving, not one request per register
        bank.Requests.Should().HaveCountLessThan(20);
    }

    [Fact]
    public async Task Given_A_Reconnect_Then_What_Was_Refused_Is_Tried_Again()
    {
        // Arrange — refused before, available after a firmware update and reconnect
        var bank = new ModbusRegisterBank().SetInput(0x13, 99);
        var wanted = Enumerable.Range(0x10, 8).Select(a => In((ushort)a)).ToArray();
        bank.RefusedInput.Add(0x13);
        var reader = Reader(bank);
        await ReadAsync(reader, Input, wanted);

        // Act
        bank.RefusedInput.Clear();
        bank.ConnectionCount++;
        bank.Requests.Clear();
        var image = await ReadAsync(reader, Input, wanted);

        // Assert
        bank.Requests.Should().Equal(In(0x10, 8));
        image.U16(Input, 0x13).Should().Be(99);
    }

    [Fact]
    public async Task Given_A_Broken_Connection_Then_The_Error_Is_Thrown_On_And_Nothing_Is_Remembered()
    {
        // Arrange
        var bank = new ModbusRegisterBank { TransportFailure = new TimeoutException() };
        var reader = Reader(bank);

        // Act
        var act = () => ReadAsync(reader, Input, In(0x10), In(0x11));
        await act.Should().ThrowAsync<TimeoutException>();
        bank.TransportFailure = null;
        bank.Requests.Clear();
        await ReadAsync(reader, Input, In(0x10), In(0x11));

        // Assert — the block is asked for again as a whole
        bank.Requests.Should().Equal(In(0x10, 2));
    }

    [Fact]
    public void Given_A_Stored_Response_Then_Words_Are_Combined_Low_Word_First()
    {
        // Arrange
        var image = new RegisterImage();

        // Act — 0xFDFB, 0xFFFF on the wire
        image.Store(Input, 0x46, 2, [0xFD, 0xFB, 0xFF, 0xFF]);

        // Assert
        image.U32(Input, 0x46).Should().Be(0xFFFFFDFB);
        image.S32(Input, 0x46).Should().Be(-517);
        image.S16(Input, 0x46).Should().Be(-517);
        image.Has(Input, 0x48).Should().BeFalse();
    }

    [Fact]
    public void Given_A_Response_Shorter_Than_Asked_Then_The_Missing_Registers_Are_Absent_Not_Zero()
    {
        var image = new RegisterImage();

        image.Store(Input, 0x10, 3, [0x00, 0x01, 0x00, 0x02]);

        image.Has(Input, 0x10, 2).Should().BeTrue();
        image.Has(Input, 0x12).Should().BeFalse();
        var act = () => image.U16(Input, 0x12);
        act.Should().Throw<RegisterUnavailableException>();
    }

    [Fact]
    public void Given_An_Image_Then_The_Dump_Has_One_Line_Per_Run_And_Hides_Private_Text()
    {
        // Arrange — two runs; the second starts with a private register holding text ("H4")
        var image = new RegisterImage();
        image.Store(RegisterKind.Holding, 0x0010, 2, [0x00, 0x07, 0xFF, 0xFE]);
        image.Store(RegisterKind.Holding, 0x0020, 2, [0x48, 0x34, 0x00, 0x01]);

        // Act
        var lines = image.Dump(RegisterKind.Holding, address => address >= 0x0020).ToList();

        // Assert — a private register that holds a number, not text, is shown
        lines.Should().Equal("0x0010: 0007 FFFE", "0x0020: .... 0001");
        image.Dump(RegisterKind.Input, _ => false).Should().BeEmpty();
    }

    [Fact]
    public void Given_A_Long_Run_Then_The_Dump_Breaks_It_Every_16_Registers()
    {
        var image = new RegisterImage();
        image.Store(RegisterKind.Input, 0x0000, 18, new byte[36]);

        var lines = image.Dump(RegisterKind.Input, _ => false).ToList();

        lines.Should().HaveCount(2);
        lines[0].Should().StartWith("0x0000:").And.HaveLength(7 + 16 * 5);
        lines[1].Should().Be("0x0010: 0000 0000");
    }
}
