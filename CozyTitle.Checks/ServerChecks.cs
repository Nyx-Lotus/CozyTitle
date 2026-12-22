using System.Diagnostics;
using CozyTitle.Core;
using CozyTitle.Server;

namespace CozyTitle.Checks;

/// <summary>Simulated players using a real server over HTTP. Rose sends titles and Lily wears them; Thorn misbehaves.</summary>
static class ServerChecks
{
    private static readonly TitleDesign Fancy = new("Star of the Show", true, new Rgb(1, 0.5f, 0.25f), new Rgb(0.1f, 0.2f, 0.3f), new Rgb(0, 0, 1), Gradients.TwoColor, TitleAnimation.Wave);

    public static async Task Identity(Report t)
    {
        await using var server = await TestServer.Start();
        var rose = await server.Join("Rose Petal");
        t.Check("a new install can register and claim a character", rose.Id > 0);
        t.Check("registering again changes nothing", (await rose.Register()).Ok && (await rose.State()) != null);
        t.Check("claiming the same character again gives the same id", (await rose.Play("Rose Petal")).Value!.Id == rose.Id);

        var thorn = await server.Join("Thorn Bush");
        var taken = await thorn.Play("Rose Petal");
        t.Check("someone else can't claim it", taken is { Status: 409, Error: Errors.NameTaken });
        t.Check("different capitals don't get around that", (await thorn.Play("Rose PETAL")).Status == 409);
        t.Check("the same name on another world is a different character", (await thorn.Play("Rose Petal", 41)).Ok);
        t.Check("you can't read someone else's state", (await thorn.Call<StateResponse>(HttpMethod.Get, $"/v1/state/{rose.Id}")).Status == 404);

        var stranger = new Player(server, InstallKey.New(), "10.9.9.9");
        t.Check("an unknown key is refused", await stranger.Play("Some One") is { Status: 401, Error: Errors.UnknownInstall });
        t.Check("no key is refused", (await new Player(server, "", "10.9.9.9").Play("Some One")).Status == 401);
        t.Check("a weak key can't register", (await new Player(server, "password", "10.9.9.9").Register()).Status == 400);
        foreach (var bad in new[] { "Rose", "rose petal", "Rose Petal Too", "Visit Example.com", "R Petal", "Rose\nPetal", "Abcdefghijklmno Pqrstuvwx", "" })
            t.Check($"\"{bad.Replace("\n", "\\n")}\" isn't a character name", (await thorn.Play(bad)).Status == 400);
        t.Check("names with ' and - are fine", (await thorn.Play("J'olie Rose-may")).Ok);
        t.Check("world 0 isn't a world", (await thorn.Play("Thorn Bush", 0)).Status == 400);
        t.Check("broken messages are refused politely", await thorn.Call<object>(HttpMethod.Post, "/v1/character", "{nope") is { Status: 400, Error: Errors.Invalid });
        t.Check("messages with parts missing are too", await thorn.Call<object>(HttpMethod.Post, "/v1/character", "{\"world\":40}") is { Status: 400, Error: Errors.Invalid });
        t.Check("huge messages are refused", (await thorn.Call<object>(HttpMethod.Post, "/v1/character", "{\"name\":\"" + new string('a', 10_000) + "\",\"world\":40}")).Status == 413);

        var files = Directory.GetFiles(server.Folder).Select(f => { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var r = new StreamReader(s, System.Text.Encoding.Latin1); return r.ReadToEnd(); });
        t.Check("keys aren't stored, only their hashes", files.All(f => !f.Contains(rose.Key)));
    }

