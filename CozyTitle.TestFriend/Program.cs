using CozyTitle.Client;
using CozyTitle.Core;
using CozyTitle.TestFriend;

// A pretend second player, for testing alone. It uses the same client code as the plugin; only the game is missing, so
// "wearing" a title means printing it. It only ever talks to the server on this PC.
Console.OutputEncoding = System.Text.Encoding.UTF8;
var world = 40;
using var friend = new PretendPlayer(args is [var address] ? address : "http://127.0.0.1:5210");
friend.Be(new PlayerId("Mochi Testfriend", world));
Console.WriteLine(PretendPlayer.Help);

while (Console.ReadLine() is { } line)
{
    if (line.Trim() is "quit" or "exit") break;
    try { friend.Do(line.Trim()); }
    catch (Exception ex) { Console.WriteLine($"  That didn't work: {ex.Message}"); }
}

namespace CozyTitle.TestFriend
{
    sealed class PretendPlayer(string server) : IDisposable
    {
        public const string Help = """

            Commands:
              ask [First Last world]   ask to set someone's title (without a name: whoever you last had to do with)
              approve, approve all     say yes to a request, for this character or all of them
              decline, block, unblock, revoke
              send <title>             set your friend's title, plain
              fancy <title>            the same, with a two-color gradient
              preset <0-15> <title>    the same, with one of the preset gradients
              takeoff                  take that title off again
              clear                    clear the title you're wearing
              offline, online          log out of the pretend game and back in
              off, on                  stop accepting titles, and accept them again
              be <First Last world>    become another player, for example one you can target in the game
              status, help, quit

            """;

        private TitleClient client = null!;
        private PlayerId me;
        private Timer? watch;
        private bool online;
        private PlayerId? lastMet;
        // What was printed last, to only print changes.
        private string? saidStatus, saidWearing, saidSend;
        private readonly HashSet<long> saidRequests = [];
        private readonly Dictionary<long, string> saidFriends = [];
        private readonly HashSet<long> saidApproved = [];

        /// <summary>Starts over as this player. Each has their own saved file, so each is a separate install to the server.</summary>
        public void Be(PlayerId who)
        {
            if (!PlayerNames.IsValid(who.Name) || who.World < 1) throw new ArgumentException("write it like: be First Last 40");
            Dispose();
            me = who;
            (saidStatus, saidWearing, saidSend, lastMet) = (null, null, null, null);
            saidRequests.Clear();
            saidFriends.Clear();
            saidApproved.Clear();
            var file = Path.Combine("data", "test-friend", $"{who.Name} {who.World}.json");
            client = new TitleClient(new SavedFile(file));
            client.UseServer(server);
            client.SetCharacter(me);
            online = true;
            Console.WriteLine($"  You're {me.Name}, world {me.World}.");
            watch = new Timer(_ => Watch(), null, 100, 200);
        }

