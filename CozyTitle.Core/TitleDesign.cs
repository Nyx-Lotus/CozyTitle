namespace CozyTitle.Core;

/// <summary>A color with each channel from 0 to 1, the way Honorific stores them.</summary>
public readonly record struct Rgb(float R, float G, float B)
{
    /// <summary>From a web-style number, e.g. 0xFF8C00.</summary>
    public static Rgb Hex(int hex) => new(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);

    /// <summary>The color <paramref name="t"/> of the way from this one to another (0 = this one, 1 = the other).</summary>
    public Rgb Toward(Rgb other, float t) => new(R + (other.R - R) * t, G + (other.G - G) * t, B + (other.B - B) * t);
}

/// <summary>How a gradient moves. The numbers are Honorific's, so don't reorder them.</summary>
public enum TitleAnimation
{
    /// <summary>The whole title is one color, which changes over time.</summary>
    Pulse = 0,
    /// <summary>The colors travel through the letters.</summary>
    Wave = 1,
    /// <summary>The colors are spread over the letters and stay put.</summary>
    Static = 2,
}

/// <summary>
/// One finished title: everything needed to show it. It can't change after it's made; the editor makes a new one instead.
/// </summary>
/// <param name="Text">The words, without the 《 》 the game puts around them.</param>
/// <param name="AboveName">True puts the title above the name, false below it.</param>
/// <param name="Color">Color of the letters, or null for the nameplate's own color.</param>
/// <param name="Glow">Color of the outline. With a two-color gradient, its first color.</param>
/// <param name="GradientEnd">The second color of a two-color gradient.</param>
/// <param name="Gradient">Null for no gradient, <see cref="Gradients.TwoColor"/>, or the number of a preset.</param>
/// <param name="Animation">How the gradient moves. Null when there's no gradient.</param>
public sealed record TitleDesign(
    string Text,
    bool AboveName = false,
    Rgb? Color = null,
    Rgb? Glow = null,
    Rgb? GradientEnd = null,
    int? Gradient = null,
    TitleAnimation? Animation = null);
