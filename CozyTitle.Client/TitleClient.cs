using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using CozyTitle.Core;

namespace CozyTitle.Client;

/// <summary>Something to tell the user once.</summary>
public sealed record Notice(string Text, bool IsProblem = false);

/// <summary>How patient the client is. The checks use much shorter times.</summary>
public sealed record ClientTimings
{
    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan LongestRetry { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>The least to wait after the server says there were too many requests.</summary>
    public TimeSpan Crowded { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Between tries of a title sent too soon after the last one. The server allows one every 3 seconds.</summary>
    public TimeSpan BetweenTitles { get; init; } = TimeSpan.FromSeconds(3.2);
}

/// <summary>
/// The plugin's side of the conversation with the server. While a character is logged in, two loops run in the background:
///
/// - Listening asks "anything newer than what I have?", which the server holds open until there is.
/// - Errands takes what the user did (send, clear, approve...) from a line in the saved file and tells the server, one by one.
///   An errand only leaves the line once the server has answered, so a dropped connection can't lose it.
///
/// The methods for the plugin return at once and never wait for the network, so they're safe on the game's main thread. A lock
/// keeps the two sides from changing things at the same moment.
/// </summary>
public sealed class TitleClient : IDisposable
{
    private const int GiveUpAfterServerFaults = 5;

    private readonly Lock gate = new();
    private readonly SavedFile file;
    private readonly ServerApi api;
    private readonly ClientTimings timings;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private readonly ConcurrentQueue<Notice> notices = new();
    private readonly CancellationTokenSource closing = new();

    // Everything below is only touched while holding the lock.
    private SavedData saved;
    private PlayerId? playing;
    private Session? session;
    private ConnectionStatus status;
    private string? trouble;
    private StateResponse? state;
    private ImmutableDictionary<long, SendResult> sends = ImmutableDictionary<long, SendResult>.Empty;
    private bool deleting, disposed;
    private volatile ClientView view = null!;

    public TitleClient(SavedFile file, Action<string>? log = null, HttpMessageHandler? handler = null, ClientTimings? timings = null, TimeProvider? clock = null)
    {
        this.file = file;
        this.log = log ?? (_ => { });
        this.timings = timings ?? new ClientTimings();
        this.clock = clock ?? TimeProvider.System;
        api = new ServerApi(handler);
        saved = file.Load(this.log);
        lock (gate) Restart();
    }

    /// <summary>One character's time online, from login to logout. A new login gets a new one.</summary>
    private sealed class Session(PlayerId who)
    {
        public PlayerId Who { get; } = who;
        public CancellationTokenSource Stop { get; } = new();
        public Signal NewErrand { get; } = new();
        public Signal ListenNow { get; } = new();
        /// <summary>Done once the server has confirmed the character, which errands wait for.</summary>
        public TaskCompletionSource Claimed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Hangs up the question being held open, to ask it again on a new connection.</summary>
        public CancellationTokenSource? Question { get; set; }
        public Task Work { get; set; } = Task.CompletedTask;
    }

    // ───────────── for the plugin ─────────────

    public ClientView View => view;

    /// <summary>The next thing to tell the user, or null.</summary>
    public Notice? NextNotice() => notices.TryDequeue(out var notice) ? notice : null;

    /// <summary>Which character is logged in. Call it as often as you like; only a change does something.</summary>
    public void SetCharacter(PlayerId? who)
    {
        lock (gate)
        {
            if (who == playing) return;
            playing = who;
            Restart();
        }
    }

    public void TurnOn()
    {
        lock (gate)
        {
            if (saved.TurnedOn) return;
            Save(saved with { TurnedOn = true });
            Restart();
        }
    }

    /// <summary>Connects again right away, for example after a taken name was released.</summary>
    public void TryAgain() { lock (gate) Restart(); }

    /// <summary>Sets this install up as new, after the server has forgotten it.</summary>
    public void StartAgain()
    {
        lock (gate)
        {
            if (deleting) return;
            Forget(turnedOn: true);
            Restart();
        }
    }

    /// <summary>Changes to another server. Nothing carries over, because that server doesn't know this install.</summary>
    public void UseServer(string address)
    {
        lock (gate)
        {
            if (deleting || !Access.IsSafe(address) || address == saved.ServerAddress) return;
            Forget(turnedOn: false);
            Save(saved with { ServerAddress = address });
            Restart();
        }
    }

    /// <summary>Asks a player for permission. The answer comes as a notice.</summary>
    public void Ask(string name, int world)
    {
        lock (gate)
        {
            if (playing is not { } me || !saved.TurnedOn) return;
            if (status != ConnectionStatus.Online) Say("No connection right now. Your request will be sent when you're back.");
            Add(new AskErrand(Now, me, name, world), replaces: e => e is AskErrand a && a.Name == name && a.World == world);
        }
    }

    /// <summary>Sends a title. If the last one to this character is still waiting, this one takes its place.</summary>
    public void Send(long character, TitleDesign title)
    {
        lock (gate)
        {
            if (!saved.TurnedOn) return;
            sends = sends.Remove(character);
            // The ID is made here, once. Every retry sends the same one, which is how the server recognises a retry.
            Add(new SendErrand(Now, Guid.NewGuid(), character, title), replaces: e => e is SendErrand s && s.Character == character);
        }
    }

    /// <summary>Takes off a title you set for someone else.</summary>
    public void TakeBack(long character, long revision)
    {
        lock (gate)
        {
            sends = sends.Remove(character);
            Add(new ClearErrand(Now, character, revision));
        }
    }

    /// <summary>Takes your own title off. It's gone here at once; the server hears about it when it can. False when there's none.</summary>
    public bool Clear()
    {
        lock (gate)
        {
            if (Playing is not { Title: not null } me) return false;
            ClearHere(me);
            return true;
        }
    }

    public void Answer(IncomingPermission request, string answer, bool all = false)
    {
        lock (gate)
        {
            if (answer == Answers.Block) ClearTitlesFrom(request, everywhere: true);
            Add(new AnswerErrand(Now, request.Id, answer, all), replaces: e => e is AnswerErrand a && a.Permission == request.Id);
        }
    }

    /// <summary>Takes back a permission you gave. Their title comes off too.</summary>
    public void Revoke(IncomingPermission permission)
    {
        lock (gate)
        {
            ClearTitlesFrom(permission, everywhere: permission.Character == null);
            Add(new EndErrand(Now, permission.Id));
        }
    }

    /// <summary>Removes someone from the people you asked.</summary>
    public void Forget(Friend friend) { lock (gate) Add(new EndErrand(Now, friend.PermissionId)); }

    public void Unblock(BlockedPlayer blocked) { lock (gate) Add(new UnblockErrand(Now, blocked.Id)); }

    public void SetAccepting(bool accepting)
    {
        lock (gate)
        {
            if (saved.Accepting == accepting) return;
            saved = saved with { Accepting = accepting };
            Add(new AcceptingErrand(Now, accepting), replaces: e => e is AcceptingErrand);
        }
    }

    /// <summary>
    /// The title is showing in the game. Tells the sender it arrived, and gives the title back if this is the first time, so it
    /// can be announced once.
    /// </summary>
    public CurrentTitle? TitleShown(long revision)
    {
        lock (gate)
        {
            if (Playing is not { Title: { Shown: false } worn } me || worn.Sent.Revision != revision) return null;
            saved = saved.With(me with { Title = worn with { Shown = true } });
            Add(new DeliveredErrand(Now, me.Id, revision), replaces: e => e is DeliveredErrand d && d.Character == me.Id);
            return worn.Sent;
        }
    }

    /// <summary>
    /// Deletes everything on the server and then here. Returns what went wrong, or null when it's done. Unlike everything else
    /// this isn't left for later: the user should know whether it happened.
    /// </summary>
    public Task<string?> DeleteMyData() => Task.Run(Delete);

    private async Task<string?> Delete()
    {
        Task before;
        Access? me;
        lock (gate)
        {
            if (deleting || disposed) return null;
            deleting = true;
            before = session?.Work ?? Task.CompletedTask;
            me = saved.Key is { } key ? new Access(saved.ServerAddress, key) : null;
            Restart();
        }
        string? problem = null;
        try
        {
            await before; // so the loops can't register again behind our back
            if (me != null) await api.DeleteEverything(me, closing.Token);
        }
        // An earlier try got through and only its answer was lost, so there's nothing left to delete.
        catch (RefusedException ex) when (ex.Error == Errors.UnknownInstall) { }
        catch (RefusedException ex) { problem = ex.Message; }
        catch (OperationCanceledException) { problem = "CozyTitle was closed before the server answered."; }
        catch (NoAnswerException) { problem = "The server didn't answer, so your data may still be there. Try again when you have a connection."; }
        lock (gate)
        {
            deleting = false;
            if (problem == null) Forget(turnedOn: false);
            Restart();
        }
        return problem;
    }

    public void Dispose()
    {
        Task work;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            work = session?.Work ?? Task.CompletedTask;
            closing.Cancel();
            Restart();
        }
        // Dalamud removes our code from memory after this, so nothing may still be running. Hanging up takes milliseconds.
        try { work.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        api.Dispose();
    }

    // ───────────── changing what we know (all while holding the lock) ─────────────

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private CharacterMemory? Playing => playing is { } who ? saved.Character(who) : null;

    private void Say(string text, bool isProblem = false) => notices.Enqueue(new Notice(text, isProblem));

    /// <summary>Keeps a change: in memory, in the file, and in the picture the window draws.</summary>
    private void Save(SavedData next)
    {
        saved = next;
        try { file.Save(saved); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log($"Saving failed, so this may be forgotten when the game closes: {ex.Message}"); }
        Refresh();
    }

    private void Refresh() => view = new ClientView(status, trouble, playing, saved.Accepting, saved.ServerAddress, Playing?.Title, state, saved.Errands, sends);

    private void Set(ConnectionStatus next, string? why = null)
    {
        (status, trouble) = (next, why);
        Refresh();
    }

    /// <summary>Puts an errand in line, unless exactly the same one is already waiting.</summary>
    private void Add(Errand errand, Predicate<Errand>? replaces = null)
    {
        var line = replaces == null ? saved.Errands : saved.Errands.RemoveAll(replaces);
        if (!line.Exists(e => e with { At = 0 } == errand with { At = 0 })) line = line.Add(errand);
        Save(saved with { Errands = line });
        session?.NewErrand.Set();
    }

    private void ClearHere(CharacterMemory me)
    {
        if (me.Title is not { } worn) return;
        saved = saved.With(me with { Title = null, Cleared = worn.Sent.Revision });
        Add(new ClearErrand(Now, me.Id, worn.Sent.Revision));
    }

    private void ClearTitlesFrom(IncomingPermission who, bool everywhere)
    {
        foreach (var c in saved.Characters)
            if (c.Title is { } worn && new PlayerId(who.Name, who.World).Is(worn.Sent.FromName, worn.Sent.FromWorld) && (everywhere || c.Name == who.Character))
                ClearHere(c);
    }

    private void Forget(bool turnedOn)
    {
        state = null;
        sends = sends.Clear();
        Save(new SavedData { ServerAddress = saved.ServerAddress, TurnedOn = turnedOn });
    }

    /// <summary>Ends the current session, and starts a new one if there's a reason to be online.</summary>
    private void Restart()
    {
        if (session is { } old)
        {
            session = null;
            state = null;
            _ = old.Stop.CancelAsync(); // "async" so the clean-up runs in the background, not on the game's main thread
        }
        if (disposed) return;
        if (deleting) { Set(ConnectionStatus.Deleting); return; }
        if (!saved.TurnedOn) { Set(ConnectionStatus.Off); return; }
        if (playing is not { } who) { Set(ConnectionStatus.NoCharacter); return; }
        Set(ConnectionStatus.Connecting);
        var my = session = new Session(who);
        my.Work = Task.Run(() => Task.WhenAll(Guard(my, Listen), Guard(my, RunErrands)));
    }

    /// <summary>Does something for a session, unless it has ended in the meantime. False when it has.</summary>
    private bool While(Session my, Action act)
    {
        lock (gate)
        {
            if (session != my) return false;
            act();
            return true;
        }
    }

    // ───────────── in the background ─────────────

    /// <summary>Runs a loop until the session ends. A mistake in our code ends up here, instead of vanishing silently.</summary>
    private async Task Guard(Session my, Func<Session, Task> loop)
    {
        try { await loop(my); }
        catch (OperationCanceledException) when (my.Stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log($"The connection stopped because of an error: {ex}");
            Halt(my, ConnectionStatus.Stopped, "CozyTitle ran into an error and stopped its connection. The details are in Dalamud's log.");
        }
    }

    private void Halt(Session my, ConnectionStatus why, string? words = null) => While(my, () =>
    {
        Set(why, words);
        _ = my.Stop.CancelAsync();
    });

    /// <summary>Halts if the server's "no" means there's no point in going on. Otherwise false.</summary>
    private bool HaltIfFinal(Session my, RefusedException no)
    {
        switch (no.Error)
        {
            case Errors.UnknownInstall: Halt(my, ConnectionStatus.Forgotten); return true;
            case Errors.NameTaken: Halt(my, ConnectionStatus.NameTaken); return true;
            default: return false;
        }
    }

    private async Task Listen(Session my)
    {
        var stop = my.Stop.Token;
        var retry = new Backoff(timings.FirstRetry, timings.LongestRetry);
        var wasOnline = false;
        while (true)
        {
            var atLeast = TimeSpan.Zero;
            string reason;
            try
            {
                var (me, character) = await Claim(my, stop);
                my.Claimed.TrySetResult();
                string? version = null;
                while (true)
                {
                    using var question = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    if (!While(my, () => my.Question = question)) return;
                    var asked = Stopwatch.GetTimestamp();
                    StateResponse? news;
                    try { news = await api.State(me, character, version, question.Token); }
                    finally { lock (gate) my.Question = null; }
                    retry.Reset();
                    if (news != null)
                    {
                        version = news.Version;
                        While(my, () => Receive(my, news));
                    }
                    if (!wasOnline)
                    {
                        wasOnline = true;
                        log("Connected to the CozyTitle server.");
                        my.NewErrand.Set(); // whatever was waiting for a connection can go now
                    }
                    // "Nothing new" normally takes most of a minute. If it comes at once (a server shutting down), don't hammer.
                    if (news == null && Stopwatch.GetElapsedTime(asked) < timings.FirstRetry) await Task.Delay(timings.FirstRetry, stop);
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { reason = "a message didn't get through"; } // an errand hung up for us
            catch (NoAnswerException ex) { reason = ex.Message; }
            catch (RefusedException no)
            {
                if (HaltIfFinal(my, no)) return;
                reason = no.Message;
                if (no.Error == Errors.TooFast) atLeast = timings.Crowded;
                // "Not found" means the server let go of this character, so the next round claims it again.
                else if (no.Error != Errors.NotFound) { Halt(my, ConnectionStatus.Stopped, no.Message); return; }
            }
            if (wasOnline || view.Status == ConnectionStatus.Connecting) log($"No connection to the CozyTitle server ({reason}). Trying again in the background.");
            wasOnline = false;
            While(my, () => Set(ConnectionStatus.Reconnecting));
            var wait = retry.Next();
            if (wait < atLeast) await Task.Delay(atLeast, stop);
            else await my.ListenNow.Wait(wait, stop);
        }
    }

    /// <summary>Makes sure the server knows this install and that it's playing this character.</summary>
    private async Task<(Access Me, long Character)> Claim(Session my, CancellationToken stop)
    {
        SavedData known = null!;
        if (!While(my, () =>
        {
            if (saved.Key == null)
            {
                // Saved before the server hears it. The other way round, a crash in between would leave a claimed name whose
                // key nobody has.
                var withKey = saved with { Key = InstallKey.New() };
                file.Save(withKey);
                saved = withKey;
            }
            known = saved;
        })) throw new OperationCanceledException(stop);

        var me = new Access(known.ServerAddress, known.Key!);
        if (!known.Registered)
        {
            await api.Register(me, stop);
            While(my, () => Save(saved with { Registered = true }));
        }
        var id = await api.Play(me, my.Who.Name, my.Who.World, stop);
        While(my, () =>
        {
            var before = saved.Character(my.Who);
            // A new number means the old character record is gone from the server, along with its title.
            Save(saved.With(before != null && before.Id == id ? before : new CharacterMemory(my.Who.Name, my.Who.World, id)));
        });
        return (me, id);
    }

    /// <summary>Takes in the server's complete picture. The server decides, except about what it hasn't heard from us yet.</summary>
    private void Receive(Session my, StateResponse news)
    {
        state = news;
        var me = saved.Character(my.Who)!;
        var title = news.Title;
        // Not from our own server if this happens, but text from outside is checked before it goes near the game.
        if (title != null && (TitleRules.Problem(title.Title) != null || !PlayerNames.IsValid(title.FromName))) title = null;
        // We took this one off already. The server just doesn't know, or this answer crossed our message on the way.
        if (title?.Revision == me.Cleared) title = null;
        var next = saved;
        if (title?.Revision != me.Title?.Sent.Revision) next = saved.With(me with { Title = title == null ? null : new WornTitle(title) });

        foreach (var c in news.Friends.SelectMany(f => f.Characters))
            if (c.Title is { } on && sends.GetValueOrDefault(c.Id) is { Seen: false } sent && sent.Revision == on.Revision) sends = sends.SetItem(c.Id, sent with { Seen = true });

        (status, trouble) = (ConnectionStatus.Online, null);
        if (next != saved) Save(next); else Refresh();
        if (news.Accepting != saved.Accepting) Add(new AcceptingErrand(Now, saved.Accepting), replaces: e => e is AcceptingErrand);
    }

    private async Task RunErrands(Session my)
    {
        var stop = my.Stop.Token;
        await my.Claimed.Task.WaitAsync(stop);
        var retry = new Backoff(timings.FirstRetry, timings.LongestRetry);
        var failing = false;
        var faults = 0;
        while (true)
        {
            Errand? errand = null;
            Access me = null!;
            if (!While(my, () => { errand = NextErrand(); me = new Access(saved.ServerAddress, saved.Key!); })) return;
            if (errand == null)
            {
                await my.NewErrand.Wait(Timeout.InfiniteTimeSpan, stop);
                continue;
            }
            try
            {
                await Do(my, me, errand, stop);
                retry.Reset();
                failing = false;
                faults = 0;
                if (view.Status != ConnectionStatus.Online) my.ListenNow.Set(); // it works again, so don't wait out the delay
            }
            catch (RefusedException no)
            {
                failing = false;
                if (HaltIfFinal(my, no)) return;
                if (no.Error == Errors.TooFast && errand is not AskErrand)
                {
                    var wait = retry.Next();
                    await Task.Delay(errand is SendErrand && wait < timings.BetweenTitles ? timings.BetweenTitles : wait, stop);
                    continue;
                }
                While(my, () => Finish(errand, () => Explain(errand, no.Error, no.Message)));
            }
            catch (NoAnswerException ex)
            {
                // A message that always breaks the server would hold up everything behind it.
                if (ex.ServerFault && ++faults >= GiveUpAfterServerFaults)
                {
                    faults = 0;
                    While(my, () => Finish(errand, () => Explain(errand, "", "The server had an error. Try again later.")));
                    continue;
                }
                // The held question may be sitting on the same dead connection, so have it ask again. Once is enough.
                if (!failing) While(my, () => _ = my.Question?.CancelAsync());
                failing = true;
                await my.NewErrand.Wait(retry.Next(), stop);
            }
        }
    }

    /// <summary>The oldest errand. Ones that waited too long are dropped on the way.</summary>
    private Errand? NextErrand()
    {
        const long day = 86400;
        while (saved.Errands.FirstOrDefault() is { } first)
        {
            if (!first.Expires || Now - first.At < day) return first;
            Finish(first, () => Explain(first, "", "There was no connection for a day, so CozyTitle stopped trying."));
        }
        return null;
    }

    private async Task Do(Session my, Access me, Errand errand, CancellationToken stop)
    {
        switch (errand)
        {
            case AskErrand a:
                long? from = null;
                While(my, () => from = saved.Character(a.From)?.Id);
                var answer = from is { } id ? await api.AskPermission(me, id, a.Name, a.World, stop) : null;
                While(my, () => Finish(a, () => { if (answer != null) Say(answer == PermissionStatus.Approved ? $"You can already set {a.Name}'s title." : $"Request sent to {a.Name}."); }));
                return;
            case SendErrand s:
                var revision = await api.Send(me, s.SendId, s.Character, s.Title, stop);
                While(my, () => Finish(s, () => Sent(s.Character, new SendResult(Now, revision, null))));
                return;
            case ClearErrand c: await api.Clear(me, c.Character, c.Revision, stop); break;
            case DeliveredErrand d: await api.Delivered(me, d.Character, d.Revision, stop); break;
            case AnswerErrand a: await api.Answer(me, a.Permission, a.Answer, a.All, stop); break;
            case EndErrand e: await api.EndPermission(me, e.Permission, stop); break;
            case UnblockErrand u: await api.Unblock(me, u.Block, stop); break;
            case AcceptingErrand a: await api.SetAccepting(me, a.Accepting, stop); break;
        }
        While(my, () => Finish(errand));
    }

    /// <summary>Takes an errand out of the line. If the user replaced it in the meantime, its result doesn't matter anymore.</summary>
    private void Finish(Errand errand, Action? result = null)
    {
        if (!saved.Errands.Contains(errand)) return;
        result?.Invoke();
        Save(saved with { Errands = saved.Errands.Remove(errand) });
    }

    private void Sent(long character, SendResult result)
    {
        // The news about it can arrive before the answer to it.
        var seen = state?.Friends.SelectMany(f => f.Characters).Any(c => c.Id == character && c.Title?.Revision == result.Revision) == true;
        sends = sends.SetItem(character, result with { Seen = seen });
    }

    /// <summary>Tells the user why something didn't happen, when it's something they'd want to know.</summary>
    private void Explain(Errand errand, string error, string message)
    {
        switch (errand)
        {
            case AskErrand a:
                Say(error == Errors.NoCozyTitle ? $"{a.Name} doesn't have CozyTitle, or hasn't turned it on yet." : message, isProblem: true);
                break;
            case SendErrand s:
                Sent(s.Character, new SendResult(Now, null, message));
                if (Now - s.At > 15) Say($"Your title wasn't delivered. {message}", isProblem: true); // the user may have moved on by now
                break;
            case AnswerErrand { Answer: Answers.Approve or Answers.Decline } or AcceptingErrand:
                Say(message, isProblem: true);
                break;
            // The rest are about removing something, and "it isn't there" is as good as done.
        }
    }
}
