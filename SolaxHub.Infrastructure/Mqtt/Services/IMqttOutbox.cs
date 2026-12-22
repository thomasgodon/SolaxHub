namespace SolaxHub.Infrastructure.Mqtt.Services;

/// <summary>
/// The hand-over point between the poll loop and the MQTT worker: a slot for one state object,
/// newest wins. The poll loop only ever writes here, so a broker that is down, slow or restarting
/// can never delay a poll cycle, and nothing queues up while it is away.
/// </summary>
internal interface IMqttOutbox
{
    /// <summary>Stores <paramref name="state"/>, replacing a state that was not taken yet.</summary>
    void Put(MqttInverterState state);

    /// <summary>Takes the stored state, leaving the slot empty.</summary>
    bool TryTake(out MqttInverterState? state);

    /// <summary>Waits until a state is put, or until <paramref name="timeout"/> has passed.</summary>
    Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);
}
