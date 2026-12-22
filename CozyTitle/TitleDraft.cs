using System.Numerics;
using CozyTitle.Core;

namespace CozyTitle;

public enum GlowKind { None, Color, Gradient }

/// <summary>
/// What's in the editor right now. It remembers every choice, including ones that are switched off, so turning the text color
/// off and on again gives back the same color. <see cref="Finish"/> makes a title from only the parts that are on.
/// </summary>
public sealed class TitleDraft
{
    public string Text = "";
    public bool AboveName;
    public bool UseColor;
    public Vector3 Color = new(1f, 1f, 1f);
    public GlowKind Glow = GlowKind.None;
    public Vector3 GlowColor = new(0.55f, 0.35f, 0.95f);
    public int Gradient = Gradients.TwoColor;
    public Vector3 GradientStart = new(0.95f, 0.35f, 0.65f);
    public Vector3 GradientEnd = new(0.35f, 0.55f, 1f);
    public TitleAnimation Animation = TitleAnimation.Wave;

    public TitleDesign Finish()
    {
        var title = new TitleDesign(Text.Trim(), AboveName, UseColor ? ToRgb(Color) : null);
        return Glow switch
        {
            GlowKind.Color => title with { Glow = ToRgb(GlowColor) },
            GlowKind.Gradient => WithGradient(title, Gradient),
            _ => title,
        };
    }

    /// <summary>The title with this gradient, using the draft's two colors if it's the two-color one.</summary>
    public TitleDesign WithGradient(TitleDesign title, int gradient) => gradient == Gradients.TwoColor
        ? title with { Gradient = gradient, Animation = Animation, Glow = ToRgb(GradientStart), GradientEnd = ToRgb(GradientEnd) }
        : title with { Gradient = gradient, Animation = Animation, Glow = null, GradientEnd = null };

    // The color picker can hand back a value a hair outside 0 to 1.
    private static Rgb ToRgb(Vector3 v) => new(Math.Clamp(v.X, 0f, 1f), Math.Clamp(v.Y, 0f, 1f), Math.Clamp(v.Z, 0f, 1f));
}