    public static async Task Permissions(Report t)
    {
        await using var server = await TestServer.Start();
        var rose = await server.Join("Rose Petal");
        var lily = await server.Join("Lily Pond");
        t.Check("asking someone without CozyTitle says so", await rose.Ask("No Body") is { Status: 404, Error: Errors.NoCozyTitle });
        t.Check("you can't ask yourself", (await rose.Ask(rose)).Status == 400);
        t.Check("without permission, sending is refused", await rose.Send(lily, "Hi") is { Status: 403, Error: Errors.NotAllowed });

        t.Check("asking works", (await rose.Ask(lily)).Value?.Status == PermissionStatus.Pending);
        await rose.Ask(lily);
        var request = (await lily.State()).Requests.Single();
        t.Check("the request shows who asked, once", request is { Name: "Rose Petal", World: 40, Character: "Lily Pond" });
        t.Check("the asker sees it as pending", (await rose.State()).Friends.Single() is { Status: PermissionStatus.Pending, Characters.Count: 0 });
        t.Check("asking isn't enough to send", (await rose.Send(lily, "Hi")).Status == 403);
        t.Check("the asker can't approve it themselves", (await rose.Answer(request.Id, Answers.Approve)).Status == 404 && (await rose.Send(lily, "Hi")).Status == 403);

        await lily.Answer(request.Id, Answers.Decline);
        t.Check("a no is shown as declined", (await rose.State()).Friends.Single().Status == PermissionStatus.Declined);
        t.Check("and sending stays refused", (await rose.Send(lily, "Hi")).Status == 403);
        await rose.Befriend(lily);
        t.Check("asking again after a no can get a yes", (await rose.State()).Friends.Single() is { Status: PermissionStatus.Approved, Characters: [{ Name: "Lily Pond" }] });
        t.Check("asking when already approved says so", (await rose.Ask(lily)).Value?.Status == PermissionStatus.Approved);
        t.Check("one yes allows many titles", (await rose.Send(lily, "One")).Ok && (await rose.Send(lily, "Two")).Ok && await lily.Wearing() == "Two");
        t.Check("it only goes one way", (await lily.Send(rose, "Hi")).Status == 403);
        t.Check("approving twice is a harmless retry", (await lily.Answer((await lily.State()).Approved.Single().Id, Answers.Approve)).Ok);

        // Alts: a normal yes covers one character and doesn't reveal others.
        var lilyMain = lily.Id;
        await lily.Play("Lily Alt");
        t.Check("a yes doesn't cover other characters", (await rose.Send(lily.Id, new TitleDesign("Hi"))).Status == 403);
        t.Check("and doesn't reveal them", (await rose.State()).Friends.Single().Characters.Count == 1);
        await rose.Ask("Lily Alt");
        await lily.Answer((await lily.State()).Requests.Single().Id, Answers.Approve, all: true);
        t.Check("\"all my characters\" covers them all", (await rose.State()).Friends.Single().Characters.Count == 2
            && (await rose.Send(lily.Id, new TitleDesign("Alt"))).Ok && (await rose.Send(lilyMain, new TitleDesign("Main"))).Ok);
        await lily.Play("Lily New");
        t.Check("including ones made later", (await rose.Send(lily.Id, new TitleDesign("New"))).Ok);

        await lily.End((await lily.State()).Approved.Single().Id);
        t.Check("taking permission back removes their titles", await lily.Wearing() == null);
        t.Check("and refuses new ones", (await rose.Send(lily.Id, new TitleDesign("Hi"))).Status == 403 && (await rose.State()).Friends.Count == 0);

        await rose.Befriend(lily);
        var thorn = await server.Join("Thorn Bush");
        var permission = (await lily.State()).Approved.Single().Id;
        await thorn.End(permission);
        t.Check("strangers can't end a permission", (await lily.State()).Approved.Count == 1);
        await rose.Send(lily, "Keep");
        await rose.End(permission);
        t.Check("a sender who gives up permission leaves the title on", await lily.Wearing() == "Keep" && (await rose.Send(lily, "Hi")).Status == 403);
    }

