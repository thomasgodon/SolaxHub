using Microsoft.Extensions.Logging;

namespace SolaxHub.Integration.Tests.Fixtures;

/// <summary>Keeps every log line in memory, so a test can count warnings or search for a secret.</summary>
internal sealed class TestLogger<T> : ILogger<T>
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_lock)
                return _entries.ToList();
        }
    }

    public IEnumerable<string> Messages(LogLevel level) => Entries.Where(e => e.Level == level).Select(e => e.Message);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        // The exception text is part of what ends up in a log, so it is searched too.
        var message = exception is null ? formatter(state, exception) : $"{formatter(state, exception)} {exception}";
        lock (_lock)
            _entries.Add((logLevel, message));
    }
}
