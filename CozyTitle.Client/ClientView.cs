using System.Collections.Immutable;
using CozyTitle.Core;

namespace CozyTitle.Client;

public enum ConnectionStatus
{
    /// <summary>The user deleted their data and hasn't connected again.</summary>
    Off,
    /// <summary>Nobody is logged in to the game.</summary>
    NoCharacter,
    Connecting,
    Online,
    /// <summary>The connection dropped and is being tried again. Normal on a phone connection.</summary>
    Reconnecting,
    /// <summary>Another install uses this character's name.</summary>
    NameTaken,
    /// <summary>The server has no record of this install (anymore).</summary>
    Forgotten,
    /// <summary>Something that trying again by itself won't fix.</summary>
    Stopped,
    Deleting,
}

/// <summary>How the last title sent to a character went.</summary>
/// <param name="Seen">The server has listed it as that character's title since.</param>
public sealed record SendResult(long At, long? Revision, string? Problem, bool Seen = false);

/// <summary>
/// One complete picture of the connection for the window to draw. The network side makes a new one whenever something changes
/// and never edits an old one, so the window can't catch it halfway through a change.
/// </summary>
public sealed record ClientView(ConnectionStatus Status, string? Trouble, PlayerId? Playing, bool Accepting, string ServerAddress,
    WornTitle? Title, StateResponse? State, ImmutableList<Errand> Errands, ImmutableDictionary<long, SendResult> Sends)
{
    private static readonly TimeSpan DeliveryTakes = TimeSpan.FromSeconds(8);

    public bool Disconnected => Status == ConnectionStatus.Off;

    /// <summary>The title that should be on now, if any.</summary>
    public WantedTitle? Wanted => Accepting && Title is { } t ? new WantedTitle(t.Sent.Revision, t.Sent.Title) : null;

    /// <summary>People still waiting for an answer. Ones just answered are left out, even if the server hasn't heard yet.</summary>
    public IEnumerable<IncomingPermission> Requests => (State?.Requests ?? []).Where(r => !IsWaiting(r.Id));

    /// <summary>A change to this permission hasn't reached the server yet.</summary>
    public bool IsWaiting(long permission) => Errands.Exists(e => e is AnswerErrand a && a.Permission == permission || e is EndErrand d && d.Permission == permission);
    public bool IsUnblocking(long block) => Errands.Exists(e => e is UnblockErrand u && u.Block == block);
    public bool IsClearing(long revision) => Errands.Exists(e => e is ClearErrand c && c.Revision == revision);

    /// <summary>The connection in words, or null when all is well.</summary>
    public string? StatusText => Status switch
    {
        ConnectionStatus.NoCharacter => "Log in to a character to connect.",
        ConnectionStatus.Connecting => "Connecting...",
        ConnectionStatus.Reconnecting => "No connection to the server right now. CozyTitle keeps trying by itself, and your title stays on.",
        ConnectionStatus.NameTaken => "Another CozyTitle install already uses this character. This happens if you set CozyTitle up on another PC or lost its settings. "
            + "Whoever runs the server can release the name, or it frees up after 90 days unused.",
        ConnectionStatus.Forgotten => "The server no longer knows this install. That happens after 90 days unused. "
            + "\"Start again\" sets it up as new: your title comes off, and friends have to ask you again.",
        ConnectionStatus.Stopped => Trouble,
        ConnectionStatus.Deleting => "Deleting your data...",
        _ => null,
    };

    /// <summary>What to say about the title you sent to this character, or null when there's nothing to say.</summary>
    /// <param name="now">Seconds since 1970 (UTC).</param>
    public string? SendText(long character, long now)
    {
        if (Errands.Exists(e => e is SendErrand s && s.Character == character))
            return Status == ConnectionStatus.Online ? "Sending..." : "No connection right now. It will be sent by itself when you're back.";
        var last = Sends.GetValueOrDefault(character);
        if (last?.Problem != null) return last.Problem;
        var on = SentTo(character);
        if (last?.Revision is { } sent && on?.Revision != sent)
            return last.Seen ? "It's not on anymore. They cleared it, or someone else set a new one." : "Sent.";
        if (on == null) return null;
        if (on.Delivered) return "Delivered";
        return last != null && now - last.At < DeliveryTakes.TotalSeconds ? "Sent. Waiting for their game..." : "Will appear when they log in";
    }

    /// <summary>The title you set that this character still has.</summary>
    public SentTitle? SentTo(long character) => State?.Friends.SelectMany(f => f.Characters).FirstOrDefault(c => c.Id == character)?.Title;
}