    public static async Task Titles(Report t)
    {
        await using var server = await TestServer.Start();
        var rose = await server.Join("Rose Petal");
        var lily = await server.Join("Lily Pond");
        var fern = await server.Join("Fern Leaf");
        await rose.Befriend(lily);
        await fern.Befriend(lily);

        await rose.Send(lily.Id, Fancy);
        var got = (await lily.State()).Title!;
        t.Check("every part of a title arrives unchanged", got.Title == Fancy && got is { FromName: "Rose Petal", FromWorld: 40 });
        SentTitle? Mine(StateResponse s) => s.Friends.Single().Characters.Single().Title;
        t.Check("the sender sees it isn't delivered yet", Mine(await rose.State()) is { Delivered: false });
        await lily.Delivered(got.Revision - 1);
        t.Check("an old confirmation doesn't count", Mine(await rose.State()) is { Delivered: false });
        await lily.Delivered(got.Revision);
        t.Check("then sees that it is", Mine(await rose.State()) is { Delivered: true });

        foreach (var (what, bad) in new (string, TitleDesign)[] { ("too long", new(new string('a', 33))), ("empty", new("")), ("with a line break", new("a\nb")),
            ("with an impossible color", new("Hi", Color: new Rgb(2, 0, 0))), ("with an unknown gradient", new("Hi", Gradient: 16)), ("with an unknown animation", new("Hi", Gradient: 1, Animation: (TitleAnimation)9)) })
            t.Check($"a title that's {what} is refused by the server", (await rose.Send(lily.Id, bad)).Status == 400);
        t.Check("a title with no text at all is too", (await rose.Call<object>(HttpMethod.Post, "/v1/titles", $"{{\"sendId\":\"{Guid.NewGuid()}\",\"character\":{lily.Id},\"title\":{{\"text\":null}}}}")).Status == 400);
        t.Check("and none of those changed anything", (await lily.State()).Title!.Revision == got.Revision);

        // Retries.
        var id = Guid.NewGuid();
        var first = (await rose.Send(lily.Id, new TitleDesign("Once"), id)).Value!.Revision;
        var again = (await rose.Send(lily.Id, new TitleDesign("Once"), id)).Value!.Revision;
        t.Check("a retried send counts once", first == again && (await lily.State()).Title!.Revision == first);
        await fern.Send(lily, "Newer");
        await rose.Send(lily.Id, new TitleDesign("Once"), id);
        t.Check("a late retry doesn't undo a newer title", await lily.Wearing() == "Newer");
        t.Check("newest wins, and the first sender sees theirs is gone", Mine(await rose.State()) == null && Mine(await fern.State()) != null);

        // Clearing.
        var newer = (await lily.State()).Title!.Revision;
        t.Check("one sender can't clear another's title", (await rose.Clear(lily.Id, newer)).Value is { Cleared: false } && await lily.Wearing() == "Newer");
        var thorn = await server.Join("Thorn Bush");
        t.Check("a stranger can't clear anything", (await thorn.Clear(lily.Id, newer)).Status == 403);
        t.Check("an outdated clear leaves the new title on", (await lily.Clear(lily.Id, first)).Value is { Cleared: false } && await lily.Wearing() == "Newer");
        t.Check("the wearer can clear it", (await lily.Clear(lily.Id, newer)).Value is { Cleared: true } && await lily.Wearing() == null);
        t.Check("clearing twice is fine", (await lily.Clear(lily.Id, newer)).Ok);
        var lastId = Guid.NewGuid();
        var last = (await fern.Send(lily.Id, new TitleDesign("Last"), lastId)).Value!.Revision;
        await lily.Clear(lily.Id, last);
        await fern.Send(lily.Id, new TitleDesign("Last"), lastId);
        t.Check("a late retry doesn't bring back a cleared title", await lily.Wearing() == null);
        var mine = (await fern.Send(lily, "Oops")).Value!.Revision;
        t.Check("the sender can clear their own", (await fern.Clear(lily.Id, mine)).Value is { Cleared: true } && await lily.Wearing() == null);
        t.Check("clearing keeps the permission", (await fern.Send(lily, "Still Friends")).Ok);

        await lily.Accepting(false);
        t.Check("the off switch refuses new titles", await fern.Send(lily, "Hi") is { Status: 409, Error: Errors.NotAccepting });
        await lily.Accepting(true);
        t.Check("until it's back on", (await fern.Send(lily, "Welcome Back")).Ok);
    }

