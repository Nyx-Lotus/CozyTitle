using CozyTitle.Server;

// With no arguments this runs the server. With one, it's a command for whoever runs it, and works while the server is on.
var options = Options.FromEnvironment();
if (args.Length > 0) return Commands.Run(args, options);

var app = Server.Build(options);
app.Logger.LogInformation("CozyTitle server listening on {Listen}, data in {Data}", options.Listen, Path.GetFullPath(options.DataDir));
app.Run();
return 0;

static class Commands
{
    public static int Run(string[] args, Options options)
    {
        using var db = new Database(options.DataDir);
        using var limits = new Limits(options);
        var store = new Store(db, new Waiting(), limits, TimeProvider.System, options.DataDir);
        switch (args)
        {
            case ["status"]:
                var (installs, characters, titles) = store.Counts();
                Console.WriteLine($"{installs} installs, {characters} characters, {titles} titles on");
                return 0;
            case ["backup"]:
                Console.WriteLine($"Backed up to {store.Backup()}");
                return 0;
            case ["release", var name]:
                return Release(store, name, null);
            case ["release", var name, var world] when int.TryParse(world, out var number):
                return Release(store, name, number);
            default:
                Console.WriteLine("""
                    cozytitle-server                                  run the server
                    cozytitle-server status                           how much is stored
                    cozytitle-server backup                           back up now
                    cozytitle-server release "First Last" [world id]  free a character for someone who lost their settings
                    """);
                return args is ["help" or "--help"] ? 0 : 1;
        }
    }

    private static int Release(Store store, string name, int? world)
    {
        var claims = store.Claims(name).Where(c => world == null || c.World == world).ToList();
        if (claims.Count == 0) { Console.WriteLine($"Nobody has {name} registered."); return 1; }
        if (claims.Count > 1)
        {
            Console.WriteLine("More than one world has that name. Run it again with the world's id at the end:");
            foreach (var c in claims) Console.WriteLine($"  {c.Name}, world {c.World}, last used {DateTimeOffset.FromUnixTimeSeconds(c.LastUsed):yyyy-MM-dd}");
            return 1;
        }
        store.Release(claims[0].Id);
        Console.WriteLine($"Released {claims[0].Name} (world {claims[0].World}). The next install to log in on it gets it.");
        return 0;
    }
}
