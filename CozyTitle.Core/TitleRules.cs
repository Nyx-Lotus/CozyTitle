namespace CozyTitle.Core;

/// <summary>
/// What counts as a valid title. The editor uses this to explain what's wrong while you type, and the server will use the
/// same code to refuse bad titles, so the two always agree.
/// </summary>
public static class TitleRules
{
    /// <summary>Honorific's limit. It counts UTF-16 units, so most characters count as 1 and emoji as 2 or more.</summary>
    public const int MaxLength = 32;

    /// <summary>What's wrong with a title, in words for the person writing it, or null when it's fine.</summary>
    public static string? Problem(TitleDesign title)
    {
        if (string.IsNullOrWhiteSpace(title.Text)) return "Type a title first.";
        if (title.Text.Length > MaxLength) return $"The title is too long. The limit is {MaxLength} characters.";
        if (HasUnusableCharacters(title.Text)) return "The title has a character the game can't show.";
        if (!InRange(title.Color) || !InRange(title.Glow) || !InRange(title.GradientEnd)) return "One of the colors isn't valid.";
        if (title.Animation is { } a && !Enum.IsDefined(a)) return "That animation doesn't exist.";
        if (title.Gradient is not { } gradient) return null;
        if (gradient == Gradients.TwoColor)
            return title.Glow == null || title.GradientEnd == null ? "A two-color gradient needs both colors." : null;
        return gradient >= 0 && gradient < Gradients.Presets.Count ? null : "That gradient doesn't exist.";
    }

    private static bool HasUnusableCharacters(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            // Control characters include line breaks and the byte that starts the game's own formatting codes.
            if (char.IsControl(c) || c is '\u2028' or '\u2029') return true;
            // Emoji and rare characters are stored as a pair of halves. Half a pair on its own is broken text.
            if (!char.IsSurrogate(c)) continue;
            if (!char.IsHighSurrogate(c) || i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return true;
            i++;
        }
        return false;
    }

    private static bool InRange(Rgb? color) => color is not { } c || (InRange(c.R) && InRange(c.G) && InRange(c.B));
    // Written this way round so that "not a number" fails too: every comparison with it is false.
    private static bool InRange(float channel) => channel >= 0f && channel <= 1f;
}
