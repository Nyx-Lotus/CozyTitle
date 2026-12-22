using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CozyTitle.Core;

// Everything the plugin and the server say to each other. Both use these same types, so a change here changes both sides.
// The plugin asks and the server answers; the server never contacts anyone by itself. Times are seconds since 1970 (UTC).

// ───────────── what the plugin sends ─────────────

/// <summary>"I'm playing this character now." <paramref name="World"/> is the game's number for the home world.</summary>
public sealed record CharacterRequest(string Name, int World);

/// <summary>"May I set this player's title?" <paramref name="From"/> is the asking character's id.</summary>
public sealed record PermissionRequest(long From, string Name, int World);

/// <summary>The answer to a request, one of <see cref="Answers"/>.</summary>
public sealed record AnswerRequest(string Answer, bool AllCharacters = false);

/// <summary>A new title for a character. A retry uses the same <paramref name="SendId"/>, so it can't count twice.</summary>
public sealed record SendTitleRequest(Guid SendId, long Character, TitleDesign Title);

/// <summary>"My plugin has this title now."</summary>
public sealed record DeliveredRequest(long Revision);

public sealed record AcceptingRequest(bool Accepting);

public static class Answers
{
    public const string Approve = "approve", Decline = "decline", Block = "block";
}

// ───────────── what the server answers ─────────────

public sealed record CharacterResponse(long Id);
public sealed record AskResponse(string Status);
public sealed record SendTitleResponse(long Revision);
public sealed record ClearResponse(bool Cleared);

/// <summary>Something was refused. <paramref name="Error"/> is one of <see cref="Errors"/>; the message is for people.</summary>
public sealed record ErrorResponse(string Error, string Message);

public static class Errors
{
    public const string UnknownInstall = "unknown_install", NameTaken = "name_taken", NoCozyTitle = "no_cozytitle",
        NotAllowed = "not_allowed", NotAccepting = "not_accepting", TooFast = "too_fast", Invalid = "invalid", NotFound = "not_found";
}

/// <summary>Where a request stands, as the person who asked sees it.</summary>
public static class PermissionStatus
{
    public const string Pending = "pending", Approved = "approved", Declined = "declined";
}

/// <summary>
/// Everything one player's plugin needs to know, complete every time. A plugin that missed ten changes gets the same answer
/// as one that missed none. <paramref name="Version"/> changes whenever anything else in here does.
/// </summary>
/// <param name="Title">The title on the character being played, or null.</param>
/// <param name="Requests">People waiting for this player's answer.</param>
/// <param name="Approved">People who may set this player's titles.</param>
/// <param name="Friends">People this player asked, and where that stands.</param>
public sealed record StateResponse(string Version, bool Accepting, CurrentTitle? Title, IReadOnlyList<IncomingPermission> Requests,
    IReadOnlyList<IncomingPermission> Approved, IReadOnlyList<BlockedPlayer> Blocked, IReadOnlyList<Friend> Friends);

public sealed record CurrentTitle(long Revision, TitleDesign Title, string FromName, int FromWorld, long SetAt);
/// <summary>Someone who asked for, or has, permission. <paramref name="Character"/> is null when it covers all characters.</summary>
public sealed record IncomingPermission(long Id, string Name, int World, string? Character, long Since);
public sealed record BlockedPlayer(long Id, string Name, int World);
public sealed record Friend(long PermissionId, string Name, int World, string Status, IReadOnlyList<FriendCharacter> Characters);
/// <summary>A character this player may set titles for, with the title they set, if it's still on.</summary>
public sealed record FriendCharacter(long Id, string Name, int World, SentTitle? Title);
public sealed record SentTitle(long Revision, TitleDesign Title, bool Delivered);

// ───────────── shared rules ─────────────

public static partial class PlayerNames
{
    /// <summary>
    /// Whether this could be a real character name: two words of 2 to 15 letters, at most 20 letters together. The server
    /// checks this so nobody can put a message of their own where a name should be.
    /// </summary>
    public static bool IsValid(string? name) => name is { Length: <= 21 } && Shape().IsMatch(name);

    [GeneratedRegex(@"\A[A-Z][A-Za-z'\-]{1,14} [A-Z][A-Za-z'\-]{1,14}\z")]
    private static partial Regex Shape();
}

/// <summary>The secret each plugin install makes for itself on first use. It works like a password nobody has to type.</summary>
public static class InstallKey
{
    private const int Bytes = 32;

    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(Bytes));

    public static bool IsValid(string key) => key.Length == Bytes * 2 && key.All(char.IsAsciiHexDigitUpper);

    /// <summary>
    /// What the server keeps instead of the key. A hash can't be turned back, so a stolen database doesn't let anyone log in.
    /// Passwords need a deliberately slow hash because people pick guessable ones; 32 random bytes can't be guessed.
    /// </summary>
    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key)));
}

/// <summary>How messages are written as text. Strict about missing parts, so half a message is refused, not guessed at.</summary>
public static class Wire
{
    public static JsonSerializerOptions Json { get; } = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        options.RespectNullableAnnotations = true;
        options.RespectRequiredConstructorParameters = true;
        options.MaxDepth = 16; // the deepest real message has 8 levels
        return options;
    }
}
