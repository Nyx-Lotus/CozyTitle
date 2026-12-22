using System.Numerics;
using CozyTitle.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;

namespace CozyTitle;

/// <summary>
/// The title editor, with its preview on top. ImGui redraws the whole window every frame, so this code runs many times a
/// second and always shows the draft as it is right now.
/// </summary>
public sealed class TitleEditor(Configuration config, TitlePreview preview)
{
    private const string KofiLink = "https://ko-fi.com/Caraxi";

    private readonly TitleDraft draft = new();

    /// <summary>Draws everything and returns the title as it is now, finished or not.</summary>
    /// <param name="name">The name to show in the preview.</param>
    public TitleDesign Draw(string name)
    {
        var title = draft.Finish();
        preview.Draw(name, title, config.LightPreview);
        var light = config.LightPreview;
        if (ImGui.Checkbox("Light background", ref light)) { config.LightPreview = light; config.Save(); }
        ImGui.Spacing();

        DrawText(title);
        DrawColor();
        DrawGlow();
        return title;
    }

    private void DrawText(TitleDesign title)
    {
        ImGui.TextUnformatted("Title");
        var counter = $"{title.Text.Length}/{TitleRules.MaxLength}";
        ImGui.SetNextItemWidth(-ImGui.CalcTextSize("00/00").X - ImGui.GetStyle().ItemSpacing.X);
        // The box takes more than the limit on purpose: cutting off a pasted title silently would be confusing.
        ImGui.InputTextWithHint("##title", "Type a title", ref draft.Text, 200);
        ImGui.SameLine();
        ImGui.TextColored(title.Text.Length > TitleRules.MaxLength ? ImGuiColors.DalamudRed : ImGuiColors.DalamudGrey, counter);

        if (ImGui.RadioButton("Above the name", draft.AboveName)) draft.AboveName = true;
        ImGui.SameLine();
        if (ImGui.RadioButton("Below the name", !draft.AboveName)) draft.AboveName = false;
        ImGui.Spacing();
    }

    private void DrawColor()
    {
        ImGui.Checkbox("Text color", ref draft.UseColor);
        if (!draft.UseColor) return;
        ImGui.SameLine();
        ColorBox("##color", ref draft.Color);
    }

    private void DrawGlow()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Glow");
        GlowChoice("None", GlowKind.None);
        ImGui.SameLine();
        GlowChoice("One color", GlowKind.Color);
        ImGui.SameLine();
        using (ImRaii.Disabled(!config.OfferGradients)) GlowChoice("Gradient", GlowKind.Gradient);

        if (draft.Glow == GlowKind.Color) ColorBox("Glow color", ref draft.GlowColor);
        if (draft.Glow == GlowKind.Gradient) DrawGradient();
        ImGui.Spacing();
        DrawSupporterBox();
    }

    private void GlowChoice(string label, GlowKind kind)
    {
        if (ImGui.RadioButton(label, draft.Glow == kind)) draft.Glow = kind;
    }

    private void DrawGradient()
    {
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo("Colors", GradientName(draft.Gradient)))
        {
            if (combo)
            {
                for (var i = Gradients.TwoColor; i < Gradients.Presets.Count; i++)
                {
                    using var id = ImRaii.PushId(i);
                    if (ImGui.Selectable("##pick", i == draft.Gradient)) draft.Gradient = i;
                    ImGui.SameLine(0, 0);
                    DrawStrip(i);
                    ImGui.SameLine();
                    ImGui.TextUnformatted(GradientName(i));
                }
            }
        }

        if (draft.Gradient == Gradients.TwoColor)
        {
            ColorBox("First color", ref draft.GradientStart);
            ImGui.SameLine();
            ColorBox("Second color", ref draft.GradientEnd);
        }

        AnimationChoice("Wave", TitleAnimation.Wave);
        ImGui.SameLine();
        AnimationChoice("Pulse", TitleAnimation.Pulse);
        ImGui.SameLine();
        AnimationChoice("Static", TitleAnimation.Static);
    }

    private void AnimationChoice(string label, TitleAnimation animation)
    {
        if (ImGui.RadioButton(label, draft.Animation == animation)) draft.Animation = animation;
    }

    private static string GradientName(int gradient) => gradient == Gradients.TwoColor ? "Two colors" : Gradients.Presets[gradient].Name;

    /// <summary>A small bar showing one full loop of a gradient's colors.</summary>
    private void DrawStrip(int gradient)
    {
        const int slices = 24;
        var size = new Vector2(72f * ImGuiHelpers.GlobalScale, ImGui.GetTextLineHeight());
        var corner = ImGui.GetCursorScreenPos();
        var sample = draft.WithGradient(new TitleDesign("x"), gradient);
        var canvas = ImGui.GetWindowDrawList();
        for (var i = 0; i < slices; i++)
        {
            if (Gradients.Sample(sample, i / (float)slices) is not { } c) continue;
            canvas.AddRectFilled(corner + new Vector2(size.X * i / slices, 0), corner + new Vector2(size.X * (i + 1) / slices, size.Y),
                ImGui.ColorConvertFloat4ToU32(new Vector4(c.R, c.G, c.B, 1f)));
        }
        ImGui.Dummy(size);
    }

    private void DrawSupporterBox()
    {
        var offer = config.OfferGradients;
        if (ImGui.Checkbox("I support Honorific on Ko-fi", ref offer))
        {
            config.OfferGradients = offer;
            config.Save();
            if (!offer && draft.Glow == GlowKind.Gradient) draft.Glow = GlowKind.None;
        }
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey))
            ImGui.TextWrapped("Making gradients is a perk for Honorific's supporters. Tick this if you're one. Anyone can receive a gradient.");
        if (ImGui.SmallButton("Open Honorific's Ko-fi page")) Util.OpenLink(KofiLink);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(KofiLink);
    }

    private static void ColorBox(string label, ref Vector3 color) => ImGui.ColorEdit3(label, ref color, ImGuiColorEditFlags.NoInputs);
}