    public static async Task Blocking(Report t)
    {
        await using var server = await TestServer.Start();
        var lily = await server.Join("Lily Pond");
        var thorn = await server.Join("Thorn Bush");
        await thorn.Befriend(lily);
        await thorn.Send(lily, "Mean");
        await lily.Answer((await lily.State()).Approved.Single().Id, Answers.Block);
        t.Check("blocking takes their title off", await lily.Wearing() == null);
        t.Check("and refuses new ones", (await thorn.Send(lily, "Hi")).Status == 403);
        t.Check("the block is listed", (await lily.State()).Blocked is [{ Name: "Thorn Bush" }]);
        t.Check("a blocked person who asks sees \"sent\"", (await thorn.Ask(lily)).Value?.Status == PermissionStatus.Pending && (await thorn.State()).Friends.Single().Status == PermissionStatus.Pending);
        t.Check("but it never arrives", (await lily.State()).Requests.Count == 0);
        await thorn.Play("Thorn Alt");
        await thorn.Ask(lily);
        t.Check("asking from another character doesn't get around it", (await lily.State()).Requests.Count == 0);

        await thorn.DeleteEverything();
        var reborn = await server.Join("Thorn Bush");
        await reborn.Ask(lily);
        t.Check("starting over with the same name doesn't either", (await lily.State()).Requests.Count == 0);
        await reborn.Play("Thorn Other");
        await reborn.Ask(lily);
        t.Check("nor does switching characters after that", (await lily.State()).Requests.Count == 0);

        await lily.Unblock((await lily.State()).Blocked.Single().Id);
        await reborn.Ask(lily);
        t.Check("after unblocking, asking works again", (await lily.State()).Requests is [{ Name: "Thorn Other" }]);
        await lily.Answer((await lily.State()).Requests.Single().Id, Answers.Block);
        t.Check("blocking straight from a request looks unanswered to them", (await reborn.State()).Friends.Single().Status == PermissionStatus.Pending && (await lily.State()).Requests.Count == 0);
        var other = await server.Join("Fern Leaf");
        await other.Unblock((await lily.State()).Blocked.Single().Id);
        t.Check("nobody else can lift your block", (await lily.State()).Blocked.Count == 1);
    }

    public static async Task WaitingForChanges(Report t)
    {
        await using var server = await TestServer.Start(holdFor: TimeSpan.FromSeconds(2));
        var rose = await server.Join("Rose Petal");
        var lily = await server.Join("Lily Pond");
        var fern = await server.Join("Fern Leaf");
        await rose.Befriend(lily);

        var version = (await lily.State()).Version;
        t.Check("the same state has the same version", (await lily.State()).Version == version);
        var clock = Stopwatch.StartNew();
        t.Check("with nothing new, the question is held and then answered \"no\"", (await lily.Wait(version)).Status == 204 && clock.Elapsed > TimeSpan.FromSeconds(1.8));

        var fernWaits = fern.Wait((await fern.State()).Version);
        var lilyWaits = lily.Wait(version);
        await Task.Delay(200);
        clock.Restart();
        await rose.Send(lily, "Surprise");
        var news = await lilyWaits;
        t.Check($"a new title arrives right away ({clock.ElapsedMilliseconds} ms)", news.Value?.Title?.Title.Text == "Surprise" && clock.ElapsedMilliseconds < 1000);
        t.Check("people it doesn't concern aren't told", (await fernWaits).Status == 204);

        var roseWaits = rose.Wait((await rose.State()).Version);
        await Task.Delay(100);
        await lily.Delivered(news.Value!.Title!.Revision);
        t.Check("the sender hears about the delivery", (await roseWaits).Value?.Friends.Single().Characters.Single().Title is { Delivered: true });

        // Offline, then back.
        await rose.Send(lily, "While Away One");
        await rose.Send(lily, "While Away Two");
        t.Check("after being away you get the latest, not every step", (await lily.Wait(news.Value.Version)).Value?.Title?.Title.Text == "While Away Two");

        // A dropped connection: the plugin asks again while the server still holds the old question.
        version = (await lily.State()).Version;
        var old = lily.Wait(version);
        await Task.Delay(200);
        var fresh = lily.Wait(version);
        clock.Restart();
        t.Check("asking again lets go of the old question", (await old).Status == 204 && clock.ElapsedMilliseconds < 1000);
        await rose.Send(lily, "Still Here");
        t.Check("and the new one still gets the news", (await fresh).Value?.Title?.Title.Text == "Still Here");

        using var hangUp = new CancellationTokenSource(200);
        try { await lily.Wait((await lily.State()).Version, hangUp.Token); } catch (OperationCanceledException) { }
        for (var i = 0; i < 20 && server.Waiting.Count > 0; i++) await Task.Delay(50);
        t.Check("nothing is left behind when someone hangs up", server.Waiting.Count == 0);
    }

