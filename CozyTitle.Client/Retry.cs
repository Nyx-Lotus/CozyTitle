namespace CozyTitle.Client;

/// <summary>
/// How long to wait before trying again: 1 second, then 2, 4, 8 and so on up to a limit. Each wait is shortened by a random
/// amount, so that after a server restart everyone's plugin doesn't come back in the same instant.
/// </summary>
public sealed class Backoff(TimeSpan first, TimeSpan longest)
{
    private int failures;

    public TimeSpan Next()
    {
        var full = Math.Min(longest.TotalMilliseconds, first.TotalMilliseconds * Math.Pow(2, Math.Min(failures++, 20)));
        return TimeSpan.FromMilliseconds(full * (0.5 + Random.Shared.NextDouble() / 2));
    }

    public void Reset() => failures = 0;
}

/// <summary>
/// Lets one part of the program wake another that's waiting. Setting it while nobody waits isn't lost: the next wait ends at
/// once. Meant for a single waiter, which looks for work again every time it wakes.
/// </summary>
internal sealed class Signal
{
    private volatile TaskCompletionSource raised = New();

    public void Set() => raised.TrySetResult();

    /// <summary>Waits until it's set or the time is up.</summary>
    public async Task Wait(TimeSpan atMost, CancellationToken stop)
    {
        try { await raised.Task.WaitAsync(atMost, stop); }
        catch (TimeoutException) { }
        if (raised.Task.IsCompleted) raised = New();
    }

    // Without this option, whoever calls Set would run the waiter's code itself, and that can be the game's main thread.
    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
