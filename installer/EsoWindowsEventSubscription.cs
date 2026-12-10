using System.Collections.Concurrent;

namespace GeurtsESOBeastUI;

internal sealed class EsoWindowsEventSubscription(
    Func<DateTimeOffset, Func<long?, DateTimeOffset, bool>, Action<Exception>, IDisposable?> subscribe, Action<string> log) : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<(long Id, DateTimeOffset Timestamp), byte> seenRecords = new();
    private IDisposable? watcher;
    private Exception? failure;
    private DateTimeOffset retryAt;
    private DateTimeOffset? activeSince;

    internal void Poll(DateTimeOffset now)
    {
        if (Volatile.Read(ref failure) is { } subscriptionFailure)
        {
            Retry(now, subscriptionFailure);
            return;
        }
        if (watcher is not null || now < retryAt) return;

        activeSince ??= now;
        var since = activeSince.Value;
        watcher = subscribe(since,
            (id, time) => time >= since && (id is null || seenRecords.TryAdd((id.Value, time), 0)),
            error => Interlocked.CompareExchange(ref failure, error, null));
        var startFailure = Volatile.Read(ref failure);
        if (watcher is null || startFailure is not null)
        {
            Retry(now, startFailure);
            return;
        }
        if (retryAt != default)
            log("Windows ESO crash event monitoring resumed.");
        retryAt = default;
    }

    private void Retry(DateTimeOffset now, Exception? error)
    {
        Unsubscribe();
        if (retryAt == default)
            log($"Windows ESO crash events are unavailable. Process monitoring will continue while the subscription is retried. {error?.GetType().Name}");
        retryAt = now + RetryInterval;
    }

    private void Unsubscribe()
    {
        // Dispose on the monitoring loop, where Windows can wait for any active callbacks to finish.
        watcher?.Dispose();
        watcher = null;
        Interlocked.Exchange(ref failure, null);
    }

    internal void Stop()
    {
        Unsubscribe();
        retryAt = default;
        activeSince = null;
        seenRecords.Clear();
    }

    public void Dispose() => Stop();
}
