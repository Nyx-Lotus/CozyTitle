using CozyTitle.Core;

namespace CozyTitle.Client;

public enum KeeperStep { Nothing, Apply, Clear }

/// <summary>The title that should be on, with its revision, so sending the same words again counts as a new title.</summary>
public sealed record WantedTitle(long Revision, TitleDesign Title);

/// <summary>How things are in the game right now.</summary>
/// <param name="HonorificReady">Honorific is running and speaks the version we need.</param>
/// <param name="CharacterLoaded">Your character is in the world, not on a loading screen.</param>
/// <param name="OursIsOn">We put a title on earlier and haven't taken it off.</param>
public readonly record struct GameNow(bool HonorificReady, bool CharacterLoaded, bool OursIsOn);

/// <summary>
/// Decides when a title has to be put on again. Honorific forgets titles from other plugins on loading screens, at logout and
/// when it restarts, so ours has to be put back. If another plugin keeps replacing it, this gives up instead of making the two
/// fight forever. It only decides; the plugin does the actual work, which is why this can be checked without the game.
/// </summary>
public sealed class TitleKeeper
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);
    /// <summary>For about a second after starting, Honorific reports the game's own title no matter what's set.</summary>
    public static readonly TimeSpan HonorificSettles = TimeSpan.FromSeconds(1.5);
    /// <summary>A title that disappears this soon after a loading screen wasn't replaced by anyone; Honorific was tidying up.</summary>
    public static readonly TimeSpan Excused = TimeSpan.FromSeconds(10);
    public const int MaxLost = 3;
    private static readonly TimeSpan LostWithin = TimeSpan.FromMinutes(1);

    private readonly Queue<TimeSpan> lost = new();
    private WantedTitle? wanted;
    private TimeSpan? readySince;
    private TimeSpan nextCheck, excusedUntil;

    /// <summary>The wanted title was showing when last checked.</summary>
    public bool IsOn { get; private set; }
    /// <summary>Something else kept replacing the title, so it's left alone until there's a new one or the user says so.</summary>
    public bool GaveUp { get; private set; }

    /// <summary>What to do now. Cheap enough to call every frame: it only looks at Honorific when a check is due.</summary>
    /// <param name="now">Time since any fixed moment.</param>
    public KeeperStep Next(WantedTitle? want, GameNow game, TimeSpan now, Func<bool> isShowing)
    {
        if (want != wanted)
        {
            wanted = want;
            TryAgain();
        }
        if (!game.HonorificReady)
        {
            readySince = null;
            Disturbed(now);
            return KeeperStep.Nothing;
        }
        readySince ??= now;
        if (!game.CharacterLoaded)
        {
            Disturbed(now);
            return KeeperStep.Nothing;
        }
        if (now - readySince < HonorificSettles) return KeeperStep.Nothing;
        if (wanted == null) return game.OursIsOn ? KeeperStep.Clear : KeeperStep.Nothing;
        if (GaveUp || now < nextCheck) return KeeperStep.Nothing;

        nextCheck = now + CheckEvery;
        if (isShowing())
        {
            IsOn = true;
            return KeeperStep.Nothing;
        }
        if (IsOn) Lost(now);
        return GaveUp ? KeeperStep.Nothing : KeeperStep.Apply;
    }

    /// <summary>Call after applying, with whether Honorific is showing it.</summary>
    public void Applied(bool worked, TimeSpan now)
    {
        IsOn = worked;
        if (!worked) Lost(now);
    }

    /// <summary>A login, zone change or loading screen: the title may be gone, and that's nobody's fault.</summary>
    public void Disturbed(TimeSpan now)
    {
        IsOn = false;
        nextCheck = now;
        excusedUntil = now + Excused;
    }

    /// <summary>Honorific just started, so its answers can't be trusted for a moment.</summary>
    public void HonorificRestarted(TimeSpan now)
    {
        readySince = null;
        Disturbed(now);
    }

    public void TryAgain()
    {
        IsOn = false;
        GaveUp = false;
        lost.Clear();
        nextCheck = TimeSpan.Zero;
    }

    private void Lost(TimeSpan now)
    {
        IsOn = false;
        if (now < excusedUntil) return;
        lost.Enqueue(now);
        while (now - lost.Peek() > LostWithin) lost.Dequeue();
        if (lost.Count >= MaxLost) GaveUp = true;
    }
}
