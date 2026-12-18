namespace ADHDWindows.Core.Safety;

/// <summary>Отличает отдельные ошибки от потока: больше <paramref name="limit"/> за <paramref name="window"/> — уже поток.</summary>
public sealed class ErrorBurst(int limit, TimeSpan window, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Queue<DateTimeOffset> _errors = new();

    /// <summary>Отмечает ошибку. False — ошибок слишком много, продолжать нельзя.</summary>
    public bool Allow()
    {
        var now = _clock.GetUtcNow();
        while (_errors.TryPeek(out var first) && now - first > window)
        {
            _errors.Dequeue();
        }

        _errors.Enqueue(now);
        return _errors.Count <= limit;
    }
}
