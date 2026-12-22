using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using MediatR;
using Moq;
using SolaxHub.Application.Common;
using SolaxHub.Application.Inverter.Options;
using SolaxHub.Application.PowerControl;
using SolaxHub.Infrastructure;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Commands;
using SolaxHub.Infrastructure.Mqtt.Discovery;
using SolaxHub.Infrastructure.Mqtt.Options;
using SolaxHub.Infrastructure.Mqtt.Services;
using SolaxHub.Infrastructure.Mqtt.Workers;
using SolaxHub.Integration.Tests.Fixtures;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>
/// An <see cref="MqttWorker"/> wired to a mocked broker client and a fake clock. Tests drive the
/// worker one turn at a time through <see cref="MqttWorker.RunOnceAsync"/>: no broker, no threads,
/// no sleeping.
/// </summary>
internal sealed class MqttWorkerHarness
{
    public const string Password = "s3cr3t-broker-password";

    private bool _connected;

    public MqttWorkerHarness(Action<MqttOptions>? configure = null, Action<InverterOptions>? configureInverter = null)
    {
        Options = new MqttOptions { Enabled = true, Host = "broker.example.lan" };
        configure?.Invoke(Options);
        configureInverter?.Invoke(InverterOptions);

        Client.SetupGet(c => c.IsConnected).Returns(() => _connected);
        Client.Setup(c => c.ConnectAsync(It.IsAny<MqttConnectionSettings>(), It.IsAny<CancellationToken>()))
            .Returns((MqttConnectionSettings settings, CancellationToken _) =>
            {
                ConnectAttempts.Add(settings);
                if (ConnectFailure is not null)
                    throw ConnectFailure;
                _connected = true;
                return Task.CompletedTask;
            });
        Client.Setup(c => c.PublishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MqttQos>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((string topic, string payload, MqttQos qos, bool retain, CancellationToken _) =>
            {
                if (PublishFailure is not null)
                    throw PublishFailure;
                Published.Add(new PublishedMessage(topic, payload, qos, retain));
                return Task.CompletedTask;
            });
        Client.Setup(c => c.SubscribeAsync(It.IsAny<string>(), It.IsAny<MqttQos>(), It.IsAny<CancellationToken>()))
            .Returns((string filter, MqttQos qos, CancellationToken _) =>
            {
                Subscriptions.Add((filter, qos));
                return Task.CompletedTask;
            });
        Client.Setup(c => c.SetMessageHandler(It.IsAny<Func<MqttReceivedMessage, Task>?>()))
            .Callback((Func<MqttReceivedMessage, Task>? handler) => MessageHandler = handler);
        Client.Setup(c => c.DisconnectAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                _connected = false;
                return Task.CompletedTask;
            });

        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Monitor = new MqttSourceMonitor(Time);
        var discoveryBuilder = new MqttDiscoveryBuilder(
            options, Microsoft.Extensions.Options.Options.Create(InverterOptions), new HubVersion(Version));
        var commandHandler = new MqttCommandHandler(
            options, Microsoft.Extensions.Options.Options.Create(InverterOptions), Monitor, PowerControlState.Object,
            CommandQueue, Sender.Object, new TestLogger<MqttCommandHandler>());
        Worker = new MqttWorker(Client.Object, Outbox, Monitor, discoveryBuilder, commandHandler, options, Time, Logger)
        {
            BirthDelay = () => BirthDelay
        };
    }

    /// <summary>The real command queue: what a command leaves here runs later, on the poll thread.</summary>
    public InverterCommandQueue CommandQueue { get; } = new();

    /// <summary>Stands for the application layer; called only when a queued command is run.</summary>
    public Mock<ISender> Sender { get; } = new();

    public Mock<IPowerControlStateService> PowerControlState { get; } = new();

    public const string Version = "1.2.3";

    /// <summary>The (normally random) wait between Home Assistant's birth message and discovery.</summary>
    public static readonly TimeSpan BirthDelay = TimeSpan.FromSeconds(3);

    public InverterOptions InverterOptions { get; } = new();

    public MqttSourceMonitor Monitor { get; }

    /// <summary>What the poll thread does after a successful poll: report it and leave the state in the outbox.</summary>
    public void Poll(MqttInverterState state)
    {
        Monitor.ReportPoll(state);
        Outbox.Put(state);
    }

    /// <summary>A successful poll, then one turn of the worker.</summary>
    public async Task PollAndRunAsync(MqttInverterState state)
    {
        Poll(state);
        await RunOnceAsync();
    }

    public MqttOptions Options { get; }
    public Mock<IMqttBrokerClient> Client { get; } = new();
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
    public MqttOutbox Outbox { get; } = new();
    public TestLogger<MqttWorker> Logger { get; } = new();
    public MqttWorker Worker { get; }

    /// <summary>Every connection attempt, with the settings the worker handed to the client.</summary>
    public List<MqttConnectionSettings> ConnectAttempts { get; } = [];

    /// <summary>Every successful publish, in order.</summary>
    public List<PublishedMessage> Published { get; } = [];

    public List<(string Filter, MqttQos Qos)> Subscriptions { get; } = [];

    /// <summary>The callback the worker registered for incoming messages.</summary>
    public Func<MqttReceivedMessage, Task>? MessageHandler { get; private set; }

    /// <summary>When set, connecting throws this.</summary>
    public Exception? ConnectFailure { get; set; }

    /// <summary>When set, publishing throws this.</summary>
    public Exception? PublishFailure { get; set; }

    public Task<TimeSpan> RunOnceAsync() => Worker.RunOnceAsync(CancellationToken.None);

    /// <summary>The broker drops the connection.</summary>
    public void DropConnection() => _connected = false;

    public IEnumerable<PublishedMessage> PublishedTo(string topic) => Published.Where(m => m.Topic == topic);

    /// <summary>A message arrives on a subscribed topic.</summary>
    public Task ReceiveAsync(string topic, string payload, bool retained = false)
        => MessageHandler!(new MqttReceivedMessage(topic, payload, retained));

    internal sealed record PublishedMessage(string Topic, string Payload, MqttQos Qos, bool Retain);
}
