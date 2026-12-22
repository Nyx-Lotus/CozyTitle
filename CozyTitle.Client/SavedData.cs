using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using CozyTitle.Core;

namespace CozyTitle.Client;

/// <summary>A character: name and home world together, since names repeat across worlds.</summary>
public readonly record struct PlayerId(string Name, int World)
{
    public bool Is(string name, int world) => World == world && string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Everything about the connection that has to survive closing the game. It never changes in place: a change makes a new one,
/// so the window can keep reading an old one safely while the network side works.
/// </summary>
public sealed record SavedData
{
    public const string DefaultServer = "https://title.cozyatelier.moe";

    public string ServerAddress { get; init; } = DefaultServer;
    /// <summary>The user deleted their data. Without this, the next login would sign them right back up.</summary>
    public bool Disconnected { get; init; }
    /// <summary>This install's secret. Works like a password, so it's never shown or logged.</summary>
    public string? Key { get; init; }
    public bool Registered { get; init; }
    /// <summary>The off switch: false hides the title and refuses new ones.</summary>
    public bool Accepting { get; init; } = true;
    public ImmutableList<CharacterMemory> Characters { get; init; } = [];
    /// <summary>What still has to be told to the server, oldest first.</summary>
    public ImmutableList<Errand> Errands { get; init; } = [];

    public CharacterMemory? Character(PlayerId who) => Characters.Find(c => who.Is(c.Name, c.World));

    public SavedData With(CharacterMemory memory) => this with
    {
        Characters = Characters.RemoveAll(c => new PlayerId(memory.Name, memory.World).Is(c.Name, c.World)).Add(memory),
    };

    // A record normally prints all its values. This one holds the key, so it doesn't.
    public override string ToString() => nameof(SavedData);
}

/// <summary>What we remember about one of your characters, so its title works without the server.</summary>
/// <param name="Id">The server's number for this character.</param>
/// <param name="Cleared">The last title taken off here. If the server still mentions it, it hasn't heard yet.</param>
public sealed record CharacterMemory(string Name, int World, long Id, WornTitle? Title = null, long? Cleared = null);

/// <summary>A title someone set, and whether it has been shown (which is when it's announced in chat).</summary>
public sealed record WornTitle(CurrentTitle Sent, bool Shown = false);

/// <summary>
/// One thing the server has to be told. Errands wait in line in the saved file until the server has answered, so a dropped
/// connection or a closed game only delays them. Each one is safe to repeat.
/// </summary>
/// <param name="At">When it was added, in seconds since 1970 (UTC).</param>
[JsonDerivedType(typeof(AskErrand), "ask")]
[JsonDerivedType(typeof(SendErrand), "send")]
[JsonDerivedType(typeof(ClearErrand), "clear")]
[JsonDerivedType(typeof(DeliveredErrand), "delivered")]
[JsonDerivedType(typeof(AnswerErrand), "answer")]
[JsonDerivedType(typeof(EndErrand), "end")]
[JsonDerivedType(typeof(UnblockErrand), "unblock")]
[JsonDerivedType(typeof(AcceptingErrand), "accepting")]
public abstract record Errand(long At)
{
    /// <summary>
    /// Asking and sending are dropped after a day of no connection: showing up much later would be a surprise. It also has to
    /// be less than the 2 days the server remembers a send, or a late retry could count twice. Clearing and blocking never expire.
    /// </summary>
    [JsonIgnore] public virtual bool Expires => false;
}

public sealed record AskErrand(long At, PlayerId From, string Name, int World) : Errand(At) { public override bool Expires => true; }
public sealed record SendErrand(long At, Guid SendId, long Character, TitleDesign Title) : Errand(At) { public override bool Expires => true; }
public sealed record ClearErrand(long At, long Character, long Revision) : Errand(At);
public sealed record DeliveredErrand(long At, long Character, long Revision) : Errand(At);
public sealed record AnswerErrand(long At, long Permission, string Answer, bool All) : Errand(At);
public sealed record EndErrand(long At, long Permission) : Errand(At);
public sealed record UnblockErrand(long At, long Block) : Errand(At);
public sealed record AcceptingErrand(long At, bool Accepting) : Errand(At);

/// <summary>Reads and writes the saved file.</summary>
public sealed class SavedFile(string path)
{
    /// <summary>What was saved, or a fresh start. A file that can't be read is set aside, not deleted: it may hold the key.</summary>
    public SavedData Load(Action<string> log)
    {
        if (!File.Exists(path)) return new SavedData();
        try
        {
            return JsonSerializer.Deserialize<SavedData>(File.ReadAllText(path), Wire.Json) ?? throw new JsonException("the file is empty");
        }
        catch (JsonException ex)
        {
            var aside = $"{path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Move(path, aside);
            log($"The saved connection file couldn't be read ({ex.Message}). It was moved to {aside}, and CozyTitle starts over.");
            return new SavedData();
        }
    }

    /// <summary>Writes a new file next to the old one and then swaps them, so a crash can't leave half a file.</summary>
    public void Save(SavedData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var unfinished = path + ".unfinished";
        using (var file = new FileStream(unfinished, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, data, Wire.Json);
            file.Flush(flushToDisk: true);
        }
        File.Move(unfinished, path, overwrite: true);
    }
}
