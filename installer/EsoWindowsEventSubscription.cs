namespace GeurtsESOBeastUI;

internal sealed class EsoWindowsEventSubscription(Func<Action<Exception>, IDisposable?> subscribe, Action<string> log) : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private IDisposable? watcher;
    private Exception? failure;
    private DateTimeOffset retryAt;

    internal void Poll(DateTimeOffset now)
    {
        if (Volatile.Read(ref failure) is { } subscriptionFailure)
        {
            Retry(now, subscriptionFailure);
            return;
        }
        if (watcher is not null || now < retryAt) return;

        watcher = subscribe(error => Interlocked.CompareExchange(ref failure, error, null));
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
    }

    public void Dispose() => Stop();
}
