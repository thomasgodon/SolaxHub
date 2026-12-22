namespace SolaxHub.Infrastructure.Mqtt.Services;

internal sealed class MqttOutbox : IMqttOutbox
{
    private readonly SemaphoreSlim _signal = new(0, 1);
    private MqttInverterState? _state;

    public void Put(MqttInverterState state)
    {
        Interlocked.Exchange(ref _state, state);

        // Wake the worker; one pending signal is enough however many states were put.
        try
        {
            if (_signal.CurrentCount == 0)
                _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Two writers raced past the check: the signal is already set.
        }
    }

    public bool TryTake(out MqttInverterState? state)
    {
        state = Interlocked.Exchange(ref _state, null);
        return state is not null;
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
        => await _signal.WaitAsync(timeout, cancellationToken);
}
