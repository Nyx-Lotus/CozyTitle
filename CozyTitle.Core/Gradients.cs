namespace CozyTitle.Core;

/// <summary>
/// A preset: colors to pass through in order, spread evenly around a loop, so the last one blends back into the first.
/// Listing a color twice in a row holds it for a while.
/// </summary>
/// <param name="Steps">How many steps the loop has. A moving gradient takes one step every <see cref="Gradients.StepMs"/>.</param>
public sealed record GradientPreset(string Name, IReadOnlyList<Rgb> Stops, int Steps = Gradients.DefaultSteps);

/// <summary>A few letters of a title and the glow they get (null for no colored glow).</summary>
public readonly record struct TitlePiece(string Text, Rgb? Glow);

/// <summary>
/// Works out which glow each letter of a title has at a given moment. This is our own version for the preview: the title
/// people see in the game is drawn by Honorific.
///
/// A gradient is a loop of colors cut into steps. Every letter has a place on the loop. Wave moves all the letters along the
/// loop together, Pulse puts them all on the same step, and Static spreads them over the whole loop once.
/// </summary>
public static class Gradients
{
    /// <summary>Honorific's number for "blend my two colors" instead of a preset.</summary>
    public const int TwoColor = -1;
    public const int DefaultSteps = 64;
    /// <summary>How long a moving gradient stays on one step, in milliseconds. Matches Honorific's speed.</summary>
    public const int StepMs = 75;
    /// <summary>Titles longer than this are colored two letters at a time, like in Honorific.</summary>
    public const int PairsAbove = 25;

    /// <summary>In Honorific's order, because a preset is sent as its place in this list. The colors are our own approximations.</summary>
    public static IReadOnlyList<GradientPreset> Presets { get; } =
    [
        ThereAndBack("Pride Rainbow", 0xE40303, 0xFF8C00, 0xFFED00, 0x008026, 0x004DFF, 0x750787),
        ThereAndBack("Transgender", 0x5BCEFA, 0xF5A9B8, 0xFFFFFF, 0xF5A9B8, 0x5BCEFA),
        ThereAndBack("Lesbian", 0xD52D00, 0xEF7627, 0xFF9A56, 0xFFFFFF, 0xD162A4, 0xB55690, 0xA30262),
        Preset("Bisexual", 0xD60270, 0xD60270, 0x9B4F96, 0x0038A8, 0x0038A8, 0x9B4F96) with { Steps = 40 },
        Preset("Black & White", 0xFFFFFF, 0x000000),
        FadeToBlack("Black & Red", 0xFF0000),
        FadeToBlack("Black & Blue", 0x0000FF),
        FadeToBlack("Black & Yellow", 0xFFFF00),
        FadeToBlack("Black & Green", 0x00FF00),
        FadeToBlack("Black & Pink", 0xFF00FF),
        FadeToBlack("Black & Cyan", 0x00FFFF),
        Preset("Cherry Blossom", 0xFFD1F0, 0xF56CC8, 0xC23B7E, 0xF78FB0, 0xFFE0E4, 0xF07FD8),
        Preset("Golden", 0xFF9200, 0xFFC84A, 0xFFF0A0, 0xFFC84A),
        Preset("Pastel Rainbow", 0xFFBCBC, 0xFFEBBC, 0xE4FFBC, 0xBCFFD6, 0xBCE8FF, 0xCDBCFF, 0xFFBCF2),
        Preset("Dark Rainbow", 0x320000, 0x322600, 0x173200, 0x003215, 0x002232, 0x100032, 0x32002A),
        Preset("Non-binary", 0xFCF434, 0xFFFFFF, 0x9C59D1, 0x000000, 0x000000, 0x9C59D1, 0xFFFFFF),
    ];

    private static GradientPreset Preset(string name, params int[] stops) => new(name, stops.Select(Rgb.Hex).ToArray());

    /// <summary>
    /// Goes through the colors and then back again in one loop (red, orange, yellow, orange, back to red), like Honorific's
    /// flags do. That's twice the color changes in the same time as going through once.
    /// </summary>
    private static GradientPreset ThereAndBack(string name, params int[] stops) => Preset(name, [.. stops, .. stops[1..^1].Reverse()]);

    /// <summary>Fades a color to black and back, staying black for a fifth of the loop.</summary>
    private static GradientPreset FadeToBlack(string name, int color)
    {
        var bright = Rgb.Hex(color);
        var black = new Rgb(0, 0, 0);
        var half = bright.Toward(black, 0.5f);
        return new(name, [bright, half, black, black, half]);
    }

    /// <summary>The title cut into pieces that each have one glow, as it looks this many milliseconds into the animation.</summary>
    public static IReadOnlyList<TitlePiece> Pieces(TitleDesign title, long elapsedMs)
    {
        var text = title.Text;
        if (text.Length == 0) return [];
        if (Loop(title) is not { } loop) return [new TitlePiece(text, title.Glow)];

        var moved = elapsedMs / StepMs;
        if (title.Animation == TitleAnimation.Pulse) return [new TitlePiece(text, loop.At(moved))];

        var size = text.Length > PairsAbove ? 2 : 1;
        var pieces = new List<TitlePiece>(text.Length / size + 1);
        for (var i = 0; i < text.Length; i += size)
        {
            var step = title.Animation == TitleAnimation.Wave
                ? moved + i
                : (long)MathF.Round(i / (float)text.Length * loop.Steps);
            pieces.Add(new TitlePiece(text.Substring(i, Math.Min(size, text.Length - i)), loop.At(step)));
        }
        return pieces;
    }

    /// <summary>A gradient's color at a point around its loop, from 0 to 1. For drawing a sample strip.</summary>
    public static Rgb? Sample(TitleDesign title, float around) => Loop(title) is { } loop ? loop.At((long)(around * loop.Steps)) : null;

    private readonly record struct ColorLoop(int Steps, Func<int, Rgb> Color)
    {
        public Rgb At(long step) => Color((int)(step % Steps));
    }

    private static ColorLoop? Loop(TitleDesign title) => title.Gradient switch
    {
        null => null,
        TwoColor when title.Glow is { } first && title.GradientEnd is { } second =>
            new ColorLoop(DefaultSteps, step => first.Toward(second, SecondColorShare(step / (DefaultSteps - 1f)))),
        TwoColor => null,
        { } n when n >= 0 && n < Presets.Count => new ColorLoop(Presets[n].Steps, step => PresetColor(Presets[n], step)),
        _ => null,
    };

    private static Rgb PresetColor(GradientPreset preset, int step)
    {
        var place = step / (float)preset.Steps * preset.Stops.Count;
        var from = (int)place;
        return preset.Stops[from].Toward(preset.Stops[(from + 1) % preset.Stops.Count], place - from);
    }

    // Honorific's two-color loop: hold the first color, blend, hold the second in the middle, and blend back the same way.
    // It measures positions on a scale up to 65535.
    private const float HoldFirstUntil = 10000f / 65535f, SecondFrom = 23000f / 65535f;

    /// <summary>How much of the second color there is at a point along the loop: 0 is all first color, 1 is all second.</summary>
    private static float SecondColorShare(float along)
    {
        var fromNearestEnd = Math.Min(along, 1f - along);
        return Math.Clamp((fromNearestEnd - HoldFirstUntil) / (SecondFrom - HoldFirstUntil), 0f, 1f);
    }
}
