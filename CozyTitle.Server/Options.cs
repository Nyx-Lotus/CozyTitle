namespace CozyTitle.Server;

/// <summary>
/// Settings, from environment variables on the real server and set directly by the checks. There are no secrets here: the
/// server has no admin login, and players' keys are only kept hashed.
/// </summary>
public sealed class Options
{
    public string Listen { get; init; } = "http://127.0.0.1:5210";
    public string DataDir { get; init; } = "data";
    /// <summary>How long an "anything new?" question is held open before answering "no".</summary>
    public TimeSpan HoldFor { get; init; } = TimeSpan.FromSeconds(50);

    // Limits per install. A time of zero means no limit, which only the checks use.
    public TimeSpan TitleEvery { get; init; } = TimeSpan.FromSeconds(3);
    public int AsksPerHour { get; init; } = 10;
    // Limits per internet address. Several people can share one, so these leave room. Kept in memory only, never saved.
    public int NewInstallsPerHour { get; init; } = 5;
    public int CallsPerMinute { get; init; } = 240;

    public static Options FromEnvironment() => new()
    {
        Listen = Read("COZYTITLE_LISTEN") ?? "http://127.0.0.1:5210",
        DataDir = Read("COZYTITLE_DATA") ?? "data",
    };

    private static string? Read(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}
