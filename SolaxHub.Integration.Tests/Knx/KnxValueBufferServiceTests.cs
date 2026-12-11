using FluentAssertions;
using Microsoft.Extensions.Options;
using SolaxHub.Infrastructure.Knx.Options;
using SolaxHub.Infrastructure.Knx.Services;
using Xunit;
using DomainInverter = SolaxHub.Domain.Inverter.Inverter;

namespace SolaxHub.Integration.Tests.Knx;

public class KnxValueBufferServiceTests
{
    private static KnxValueBufferService BuildService()
        => new(Options.Create(new KnxOptions
        {
            ReadGroupAddresses = new Dictionary<string, string> { ["BatteryInputEnergyTotal"] = "6/1/19" }
        }));

    [Fact]
    public void Given_Undelivered_Value_Should_Be_Returned_Again_On_Next_Poll()
    {
        // Arrange — first poll produces the value, but it never reaches the bus (e.g. not connected yet)
        var service = BuildService();
        var inverter = DomainInverter.Create();
        service.UpdateKnxValues(inverter).Should().HaveCount(1);

        // Act — same unchanged inverter state
        var second = service.UpdateKnxValues(inverter);

        // Assert — retried, not silently dropped
        second.Should().HaveCount(1);
    }

    [Fact]
    public void Given_Delivered_Value_Should_Not_Be_Resent_When_Unchanged()
    {
        // Arrange
        var service = BuildService();
        var inverter = DomainInverter.Create();
        var first = service.UpdateKnxValues(inverter).Single();
        first.DeliveredValue = first.Value;   // what KnxClient does after a confirmed write

        // Act
        var second = service.UpdateKnxValues(inverter);

        // Assert
        second.Should().BeEmpty();
    }
}