    public static async Task LimitsHold(Report t)
    {
        await using var server = await TestServer.Start(titleEvery: TimeSpan.FromSeconds(3));
        var rose = await server.Join("Rose Petal");
        var lily = await server.Join("Lily Pond");
        await rose.Befriend(lily);
        var id = Guid.NewGuid();
        await rose.Send(lily.Id, new TitleDesign("One"), id);
        t.Check("a second title straight away is refused", await rose.Send(lily, "Two") is { Status: 429, Error: Errors.TooFast } && await lily.Wearing() == "One");
        t.Check("but a retry isn't", (await rose.Send(lily.Id, new TitleDesign("One"), id)).Ok);
        await Task.Delay(3100);
        t.Check("after 3 seconds it works", (await rose.Send(lily, "Two")).Ok);

        var asker = await server.Join("Busy Bee");
        var answers = new List<int>();
        for (var i = 0; i < 11; i++) answers.Add((await asker.Ask("No Body")).Status);
        t.Check("the 11th request in an hour is refused", answers.Take(10).All(s => s == 404) && answers[10] == 429);

        var installs = new List<int>();
        for (var i = 0; i < 6; i++) installs.Add((await new Player(server, InstallKey.New(), "10.5.5.5").Register()).Status);
        t.Check("the 6th new install from one address is refused", installs.Take(5).All(s => s == 204) && installs[5] == 429);
        t.Check("another address isn't affected", (await new Player(server, InstallKey.New(), "10.5.5.6").Register()).Ok);
        t.Check("a home's many IPv6 addresses count as one", Limits.Address(System.Net.IPAddress.Parse("2001:db8:1:2::1")) == Limits.Address(System.Net.IPAddress.Parse("2001:db8:1:2:ffff::9"))
            && Limits.Address(System.Net.IPAddress.Parse("2001:db8:1:2::1")) != Limits.Address(System.Net.IPAddress.Parse("2001:db8:1:3::1")));

        using var flood = new Limits(new Options());
        var from = System.Net.IPAddress.Parse("10.6.6.6");
        t.Check("more than 240 calls a minute from one address are refused", Enumerable.Range(0, 240).All(_ => flood.Call(from)) && !flood.Call(from));
    }