        /// <summary>The part the plugin does every frame: "show" titles, and say what's new.</summary>
        private void Watch()
        {
            // The timer doesn't wait for the last round to finish, so skip a round if it's still going.
            if (!Monitor.TryEnter(saidRequests)) return;
            try
            {
                while (client.NextNotice() is { } notice) Print(notice.Text);
                var view = client.View;
                var status = view.Status == ConnectionStatus.NoCharacter ? "Offline." : view.StatusText ?? "Online.";
                Changed(ref saidStatus, status);

                if (online && view.Wanted is { } want) client.TitleShown(want.Revision);
                var wearing = view.Title is { } t ? $"You're wearing {Describe(t.Sent.Title)}, set by {t.Sent.FromName}{(view.Accepting ? "" : " (hidden: you're not accepting titles)")}." : "You're not wearing a title.";
                Changed(ref saidWearing, wearing);

                foreach (var r in view.Requests)
                {
                    lastMet = new PlayerId(r.Name, r.World);
                    if (saidRequests.Add(r.Id)) Print($"{r.Name} (world {r.World}) asks to set your title. Type approve, decline or block.");
                }
                // From the server's own list, so this only shows once an "approve" has really arrived there.
                var approved = view.State?.Approved ?? [];
                saidApproved.IntersectWith(approved.Select(p => p.Id));
                foreach (var p in approved)
                    if (saidApproved.Add(p.Id)) Print($"{p.Name} may set your title now, for {p.Character ?? "all your characters"}.");
                foreach (var f in view.State?.Friends ?? [])
                    if (saidFriends.GetValueOrDefault(f.PermissionId) != f.Status)
                    {
                        saidFriends[f.PermissionId] = f.Status;
                        Print(f.Status switch { PermissionStatus.Approved => $"You may set {f.Name}'s title.", PermissionStatus.Declined => $"{f.Name} declined.", _ => $"Waiting for {f.Name}'s answer." });
                    }
                if (Target(view) is { } to && view.SendText(to.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is { } sent) Changed(ref saidSend, $"Your title for {to.Name}: {sent}");
            }
            catch (Exception ex) { Print($"Error in the test friend: {ex}"); }
            finally { Monitor.Exit(saidRequests); }
        }

        private static void Print(string text) => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {text}");

        private static void Changed(ref string? said, string now)
        {
            if (said == now) return;
            said = now;
            Print(now);
        }

        private static string Describe(TitleDesign t)
        {
            var parts = new List<string> { t.AboveName ? "above the name" : "below the name" };
            if (t.Color != null) parts.Add("colored");
            if (t.Gradient is { } g) parts.Add($"{(g == Gradients.TwoColor ? "two-color" : Gradients.Presets[g].Name)} gradient, {t.Animation}");
            else if (t.Glow != null) parts.Add("glowing");
            return $"《{t.Text}》 ({string.Join(", ", parts)})";
        }

        private static FriendCharacter? Target(ClientView view) => view.State?.Friends.SelectMany(f => f.Characters).LastOrDefault();

        public void Do(string line)
        {
            var space = line.IndexOf(' ');
            var (command, rest) = space < 0 ? (line, "") : (line[..space], line[(space + 1)..].Trim());
            var view = client.View;
            switch (command.ToLowerInvariant())
            {
                case "": return;
                case "help": Console.WriteLine(Help); return;
                case "be": Be(Player(rest)); return;
                case "ask":
                    var who = rest != "" ? Player(rest) : lastMet ?? Known(view) ?? throw new ArgumentException("write it like: ask First Last 40");
                    client.Ask(who.Name, who.World);
                    return;
                case "approve": client.Answer(Request(view), Answers.Approve, all: rest == "all"); return;
                case "decline": client.Answer(Request(view), Answers.Decline); return;
                case "block": client.Answer(view.Requests.LastOrDefault() ?? Approved(view), Answers.Block); return;
                case "revoke": client.Revoke(Approved(view)); return;
                case "unblock": client.Unblock(view.State?.Blocked.LastOrDefault() ?? throw new InvalidOperationException("nobody is blocked.")); return;
                case "send": Send(view, new TitleDesign(rest)); return;
                case "fancy": Send(view, new TitleDesign(rest, true, new Rgb(1f, 0.95f, 0.8f), new Rgb(0.95f, 0.35f, 0.65f), new Rgb(0.35f, 0.55f, 1f), Gradients.TwoColor, TitleAnimation.Wave)); return;
                case "preset" when rest.Split(' ', 2) is [var number, var text] && int.TryParse(number, out var n):
                    Send(view, new TitleDesign(text, Gradient: n, Animation: TitleAnimation.Wave));
                    return;
                case "takeoff":
                    var on = Target(view) is { Title: { } title } c ? (c.Id, title.Revision) : throw new InvalidOperationException("they don't have a title from you.");
                    client.TakeBack(on.Id, on.Revision);
                    return;
                case "clear": if (!client.Clear()) Console.WriteLine("  You're not wearing one."); return;
                case "offline": online = false; client.SetCharacter(null); return;
                case "online": online = true; client.SetCharacter(me); return;
                case "off": client.SetAccepting(false); return;
                case "on": client.SetAccepting(true); return;
                case "status": Status(view); return;
                default: Console.WriteLine("  Unknown command. Type help for the list."); return;
            }
        }

        private void Send(ClientView view, TitleDesign title)
        {
            var to = Target(view) ?? throw new InvalidOperationException("nobody has approved you yet. Type ask first.");
            if (TitleRules.Problem(title) is { } problem) throw new ArgumentException(problem);
            saidSend = null;
            client.Send(to.Id, title);
        }

        private static IncomingPermission Request(ClientView view) => view.Requests.LastOrDefault() ?? throw new InvalidOperationException("nobody is asking.");
        private static IncomingPermission Approved(ClientView view) => view.State?.Approved.LastOrDefault() ?? throw new InvalidOperationException("nobody has your permission.");
        private static PlayerId? Known(ClientView view) => view.State?.Approved.LastOrDefault() is { } p ? new PlayerId(p.Name, p.World) : null;

        private static PlayerId Player(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, var last, var world] && int.TryParse(world, out var w)
            ? new PlayerId($"{first} {last}", w) : throw new ArgumentException("write the name and the world's number, like: First Last 40");

        private void Status(ClientView view)
        {
            Console.WriteLine($"  You're {me.Name}, world {me.World}. {saidStatus}");
            Console.WriteLine($"  {saidWearing}");
            foreach (var p in view.State?.Approved ?? []) Console.WriteLine($"  Can set your title: {p.Name}, for {p.Character ?? "all your characters"}");
            foreach (var b in view.State?.Blocked ?? []) Console.WriteLine($"  Blocked: {b.Name}");
            foreach (var f in view.State?.Friends ?? []) Console.WriteLine($"  You asked {f.Name}: {f.Status}{string.Concat(f.Characters.Select(c => $"; {c.Name} has {(c.Title == null ? "no title from you" : Describe(c.Title.Title))}"))}");
        }

        public void Dispose()
        {
            if (watch == null) return;
            using (var done = new ManualResetEvent(false)) if (watch.Dispose(done)) done.WaitOne(2000);
            watch = null;
            client.Dispose();
        }
    }
}
