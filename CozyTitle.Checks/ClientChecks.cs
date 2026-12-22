using System.Collections.Concurrent;
using CozyTitle.Client;
using CozyTitle.Core;

namespace CozyTitle.Checks;

/// <summary>A bad connection on demand: down completely, or good enough to send but not to hear the answer.</summary>
sealed class ShakyConnection(string address) : DelegatingHandler(new SocketsHttpHandler())
{
    private volatile CancellationTokenSource line = new();
    private volatile bool down;

    /// <summary>The next messages like this reach the server, but their answers get lost on the way back.</summary>
    public string? LoseAnswersTo;
    public int LoseHowMany;
    /// <summary>Answers these with something else instead of asking the server.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Instead;
    public ConcurrentQueue<string> Calls { get; } = new();

    public void Drop() { down = true; line.Cancel(); }
    public void Restore() { line = new(); down = false; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        var what = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        Calls.Enqueue(what);
        if (down) throw new HttpRequestException("no connection");
        if (Instead?.Invoke(request) is { } other) return other;
        request.Headers.Add("X-Forwarded-For", address);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, line.Token);
        try
        {
            var response = await base.SendAsync(request, both.Token);
            if (LoseAnswersTo == null || !what.StartsWith(LoseAnswersTo) || Interlocked.Decrement(ref LoseHowMany) < 0) return response;
            response.Dispose();
            throw new HttpRequestException("the connection dropped before the answer came");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new HttpRequestException("the connection dropped"); }
    }
}

/// <summary>A real plugin client with its own saved file, playing one character against a <see cref="TestServer"/>.</summary>
sealed class Desk : IDisposable
{
    private static int desks;
    private static readonly ClientTimings Hurried = new()
    {
        FirstRetry = TimeSpan.FromMilliseconds(40), LongestRetry = TimeSpan.FromMilliseconds(200),
        Crowded = TimeSpan.FromMilliseconds(200), BetweenTitles = TimeSpan.FromMilliseconds(200),
    };
    private readonly TestServer server;
    private readonly string address = $"10.1.0.{Interlocked.Increment(ref desks)}";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cozytitle-desk-" + Guid.NewGuid().ToString("N"));

    public Desk(TestServer server, string name, bool turnOn = true)
    {
        this.server = server;
        Who = new PlayerId(name, 40);
        Start();
        if (turnOn)
        {
            Client.UseServer(server.Address);
            Client.TurnOn();
        }
        Client.SetCharacter(Who);
    }

    public PlayerId Who { get; }
    public ShakyConnection Line { get; private set; } = null!;
    public TitleClient Client { get; private set; } = null!;
    public ConcurrentQueue<string> Log { get; } = new();
    public string File => Path.Combine(folder, "connection.json");
    public SavedData Saved => new SavedFile(File).Load(_ => { });
    public ClientView View => Client.View;
    public string? Wanted => View.Wanted?.Title.Text;

    private void Start()
    {
        Line = new ShakyConnection(address);
        Client = new TitleClient(new SavedFile(File), Log.Enqueue, Line, Hurried, server.Clock);
    }

    /// <summary>Closes the game and starts it again.</summary>
    public void Relaunch(bool offline = false)
    {
        Client.Dispose();
        Start();
        if (offline) Line.Drop();
        Client.SetCharacter(Who);
    }

    /// <summary>What the plugin does once Honorific shows the title.</summary>
    public CurrentTitle? Show() => View.Wanted is { } w ? Client.TitleShown(w.Revision) : null;

    public List<Notice> Notices()
    {
        var all = new List<Notice>();
        while (Client.NextNotice() is { } n) all.Add(n);
        return all;
    }

    public void Dispose()
    {
        Client.Dispose();
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }
}