    public static async Task Upkeep(Report t)
    {
        await using var server = await TestServer.Start();
        var rose = await server.Join("Rose Petal");
        var lily = await server.Join("Lily Pond");
        await rose.Befriend(lily);
        await rose.Send(lily, "Mine");
        await rose.DeleteEverything();
        t.Check("deleting your data removes titles you set", await lily.Wearing() == null && (await lily.State()).Approved.Count == 0);
        t.Check("and your key stops working", (await rose.Play("Rose Petal")).Status == 401);

        rose = await server.Join("Rose Petal");
        t.Check("and frees your characters", rose.Id > 0);
        await rose.Ask(lily);
        server.Clock.Skip(TimeSpan.FromDays(6));
        server.Store.Expire();
        t.Check("a request waits at least 6 days", (await lily.State()).Requests.Count == 1);
        server.Clock.Skip(TimeSpan.FromDays(2));
        server.Store.Expire();
        t.Check("and is gone after 7", (await lily.State()).Requests.Count == 0 && (await rose.State()).Friends.Count == 0);

        await rose.Befriend(lily);
        await rose.Send(lily, "Long Lasting");
        for (var i = 0; i < 4; i++) { server.Clock.Skip(TimeSpan.FromDays(30)); await lily.State(); server.Store.Expire(); }
        t.Check("a character still played after 120 days is kept", (await lily.Play("Lily Pond")).Ok);
        t.Check("an install not seen for 90 days is removed", (await rose.Play("Rose Petal")).Status == 401);
        t.Check("a title outlives the person who set it", await lily.Wearing() == "Long Lasting");
        t.Check("and the wearer can still clear it", (await lily.Clear(lily.Id, (await lily.State()).Title!.Revision)).Value is { Cleared: true });

        server.Clock.Skip(TimeSpan.FromDays(91));
        var newcomer = await server.Join("Lily Pond");
        t.Check("a name unused for 90 days can be claimed again", newcomer.Id > 0 && newcomer.Id != lily.Id);

        var claims = server.Store.Claims("lily pond");
        server.Store.Release(claims.Single().Id);
        t.Check("the release command frees a name", (await (await server.Join("Fern Leaf")).Play("Lily Pond")).Ok);

        for (var i = 0; i < 10; i++) { server.Store.Backup(); server.Store.Backup(); server.Clock.Skip(TimeSpan.FromDays(1)); }
        var backups = Directory.GetFiles(Path.Combine(server.Folder, "backups"));
        t.Check("7 days of backups are kept, one a day", backups.Length == 7 && backups.All(b => b.EndsWith(".db")));
        var copy = Path.Combine(server.Folder, "restored");
        Directory.CreateDirectory(copy);
        File.Copy(backups.Max()!, Path.Combine(copy, "cozytitle.db"));
        using var restored = new Database(copy);
        t.Check("a backup can be opened and has the data", restored.Any("SELECT 1 FROM characters WHERE name='Fern Leaf'"));
    }

    public static async Task ManyAtOnce(Report t)
    {
        await using var server = await TestServer.Start();
        var lily = await server.Join("Lily Pond");
        string[] names = ["Aster", "Birch", "Cedar", "Daisy", "Elder", "Flora", "Ginger", "Hazel"];
        var friends = await Task.WhenAll(names.Select(n => server.Join($"{n} Garden")));
        foreach (var f in friends) await f.Befriend(lily);

        var id = Guid.NewGuid();
        var same = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => friends[0].Send(lily.Id, new TitleDesign("Same"), id)));
        t.Check("20 copies of one send at the same moment count once", same.All(s => s.Ok) && same.Select(s => s.Value!.Revision).Distinct().Count() == 1);

        var sends = await Task.WhenAll(friends.SelectMany(f => Enumerable.Range(0, 10).Select(async i => { await Task.Delay(i * 20); return (f.Name, Reply: await f.Send(lily, $"{f.Name} {i}")); })));
        var accepted = sends.Where(s => s.Reply.Ok).ToList();
        var final = (await lily.State()).Title!;
        t.Check($"with 8 people sending at once, the newest wins ({accepted.Count} accepted)", final.Revision == accepted.Max(a => a.Reply.Value!.Revision) && sends.All(s => s.Reply.Status is 200 or 429));
        t.Check("only one of them sees their title on", (await Task.WhenAll(friends.Select(f => f.State()))).Count(s => s.Friends.Single().Characters.Single().Title != null) == 1);

        var newcomers = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            var p = new Player(server, InstallKey.New(), $"10.7.7.{i}");
            await p.Register();
            return await p.Play("Popular Name");
        }));
        t.Check("when 10 installs claim one name together, exactly one gets it", newcomers.Count(n => n.Ok) == 1 && newcomers.Count(n => n.Status == 409) == 9);
    }
}
