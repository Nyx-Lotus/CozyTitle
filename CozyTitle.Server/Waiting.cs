namespace CozyTitle.Server;

/// <summary>
/// The players whose "anything new?" question is being held open. When something changes for an install, its question wakes
/// up and gets answered at once; everyone else's stays asleep.
/// </summary>
public sealed class Waiting
{
    private readonly Lock gate = new();
    private readonly Dictionary<(long Install, long Character), TaskCompletionSource<bool>> waiters = [];

    /// <summary>
    /// Starts waiting. The task gives true when something changed. It gives false when the same character asks again: after a
    /// dropped connection the old question is dead, and holding both would pile them up.
    /// </summary>
    public Task<bool> Start(long install, long character)
    {
        var mine = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (waiters.TryGetValue((install, character), out var old)) old.TrySetResult(false);
            waiters[(install, character)] = mine;
        }
        return mine.Task;
    }

    /// <summary>Stops waiting, unless a newer question already took this one's place.</summary>
    public void Stop(long install, long character, Task<bool> mine)
    {
        lock (gate)
            if (waiters.TryGetValue((install, character), out var now) && now.Task == mine) waiters.Remove((install, character));
    }

    public void Wake(long install)
    {
        lock (gate)
            foreach (var (who, waiter) in waiters)
                if (who.Install == install) waiter.TrySetResult(true);
    }

    public void WakeAll()
    {
        lock (gate)
            foreach (var waiter in waiters.Values) waiter.TrySetResult(true);
    }

    public int Count { get { lock (gate) return waiters.Count; } }
}