/// <summary>The plugin's side: connecting, retrying, and what stays right when the connection doesn't.</summary>
static class ClientChecks
{
    private static readonly TitleDesign Fancy = new("Star of the Show", true, new Rgb(1, 0.5f, 0.25f), new Rgb(0.1f, 0.2f, 0.3f), new Rgb(0, 0, 1), Gradients.TwoColor, TitleAnimation.Wave);

    /// <summary>Waits for something that should happen by itself soon.</summary>
    private static async Task<bool> Soon(Func<bool> happened, int seconds = 10)
    {
        for (var until = Environment.TickCount64 + seconds * 1000; Environment.TickCount64 < until; await Task.Delay(10))
            if (happened()) return true;
        return happened();
    }

    private static Task<bool> Online(Desk d) => Soon(() => d.View.Status == ConnectionStatus.Online);
    private static FriendCharacter? Friend(Desk d) => d.View.State?.Friends.SelectMany(f => f.Characters).FirstOrDefault();
    private static long Now(TestServer s) => s.Clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>Two connected players, where the first may set the second's title.</summary>
    private static async Task<(Desk Rose, Desk Lily, long LilyId)> Friends(TestServer server)
    {
        Desk rose = new(server, "Rose Petal"), lily = new(server, "Lily Pond");
        await Online(rose);
        await Online(lily);
        rose.Client.Ask("Lily Pond", 40);
        await Soon(() => lily.View.Requests.Any());
        lily.Client.Answer(lily.View.Requests.Single(), Answers.Approve);
        await Soon(() => Friend(rose) != null);
        rose.Notices();
        return (rose, lily, Friend(rose)!.Id);
    }

    public static async Task Connecting(Report t)
    {
        await using var server = await TestServer.Start(holdFor: TimeSpan.FromSeconds(2));
        using (var shy = new Desk(server, "Shy Violet", turnOn: false))
        {
            await Task.Delay(300);
            t.Check("nothing is sent before \"Turn on\"", shy.Line.Calls.IsEmpty && shy.View.Status == ConnectionStatus.Off && shy.View.ServerAddress == SavedData.DefaultServer);
        }

        using var rose = new Desk(server, "Rose Petal");
        t.Check("turning on connects", await Online(rose));
        t.Check("it registers, claims the character, then listens", rose.Line.Calls.Take(2).SequenceEqual(["POST /v1/register", "POST /v1/character"]) && rose.Line.Calls.ElementAt(2).StartsWith("GET /v1/state/"));
        t.Check("the key is saved", InstallKey.IsValid(rose.Saved.Key ?? "") && rose.Saved is { Registered: true, TurnedOn: true });
        t.Check("the key isn't in the log, and printing the saved data doesn't show it", rose.Log.All(l => !l.Contains(rose.Saved.Key!)) && !rose.Saved.ToString().Contains(rose.Saved.Key!));

        var key = rose.Saved.Key;
        var known = rose.Line.Calls.Count;
        rose.Relaunch();
        await Online(rose);
        t.Check("the next start uses the same key and doesn't register again", rose.Saved.Key == key && !rose.Line.Calls.Contains("POST /v1/register"));

        // The answer to the very first message gets lost, so the plugin can't tell whether the server knows it.
        using var fern = new Desk(server, "Fern Leaf", turnOn: false);
        fern.Line.LoseAnswersTo = "POST /v1/register";
        fern.Line.LoseHowMany = 2;
        fern.Client.UseServer(server.Address);
        fern.Client.TurnOn();
        t.Check("a lost answer to registering is retried with the same key", await Online(fern) && fern.Line.Calls.Count(c => c == "POST /v1/register") == 3 && server.Store.FindInstall(fern.Saved.Key!) != null);

        rose.Client.SetCharacter(null);
        t.Check("logging out stops it", rose.View.Status == ConnectionStatus.NoCharacter);
        await Task.Delay(100);
        var quiet = rose.Line.Calls.Count;
        await Task.Delay(300);
        t.Check("and nothing more is sent", rose.Line.Calls.Count == quiet);
        rose.Client.SetCharacter(new PlayerId("Rose Alt", 40));
        t.Check("another character gets its own claim", await Online(rose) && rose.Saved.Characters.Count == 2);

        // The connection drops for a while.
        rose.Log.Clear();
        rose.Line.Drop();
        t.Check("a drop shows as reconnecting", await Soon(() => rose.View.Status == ConnectionStatus.Reconnecting));
        await Task.Delay(1200);
        t.Check("many failed tries write one log line, not one each", rose.Log.Count == 1);
        rose.Line.Restore();
        t.Check("it comes back by itself", await Online(rose));
        t.Check("and tells the user nothing", rose.Notices().Count == 0);

        using var thief = new Desk(server, "Fern Leaf");
        t.Check("a taken name stops it, with a clear message", await Soon(() => thief.View.Status == ConnectionStatus.NameTaken) && thief.View.StatusText!.Contains("already uses this character"));
        var tries = thief.Line.Calls.Count;
        await Task.Delay(400);
        t.Check("and it doesn't keep asking", thief.Line.Calls.Count == tries);
        server.Store.Release(server.Store.Claims("Fern Leaf").Single().Id);
        fern.Client.SetCharacter(null);
        thief.Client.TryAgain();
        t.Check("after the name is released, \"Try again\" works", await Online(thief));

        // The server loses track of an install that has been away too long.
        thief.Client.SetCharacter(null);
        server.Clock.Skip(TimeSpan.FromDays(91));
        server.Store.Expire();
        thief.Client.SetCharacter(thief.Who);
        t.Check("a forgotten install stops, with a clear message", await Soon(() => thief.View.Status == ConnectionStatus.Forgotten) && thief.View.StatusText!.Contains("no longer knows"));
        thief.Client.StartAgain();
        t.Check("\"Start again\" sets it up as new", await Online(thief));

        // Something else answers: a login page, then a crashed server.
        thief.Line.Instead = _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html>Please log in</html>") };
        thief.Client.TryAgain();
        t.Check("a wifi login page counts as no connection", await Soon(() => thief.View.Status == ConnectionStatus.Reconnecting));
        thief.Line.Instead = _ => new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway);
        await Task.Delay(300);
        t.Check("so does a server that's down behind its front door", thief.View.Status == ConnectionStatus.Reconnecting);
        thief.Line.Instead = null;
        t.Check("and both recover", await Online(thief));

