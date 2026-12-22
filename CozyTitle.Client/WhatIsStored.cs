namespace CozyTitle.Client;

/// <summary>
/// What the first-run screen says is stored. "What the server stores" in README.md has the same list, and a check compares
/// the two, so they can't drift apart.
/// </summary>
public static class WhatIsStored
{
    public static IReadOnlyList<string> Items { get; } =
    [
        "a random ID for your install, a hash of its secret key, whether you're accepting titles, and when it was last seen",
        "the names and home worlds of the characters you use with CozyTitle, and when each was last used",
        "who asked whom for permission, the answers, and who you've blocked",
        "the title each character has on, who set it, and whether it was delivered",
        "IDs of titles sent in the last 2 days, so a retry isn't counted twice",
    ];

    public const string Never = "It never receives your account or content ID or your list of plugins.";
}
