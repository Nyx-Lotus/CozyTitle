using CozyTitle.Core;

namespace CozyTitle.Checks;

/// <summary>The title rules and the gradient math.</summary>
static class TitleChecks
{
    public static void Run(Report report)
    {
        void Check(string what, bool ok) => report.Check(what, ok);
        bool Near(Rgb? a, Rgb? b) => a is { } x && b is { } y && Math.Abs(x.R - y.R) < 0.005f && Math.Abs(x.G - y.G) < 0.005f && Math.Abs(x.B - y.B) < 0.005f;
        bool Valid(TitleDesign t) => TitleRules.Problem(t) == null;

        var plain = new TitleDesign("Test Title");
        Rgb red = new(1, 0, 0), blue = new(0, 0, 1);

        // ───────────── what's allowed ─────────────
        Check("a plain title is valid", Valid(plain));
        Check("an empty title isn't", !Valid(plain with { Text = "" }));
        Check("only spaces isn't", !Valid(plain with { Text = "   " }));
        Check("32 characters is valid", Valid(plain with { Text = new string('a', 32) }));
        Check("33 characters isn't", !Valid(plain with { Text = new string('a', 33) }));
        Check("Japanese text is valid", Valid(plain with { Text = "光の戦士" }));
        Check("16 emoji (32 units) is valid", Valid(plain with { Text = string.Concat(Enumerable.Repeat("🌸", 16)) }));
        Check("17 emoji isn't", !Valid(plain with { Text = string.Concat(Enumerable.Repeat("🌸", 17)) }));
        Check("half an emoji isn't", !Valid(plain with { Text = "a\ud83c" }) && !Valid(plain with { Text = "\udf38a" }));
        Check("a line break isn't", !Valid(plain with { Text = "a\nb" }));
        Check("the game's formatting byte isn't", !Valid(plain with { Text = "a\u0002b" }));
        Check("colors at 0 and 1 are valid", Valid(plain with { Color = new Rgb(0, 1, 0.5f), Glow = red }));
        Check("a color above 1 isn't", !Valid(plain with { Color = new Rgb(1.01f, 0, 0) }));
        Check("a color below 0 isn't", !Valid(plain with { Glow = new Rgb(0, -0.01f, 0) }));
        Check("a color that isn't a number isn't", !Valid(plain with { GradientEnd = new Rgb(0, 0, float.NaN) }));
        Check("there are 16 presets", Gradients.Presets.Count == 16);
        Check("the first and last presets are valid", Valid(plain with { Gradient = 0 }) && Valid(plain with { Gradient = 15 }));
        Check("presets 16 and -2 aren't", !Valid(plain with { Gradient = 16 }) && !Valid(plain with { Gradient = -2 }));
        Check("a two-color gradient needs both colors", !Valid(plain with { Gradient = -1, Glow = red }) && !Valid(plain with { Gradient = -1, GradientEnd = red }));
        Check("a two-color gradient with both is valid", Valid(plain with { Gradient = -1, Glow = red, GradientEnd = blue }));
        Check("animation 3 doesn't exist", !Valid(plain with { Gradient = 0, Animation = (TitleAnimation)3 }));

        // ───────────── gradients ─────────────
        TitleDesign Two(string text, TitleAnimation a) => new(text, Glow: red, GradientEnd: blue, Gradient: Gradients.TwoColor, Animation: a);
        var loopMs = 64 * Gradients.StepMs;
        string Joined(IEnumerable<TitlePiece> pieces) => string.Concat(pieces.Select(p => p.Text));

        var solid = Gradients.Pieces(plain with { Glow = red }, 1234);
        Check("a plain glow is one piece in that color", solid.Count == 1 && solid[0].Glow == red);
        Check("no glow is one piece without a color", Gradients.Pieces(plain, 0) is [{ Glow: null }]);
        Check("two colors start on the first", Near(Gradients.Sample(Two("x", TitleAnimation.Wave), 0f), red));
        Check("two colors reach the second halfway", Near(Gradients.Sample(Two("x", TitleAnimation.Wave), 0.5f), blue));
        Check("two colors end on the first", Near(Gradients.Sample(Two("x", TitleAnimation.Wave), 0.999f), red));

        var pulse0 = Gradients.Pieces(Two("abcdef", TitleAnimation.Pulse), 0);
        var pulseHalf = Gradients.Pieces(Two("abcdef", TitleAnimation.Pulse), loopMs / 2);
        Check("Pulse is one color for the whole title", pulse0.Count == 1 && pulseHalf.Count == 1);
        Check("Pulse changes over time", Near(pulse0[0].Glow, red) && Near(pulseHalf[0].Glow, blue));

        var wave = Two("abcdefghijklmnopqrst", TitleAnimation.Wave);
        var wave0 = Gradients.Pieces(wave, 0);
        var wave1 = Gradients.Pieces(wave, Gradients.StepMs);
        Check("Wave colors letter by letter", wave0.Count == 20);
        Check("Wave moves one letter per step", Enumerable.Range(0, 19).All(i => wave1[i].Glow == wave0[i + 1].Glow));
        Check("Wave repeats after a full loop", Gradients.Pieces(wave, loopMs).SequenceEqual(wave0));

        var still = Two("abcdefghijklmnopqrst", TitleAnimation.Static);
        Check("Static doesn't move", Gradients.Pieces(still, 0).SequenceEqual(Gradients.Pieces(still, 98765)));
        Check("Static covers the loop once", Near(Gradients.Pieces(still, 0)[0].Glow, red) && Near(Gradients.Pieces(still, 0)[10].Glow, blue));

        Check("25 letters are colored one by one", Gradients.Pieces(Two(new string('a', 25), TitleAnimation.Wave), 0).Count == 25);
        Check("26 letters are colored in pairs", Gradients.Pieces(Two(new string('a', 26), TitleAnimation.Wave), 0).Count == 13);
        Check("an odd length keeps its last letter", Joined(Gradients.Pieces(Two(new string('a', 27), TitleAnimation.Static), 0)).Length == 27);
        Check("every preset and animation gives back the whole text", Enumerable.Range(-1, 17).All(g => Enum.GetValues<TitleAnimation>().All(a =>
            new[] { 0L, 74, 75, 4799, 4800, 86_400_000 }.All(ms => Joined(Gradients.Pieces(Two("The Cozy One", a) with { Gradient = g }, ms)) == "The Cozy One"))));
        Rgb? PresetAt(int preset, float around) => Gradients.Sample(plain with { Gradient = preset }, around);
        Check("flag presets go there and back", new[] { 0, 1, 2, 15 }.All(g => Enumerable.Range(1, 31).All(i => Near(PresetAt(g, i / 64f), PresetAt(g, 1 - i / 64f)))));
        Check("color-and-black presets are bright once and black in the middle", Enumerable.Range(4, 7).All(g =>
            PresetAt(g, 0) is { } c && Math.Max(c.R, Math.Max(c.G, c.B)) == 1f && Near(PresetAt(g, 0.5f), new Rgb(0, 0, 0))));
        Check("every preset color is a real color", Enumerable.Range(0, 16).All(g => Enumerable.Range(0, 64).All(i =>
            Valid(plain with { Color = Gradients.Sample(plain with { Gradient = g }, i / 64f) }))));
    }
}