        t.Check("https addresses are fine, and http only on this PC", Access.IsSafe("https://title.example.com") && Access.IsSafe("http://127.0.0.1:5210") && Access.IsSafe("http://localhost:5210")
            && !Access.IsSafe("http://title.example.com") && !Access.IsSafe("ftp://127.0.0.1") && !Access.IsSafe("nonsense") && !Access.IsSafe(""));

        var retry = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        var waits = Enumerable.Range(0, 50).Select(_ => retry.Next().TotalSeconds).ToList();
        t.Check("waits between tries grow, up to a minute", waits[0] is >= 0.5 and <= 1 && waits[3] is >= 4 and <= 8 && waits.Skip(6).All(w => w is >= 30 and <= 60));
        t.Check("and differ from each other", waits.Skip(6).Distinct().Count() > 30);
    }

    public static async Task Friendship(Report t)
    {
        await using var server = await TestServer.Start();
        using Desk rose = new(server, "Rose Petal"), lily = new(server, "Lily Pond");
        await Online(rose);
        await Online(lily);

        rose.Client.Ask("No Body", 40);
        t.Check("asking someone without CozyTitle says so", await Soon(() => rose.View.Errands.IsEmpty) && rose.Notices() is [{ IsProblem: true, Text: var none }] && none.Contains("doesn't have CozyTitle"));
        rose.Client.Ask("Lily Pond", 40);
        t.Check("asking someone who has it says \"Request sent\"", await Soon(() => rose.View.Errands.IsEmpty) && rose.Notices() is [{ IsProblem: false, Text: "Request sent to Lily Pond." }]);
        t.Check("the other player sees the request", await Soon(() => lily.View.Requests.Any()) && lily.View.Requests.Single() is { Name: "Rose Petal", World: 40 });

        // The answer reaches the server, but the plugin doesn't hear back and says it again.
        lily.Line.LoseAnswersTo = "POST /v1/permissions/";
        lily.Line.LoseHowMany = 1;
        lily.Client.Answer(lily.View.Requests.Single(), Answers.Approve);
        t.Check("a request disappears as soon as it's answered", !lily.View.Requests.Any());
        t.Check("approving arrives, even when its answer gets lost", await Soon(() => Friend(rose) is { Name: "Lily Pond" }) && await Soon(() => lily.View.Errands.IsEmpty) && lily.Notices().Count == 0);

        // Blocking while offline: the title goes at once, the server hears later.
        var lilyId = Friend(rose)!.Id;
        rose.Client.Send(lilyId, new TitleDesign("Rude"));
        await Soon(() => lily.Wanted == "Rude");
        lily.Line.Drop();
        lily.Client.Answer(lily.View.State!.Approved.Single(), Answers.Block);
        t.Check("blocking takes their title off at once, even offline", lily.Wanted == null && lily.View.IsWaiting(lily.View.State!.Approved.Single().Id));
        lily.Relaunch(offline: true);
        t.Check("it stays off after a restart without a connection", lily.Wanted == null);
        lily.Line.Restore();
        t.Check("the block reaches the server once it's back", await Soon(() => lily.View.State?.Blocked.Count == 1) && lily.View.State!.Approved.Count == 0);

        await Soon(() => Friend(rose) == null);
        rose.Notices();
        rose.Client.Ask("Lily Pond", 40);
        await Soon(() => rose.View.Errands.IsEmpty);
        t.Check("a blocked person who asks sees the same as anyone", rose.Notices() is [{ IsProblem: false, Text: "Request sent to Lily Pond." }]
            && await Soon(() => rose.View.State!.Friends.Count == 1) && rose.View.State!.Friends.Single().Status == PermissionStatus.Pending);
        await Task.Delay(200);
        t.Check("and the one who blocked them sees nothing", !lily.View.Requests.Any());
        rose.Client.Send(lilyId, new TitleDesign("Still rude"));
        await Soon(() => rose.View.Errands.IsEmpty);
        t.Check("their titles are refused", rose.View.SendText(lilyId, Now(server)) == "You don't have permission to set this title." && lily.Wanted == null);

        lily.Client.Unblock(lily.View.State!.Blocked.Single());
        await Soon(() => lily.View.State!.Blocked.Count == 0);
        rose.Client.Ask("Lily Pond", 40);
        await Soon(() => lily.View.Requests.Any());
        lily.Client.Answer(lily.View.Requests.Single(), Answers.Decline);
        t.Check("declining shows as declined", await Soon(() => rose.View.State!.Friends.SingleOrDefault()?.Status == PermissionStatus.Declined));

        rose.Client.Ask("Lily Pond", 40);
        await Soon(() => lily.View.Requests.Any());
        lily.Client.Answer(lily.View.Requests.Single(), Answers.Approve, all: true);
        await Soon(() => Friend(rose) != null && lily.View.State!.Approved.Any());
        rose.Client.Send(lilyId, new TitleDesign("Nice"));
        await Soon(() => lily.Wanted == "Nice");
        lily.Client.Revoke(lily.View.State!.Approved.Single());
        t.Check("revoking takes the title off at once", lily.Wanted == null);
        t.Check("and ends the permission", await Soon(() => rose.View.State!.Friends.Count == 0) && lily.View.State!.Title == null);
    }

    public static async Task Sending(Report t)
    {
        await using var server = await TestServer.Start(titleEvery: TimeSpan.FromMilliseconds(300));
        var (rose, lily, lilyId) = await Friends(server);
        using var _1 = rose; using var _2 = lily;
        string? Says() => rose.View.SendText(lilyId, Now(server));
        long Sends() => server.Store.Counts().Titles;

        rose.Client.Send(lilyId, Fancy);
        t.Check("a sent title arrives with every part unchanged", await Soon(() => lily.View.Wanted?.Title == Fancy) && lily.View.Title!.Sent.FromName == "Rose Petal");
        t.Check("before it shows, the sender doesn't see \"Delivered\"", await Soon(() => Friend(rose)?.Title != null) && Says() == "Sent. Waiting for their game...");
        server.Clock.Skip(TimeSpan.FromSeconds(20));
        t.Check("after a while it says when it will appear", Says() == "Will appear when they log in");
        t.Check("showing it announces it once", lily.Show()?.Title == Fancy && lily.Show() == null);
        t.Check("and the sender sees \"Delivered\"", await Soon(() => Says() == "Delivered"));
        lily.Relaunch();
        await Online(lily);
        t.Check("a restart doesn't announce it again", lily.View.Wanted?.Title == Fancy && lily.Show() == null);

        // The server gets the title, but the connection drops before its answer comes back.
        await Task.Delay(300);
        var before = lily.View.Wanted!.Revision;
        rose.Line.LoseAnswersTo = "POST /v1/titles";
        rose.Line.LoseHowMany = 3;
        rose.Client.Send(lilyId, new TitleDesign("Dropped"));
        await Soon(() => rose.View.Errands.IsEmpty);
        t.Check("a drop mid-send is retried", rose.Line.Calls.Count(c => c == "POST /v1/titles") >= 5);
        t.Check("and the title arrives once, not four times", await Soon(() => lily.Wanted == "Dropped") && lily.View.Wanted!.Revision == before + 1);

        // The drop comes first, and the title is even sent across a restart.
        await Task.Delay(300);
        rose.Line.Drop();
        rose.Client.Send(lilyId, new TitleDesign("First try"));
        await Soon(() => rose.View.Status == ConnectionStatus.Reconnecting);
        t.Check("offline, it says the title will be sent later", Says()!.StartsWith("No connection right now"));
        rose.Client.Send(lilyId, new TitleDesign("Second try"));
        t.Check("a newer title takes the place of one still waiting", rose.View.Errands.OfType<SendErrand>().Single().Title.Text == "Second try");
        var sendId = rose.View.Errands.OfType<SendErrand>().Single().SendId;
        rose.Relaunch(offline: true);
        t.Check("a waiting title survives a restart with the same ID", rose.View.Errands.OfType<SendErrand>().Single().SendId == sendId);
        rose.Line.Restore();
        t.Check("and arrives after reconnecting", await Soon(() => lily.Wanted == "Second try") && lily.View.Wanted!.Revision == before + 2);

        // The answer is lost, and before the retry the wearer clears the title.
        await Task.Delay(300);
        rose.Line.LoseAnswersTo = "POST /v1/titles";
        rose.Line.LoseHowMany = int.MaxValue;
        rose.Client.Send(lilyId, new TitleDesign("Unwanted"));
        await Soon(() => lily.Wanted == "Unwanted");
        lily.Client.Clear();
        await Soon(() => lily.View.Errands.IsEmpty);
        rose.Line.LoseHowMany = 0;
        await Soon(() => rose.View.Errands.IsEmpty);
        await Task.Delay(200);
        t.Check("a late retry doesn't bring back a cleared title", lily.Wanted == null && Sends() == 0);

        // Faster than the server allows.
        await Task.Delay(300);
        rose.Client.Send(lilyId, new TitleDesign("Quick one"));
        await Soon(() => rose.View.Errands.IsEmpty);
        rose.Client.Send(lilyId, new TitleDesign("Quick two"));
        t.Check("sending too fast waits its turn instead of failing", await Soon(() => lily.Wanted == "Quick two") && rose.Notices().Count == 0);
        lily.Show();
        await Soon(() => Says() == "Delivered");
        lily.Client.Clear();
        t.Check("the sender sees when it's cleared", await Soon(() => Says()?.StartsWith("It's not on anymore") == true));

        // Taking back your own title.
        await Task.Delay(300);
        rose.Client.Send(lilyId, new TitleDesign("Oops"));
        await Soon(() => Friend(rose)?.Title != null && lily.Wanted == "Oops");
        rose.Client.TakeBack(lilyId, Friend(rose)!.Title!.Revision);
        t.Check("the sender can take their title off", await Soon(() => lily.Wanted == null) && await Soon(() => Says() == null));

        // A day without a connection.
        rose.Line.Drop();
        rose.Client.Send(lilyId, new TitleDesign("Too late"));
        server.Clock.Skip(TimeSpan.FromDays(1.1));
        rose.Line.Restore();
        t.Check("after a day offline a title isn't sent anymore, and the user hears why", await Soon(() => rose.View.Errands.IsEmpty) && Says()!.Contains("for a day") && rose.Notices().Count == 1);

        // One message the server can't handle must not hold up the rest.
        rose.Line.Instead = r => r.RequestUri!.AbsolutePath == "/v1/titles" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;
        rose.Client.Send(lilyId, new TitleDesign("Breaks it"));
        rose.Client.Ask("Lily Pond", 40);
        t.Check("a message that keeps failing on the server gives way to the next", await Soon(() => rose.View.Errands.IsEmpty) && rose.Notices().Any(n => n.Text.Contains("already set")));
    }

    public static async Task Receiving(Report t)
    {
        await using var server = await TestServer.Start();
        var (rose, lily, lilyId) = await Friends(server);
        using var _1 = rose; using var _2 = lily;

        lily.Client.SetCharacter(null);
        rose.Client.Send(lilyId, new TitleDesign("While away"));
        await Soon(() => rose.View.Errands.IsEmpty);
        lily.Client.SetCharacter(lily.Who);
        t.Check("a title sent while someone is offline is there when they log in", await Soon(() => lily.Wanted == "While away"));
        lily.Show();

        lily.Relaunch(offline: true);
        t.Check("the title stays on without the server", lily.Wanted == "While away" && await Soon(() => lily.View.Status == ConnectionStatus.Reconnecting) && lily.Wanted == "While away");
        t.Check("clearing works offline, at once", lily.Client.Clear() && lily.Wanted == null);
        t.Check("clearing again says there's nothing to clear", !lily.Client.Clear());
        lily.Relaunch(offline: true);
        t.Check("it stays cleared after a restart", lily.Wanted == null);
        lily.Line.LoseAnswersTo = "DELETE /v1/titles/";
        lily.Line.LoseHowMany = 2;
        lily.Line.Restore();
        await Online(lily);
        var cameBack = false;
        t.Check("the server hears about it later, even if its first answers get lost", await Soon(() => { cameBack |= lily.Wanted != null; return lily.View.Errands.IsEmpty; }) && server.Store.Counts().Titles == 0);
        t.Check("and the title never flashes back on", !cameBack);

        // A clear that's late: a new title arrived in the meantime.
        rose.Client.Send(lilyId, new TitleDesign("Old"));
        await Soon(() => lily.Wanted == "Old");
        lily.Line.Drop();
        lily.Client.Clear();
        rose.Client.Send(lilyId, new TitleDesign("New"));
        await Soon(() => rose.View.Errands.IsEmpty);
        lily.Line.Restore();
        t.Check("a late clear leaves a newer title alone", await Soon(() => lily.Wanted == "New") && await Soon(() => lily.View.Errands.IsEmpty) && server.Store.Counts().Titles == 1);

        // The off switch.
        lily.Line.Drop();
        lily.Client.SetAccepting(false);
        t.Check("the off switch hides the title at once, even offline", lily.Wanted == null && lily.View.Title != null);
        lily.Line.Restore();
        await Soon(() => lily.View.State?.Accepting == false);
        rose.Client.Send(lilyId, new TitleDesign("Knock knock"));
        t.Check("while it's off, new titles are refused", await Soon(() => rose.View.SendText(lilyId, Now(server))?.Contains("turned CozyTitle off") == true));
        lily.Client.SetAccepting(true);
        t.Check("turning it back on brings the title back", lily.Wanted == "New" && await Soon(() => lily.View.State?.Accepting == true));

        // Deleting.
        lily.Line.Drop();
        var problem = await lily.Client.DeleteMyData();
        t.Check("deleting without a connection says it didn't work, and keeps everything", problem != null && lily.View.TurnedOn && lily.Wanted == "New");
        lily.Line.Restore();
        await Online(lily);
        var key = lily.Saved.Key!;
        lily.Line.LoseAnswersTo = "DELETE /v1/me";
        lily.Line.LoseHowMany = 1;
        problem = await lily.Client.DeleteMyData();
        t.Check("if the answer to deleting gets lost, it doesn't claim it worked", problem != null);
        await Soon(() => lily.View.Status == ConnectionStatus.Forgotten);
        problem = await lily.Client.DeleteMyData();
        t.Check("trying again finishes it", problem == null && server.Store.FindInstall(key) == null);
        t.Check("then nothing is left here either, and it's back to the first-run screen", lily.View.Status == ConnectionStatus.Off && lily.Wanted == null
            && lily.Saved is { Key: null, TurnedOn: false, Characters.IsEmpty: true, Errands.IsEmpty: true });
        var calls = lily.Line.Calls.Count;
        await Task.Delay(300);
        t.Check("and nothing more is sent", lily.Line.Calls.Count == calls);

        File.WriteAllText(lily.File, "{ half a fi");
        lily.Relaunch();
        t.Check("a damaged saved file is set aside, not deleted", lily.View.Status == ConnectionStatus.Off && Directory.GetFiles(Path.GetDirectoryName(lily.File)!, "*.unreadable-*").Length == 1);
    }

    /// <summary>When a title is put back on, with made-up times. No server and no game.</summary>
    public static Task Keeping(Report t)
    {
        var keeper = new TitleKeeper();
        var title = new WantedTitle(1, new TitleDesign("Mine"));
        var now = TimeSpan.Zero;
        string? honorific = null; // what Honorific shows
        var oursOn = false;
        bool ready = true, loaded = true, obeys = true;
        var looks = 0;

        // One moment in the game: ask the keeper what to do, and do it.
        KeeperStep Tick(WantedTitle? want, double seconds)
        {
            now += TimeSpan.FromSeconds(seconds);
            var step = keeper.Next(want, new GameNow(ready, loaded, oursOn), now, () => { looks++; return honorific == want?.Title.Text; });
            if (step == KeeperStep.Apply)
            {
                if (obeys) honorific = want!.Title.Text;
                oursOn = true;
                keeper.Applied(obeys, now);
            }
            if (step == KeeperStep.Clear) { honorific = null; oursOn = false; }
            return step;
        }

        t.Check("it waits a moment after Honorific starts", Tick(title, 0) == KeeperStep.Nothing && Tick(title, 1) == KeeperStep.Nothing && looks == 0);
        t.Check("then puts the title on", Tick(title, 0.6) == KeeperStep.Apply && keeper.IsOn);
        looks = 0;
        for (var i = 0; i < 600; i++) Tick(title, 1 / 60d);
        t.Check("it looks every few seconds, not every frame", looks is >= 3 and <= 4);

        for (var i = 0; i < 5; i++)
        {
            loaded = false;
            Tick(title, 2);
            honorific = null;
            loaded = true;
            Tick(title, 1);
        }
        t.Check("many loading screens in a row aren't mistaken for a fight", !keeper.GaveUp && honorific == "Mine");
        honorific = null; // Honorific tidying up a moment after the loading screen
        Tick(title, 3.1);
        t.Check("nor is losing it right after one", !keeper.GaveUp && honorific == "Mine");

        ready = false;
        honorific = null;
        Tick(title, 1);
        ready = true;
        t.Check("after Honorific restarts it waits, then puts it back", Tick(title, 1) == KeeperStep.Nothing && Tick(title, 1.6) == KeeperStep.Apply);
        honorific = null;
        keeper.HonorificRestarted(now);
        t.Check("also when the restart was too quick to notice", Tick(title, 0.5) == KeeperStep.Nothing && Tick(title, 1) == KeeperStep.Nothing && Tick(title, 0.6) == KeeperStep.Apply);

        Tick(title, 20);
        honorific = "Theirs";
        t.Check("a replaced title is put back", Tick(title, 3) == KeeperStep.Apply);
        honorific = "Theirs";
        t.Check("twice", Tick(title, 3) == KeeperStep.Apply);
        honorific = "Theirs";
        t.Check("the third time in a minute it gives up", Tick(title, 3) == KeeperStep.Nothing && keeper.GaveUp && honorific == "Theirs");
        t.Check("and stays that way", Tick(title, 300) == KeeperStep.Nothing);
        keeper.TryAgain();
        t.Check("until the user says to try again", Tick(title, 0.1) == KeeperStep.Apply && !keeper.GaveUp);

        for (var i = 0; i < 6; i++)
        {
            Tick(title, 32);
            honorific = "Theirs";
            Tick(title, 3);
        }
        t.Check("losing it only now and then isn't a fight", !keeper.GaveUp && honorific == "Mine");

        obeys = false;
        honorific = null;
        for (var i = 0; i < 10; i++) Tick(title, 3);
        t.Check("it also gives up if Honorific never shows it", keeper.GaveUp);
        obeys = true;
        var next = title with { Revision = 2 };
        t.Check("a new title gets a new chance, even with the same words", Tick(next, 0.1) == KeeperStep.Apply && !keeper.GaveUp);

        loaded = false;
        t.Check("clearing on a loading screen waits until it's over", Tick(null, 1) == KeeperStep.Nothing && oursOn);
        loaded = true;
        t.Check("then takes it off, once", Tick(null, 1) == KeeperStep.Clear && Tick(null, 5) == KeeperStep.Nothing);

        // Popups.
        var prompts = new RequestPrompts();
        t.Check("a new request opens the window", prompts.Next([1], busy: false) == Prompt.OpenWindow);
        t.Check("only once", prompts.Next([1], busy: false) == Prompt.Nothing);
        t.Check("in a duty it's one chat notice instead", prompts.Next([1, 2], busy: true) == Prompt.ChatNotice && prompts.Next([1, 2], busy: true) == Prompt.Nothing && prompts.Next([1, 2, 3], busy: true) == Prompt.Nothing);
        t.Check("and the window opens afterwards", prompts.Next([1, 2, 3], busy: false) == Prompt.OpenWindow && prompts.Next([1, 2, 3], busy: false) == Prompt.Nothing);
        t.Check("a request already seen doesn't cause a notice", prompts.Next([1, 2, 3], busy: true) == Prompt.Nothing);

        // The first-run screen promises the same as the README.
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "README.md"))) folder = folder.Parent;
        var readme = folder == null ? "" : File.ReadAllText(Path.Combine(folder.FullName, "README.md")).ReplaceLineEndings("\n");
        var section = readme.Split("\n## What the server stores\n").ElementAtOrDefault(1)?.Split("\n## ")[0] ?? "";
        t.Check("the first-run screen lists the same stored data as the README", section.Split('\n').Where(l => l.StartsWith("- ")).Select(l => l[2..]).SequenceEqual(WhatIsStored.Items) && section.Contains(WhatIsStored.Never));
        return Task.CompletedTask;
    }
}
