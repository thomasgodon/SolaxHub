using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SolaxHub.Application.Dashboard;
using SolaxHub.Application.Dashboard.Options;
using SolaxHub.Application.Inverter.Commands.RefreshInverterData;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Domain.Inverter;
using SolaxHub.Integration.Tests.Fixtures;
using Xunit;
using DomainInverter = SolaxHub.Domain.Inverter.Inverter;

namespace SolaxHub.Integration.Tests.Outputs;

public class OutputIsolationTests
{
    /// <summary>An output that always fails, registered ahead of every real handler.</summary>
    private sealed class ThrowingHandler : INotificationHandler<InverterDataRefreshed>
    {
        public Task Handle(InverterDataRefreshed notification, CancellationToken cancellationToken)
            => throw new InvalidOperationException("output is broken");
    }

    private static SolaxHubFixture BuildFixtureWithThrowingHandler() => new(services =>
    {
        services.Configure<DashboardOptions>(o => o.Enabled = true);
        // Index 0: MediatR calls handlers in registration order, so this one runs first.
        services.Insert(0, ServiceDescriptor.Transient<INotificationHandler<InverterDataRefreshed>, ThrowingHandler>());
    });

    [Fact]
    public async Task Given_A_Throwing_Handler_When_Inverter_Data_Refreshed_Then_Other_Handlers_Still_Run()
    {
        // Arrange
        var fixture = BuildFixtureWithThrowingHandler();
        var publisher = fixture.ServiceProvider.GetRequiredService<IPublisher>();
        var broadcaster = fixture.ServiceProvider.GetRequiredService<IInverterSnapshotBroadcaster>();

        // Act
        var act = () => publisher.Publish(new InverterDataRefreshed(DomainInverter.Create()));

        // Assert — no exception escapes, and the dashboard handler (registered later) still ran
        await act.Should().NotThrowAsync();
        broadcaster.Latest.Should().NotBeNull();
    }

    [Fact]
    public async Task Given_A_Throwing_Handler_When_Polling_Then_The_Refresh_Command_Completes()
    {
        // Arrange — the polling worker drains the command queue right after this command returns,
        // so a refresh that does not throw is what keeps commands flowing in that cycle.
        var fixture = BuildFixtureWithThrowingHandler();
        var repository = fixture.ConfigureMock<IInverterRepository>(m =>
            m.Setup(r => r.ReadSnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestSnapshots.Create()));
        var sender = fixture.ServiceProvider.GetRequiredService<ISender>();

        // Act
        var act = () => sender.Send(new RefreshInverterDataCommand());

        // Assert
        await act.Should().NotThrowAsync();
        repository.VerifyAll();
    }
}
