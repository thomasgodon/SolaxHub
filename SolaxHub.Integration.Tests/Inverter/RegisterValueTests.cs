using FluentAssertions;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Modbus.Registers;
using Xunit;

namespace SolaxHub.Integration.Tests.Inverter;

/// <summary>How one entry of the register catalogue turns registers into a value.</summary>
public class RegisterValueTests
{
    private const RegisterKind Input = RegisterKind.Input;
    private const RegisterKind Holding = RegisterKind.Holding;

    private static RegisterImage Image(RegisterKind kind, ushort address, params ushort[] registers)
    {
        var bytes = new byte[registers.Length * 2];
        for (var i = 0; i < registers.Length; i++)
        {
            bytes[2 * i] = (byte)(registers[i] >> 8);
            bytes[2 * i + 1] = (byte)registers[i];
        }

        var image = new RegisterImage();
        image.Store(kind, address, (ushort)registers.Length, bytes);
        return image;
    }

    [Theory]
    [InlineData(nameof(RegisterEncoding.U16), 0xFFFE, 0, 65534)]
    [InlineData(nameof(RegisterEncoding.S16), 0xFFFE, 0, -2)]
    [InlineData(nameof(RegisterEncoding.U32), 0x0001, 0x0002, 131073)]          // low word first
    [InlineData(nameof(RegisterEncoding.S32), 0xFFFE, 0xFFFF, -2)]
    [InlineData(nameof(RegisterEncoding.HighByte), 0x0A01, 0, 10)]
    [InlineData(nameof(RegisterEncoding.LowByte), 0x0A01, 0, 1)]
    public void Given_An_Encoding_Should_Decode_The_Number(string encoding, ushort first, ushort second, double expected)
    {
        var value = new RegisterValue("k", "n", Input, 0x10, Enum.Parse<RegisterEncoding>(encoding));

        var reading = value.Decode(Image(Input, 0x10, first, second), threePhase: false);

        reading.Should().Be(InverterReading.Of(expected));
    }

    [Theory]
    [InlineData(0.1, 1234, 123.4)]
    [InlineData(0.01, 1234, 12.34)]
    [InlineData(0.001, 3305, 3.305)]
    [InlineData(10, 12, 120)]
    public void Given_A_Scale_Should_Give_The_Value_In_Its_Unit_Without_Float_Noise(double scale, ushort raw, double expected)
    {
        var value = new RegisterValue("k", "n", Input, 0x10) { Scale = scale };

        value.Decode(Image(Input, 0x10, raw), threePhase: false).Number.Should().Be(expected);
    }

    [Fact]
    public void Given_A_Three_Phase_Scale_Should_Use_It_On_A_Three_Phase_Inverter_Only()
    {
        var value = new RegisterValue("k", "n", Holding, 0xB6) { ThreePhaseScale = 10 };
        var image = Image(Holding, 0xB6, 500);

        value.Decode(image, threePhase: false).Number.Should().Be(500);
        value.Decode(image, threePhase: true).Number.Should().Be(5000);
    }

    [Theory]
    [InlineData(0x0006, "06:00")]     // minute 0, hour 6
    [InlineData(0x1E17, "23:30")]     // minute 30, hour 23
    [InlineData(0x0000, "00:00")]
    [InlineData(0x0018, null)]        // hour 24 is not a time of day
    [InlineData(0x3C00, null)]        // minute 60
    public void Given_A_Time_Should_Show_Hours_And_Minutes(ushort raw, string? expected)
    {
        var value = new RegisterValue("k", "n", Holding, 0x97, RegisterEncoding.Time);

        value.Decode(Image(Holding, 0x97, raw), threePhase: false).Should().Be(InverterReading.Of(expected));
    }

    [Theory]
    [InlineData(0, "meter")]
    [InlineData(1, "ct")]
    [InlineData(7, "7")]              // no name for it: the number, as text
    public void Given_An_Enumeration_Should_Give_The_Name_Or_The_Number(ushort raw, string expected)
    {
        var value = new RegisterValue("k", "n", Holding, 0x115)
        {
            Texts = new Dictionary<int, string> { [0] = "meter", [1] = "ct" }
        };

        var reading = value.Decode(Image(Holding, 0x115, raw), threePhase: false);

        reading.Text.Should().Be(expected);
        reading.Number.Should().BeNull();
    }

    [Fact]
    public void Given_Text_Should_Cut_The_Padding()
    {
        var value = new RegisterValue("k", "n", Holding, 0x07, RegisterEncoding.Text) { TextRegisters = 3 };

        var reading = value.Decode(Image(Holding, 0x07, 0x536F, 0x6C61, 0x7800), threePhase: false);

        reading.Text.Should().Be("Solax");
        value.Field.Should().Be(new RegisterField(Holding, 0x07, 3));
    }

    [Theory]
    [InlineData(nameof(PhaseScope.Any), false, true)]
    [InlineData(nameof(PhaseScope.Any), true, true)]
    [InlineData(nameof(PhaseScope.SinglePhase), true, false)]
    [InlineData(nameof(PhaseScope.ThreePhase), false, false)]
    [InlineData(nameof(PhaseScope.ThreePhase), true, true)]
    public void Given_A_Phase_Scope_Should_Apply_To_The_Matching_Inverters(string scope, bool threePhase, bool expected)
    {
        var value = new RegisterValue("k", "n", Input, 0x6A) { Phases = Enum.Parse<PhaseScope>(scope) };

        value.AppliesTo(threePhase, protocolVersion: 0).Should().Be(expected);
    }

    [Theory]
    [InlineData(0, 99, 7, true)]
    [InlineData(0, 99, 100, false)]
    [InlineData(100, ushort.MaxValue, 7, false)]
    [InlineData(100, ushort.MaxValue, 100, true)]
    public void Given_A_Protocol_Range_Should_Apply_Within_It(ushort min, ushort max, ushort version, bool expected)
    {
        var value = new RegisterValue("k", "n", Input, 0xC0) { MinProtocol = min, MaxProtocol = max };

        value.AppliesTo(threePhase: false, version).Should().Be(expected);
    }

    [Fact]
    public void Given_The_Clock_Should_Show_It_To_The_Minute()
    {
        // second, minute, hour, day, month, year: as an X1-Hybrid-G4 sent it
        var value = new RegisterValue("k", "n", Holding, 0x85, RegisterEncoding.Clock);

        var reading = value.Decode(Image(Holding, 0x85, 40, 33, 11, 23, 12, 26), threePhase: false);

        reading.Text.Should().Be("2026-12-23 11:33");
        value.Field.Should().Be(new RegisterField(Holding, 0x85, 6));
    }

    [Fact]
    public void Given_A_Clock_That_Was_Never_Set_Should_Give_No_Value()
    {
        var value = new RegisterValue("k", "n", Holding, 0x85, RegisterEncoding.Clock);

        value.Decode(Image(Holding, 0x85, 0, 0, 0, 0, 0, 0), threePhase: false).Text.Should().BeNull();
    }
}
