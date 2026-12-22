using System.Numerics;
using CozyTitle.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace CozyTitle;

/// <summary>
/// The CozyTitle window: the preview on top and the title editor under it. ImGui redraws the whole window every frame, so
/// this code runs many times a second and always shows the draft as it is right now.
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private const string KofiLink = "https://ko-fi.com/Caraxi";

    private readonly Plugin plugin;
    private readonly TitlePreview preview = new();
    private readonly TitleDraft draft = new();
    private string? tryProblem;

    public MainWindow(Plugin plugin) : base("CozyTitle###CozyTitleMain")
    {
        this.plugin = plugin;
        Size = new Vector2(460, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(400, 420), MaximumSize = new Vector2(900, 1200) };
    }

    public override void Draw()
    {
        DrawHonorificState();

        var title = draft.Finish();
        var problem = TitleRules.Problem(title);
        preview.Draw(PreviewName(), title, plugin.Config.LightPreview);
        var light = plugin.Config.LightPreview;
        if (ImGui.Checkbox("Light background", ref light)) { plugin.Config.LightPreview = light; plugin.Config.Save(); }
        ImGui.Spacing();

        DrawText(title);
        DrawColor();
        DrawGlow();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawTryOnMe(title, problem);
    }

    private void DrawHonorificState()
    {
        var message = plugin.Honorific.State switch
        {
            HonorificState.Missing => "Honorific isn't installed or turned on. CozyTitle needs it to show titles.",
            HonorificState.WrongVersion => "This version of Honorific doesn't work with CozyTitle. Check both for updates.",
            _ => null,
        };
        if (message == null) return;
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudOrange)) ImGui.TextWrapped(message);
        ImGui.Spacing();
    }

    private static string PreviewName() => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.CharacterName : "Character Name";

    // ───────────── the editor ─────────────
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
        using (ImRaii.Disabled(!plugin.Config.OfferGradients)) GlowChoice("Gradient", GlowKind.Gradient);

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
        var offer = plugin.Config.OfferGradients;
        if (ImGui.Checkbox("I support Honorific on Ko-fi", ref offer))
        {
            plugin.Config.OfferGradients = offer;
            plugin.Config.Save();
            if (!offer && draft.Glow == GlowKind.Gradient) draft.Glow = GlowKind.None;
        }
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey))
            ImGui.TextWrapped("Making gradients is a perk for Honorific's supporters. Tick this if you're one. Anyone can receive a gradient.");
        if (ImGui.SmallButton("Open Honorific's Ko-fi page")) Util.OpenLink(KofiLink);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(KofiLink);
    }

    private static void ColorBox(string label, ref Vector3 color) => ImGui.ColorEdit3(label, ref color, ImGuiColorEditFlags.NoInputs);

    // ───────────── development only: remove before release ─────────────
    /// <summary>Puts the draft on your own character through Honorific, to compare it with the preview.</summary>
    private void DrawTryOnMe(TitleDesign title, string? problem)
    {
        using (ImRaii.Disabled(problem != null || plugin.Honorific.State != HonorificState.Ready))
            if (ImGui.Button("Try on me")) tryProblem = plugin.Honorific.Apply(title);
        ImGui.SameLine();
        using (ImRaii.Disabled(plugin.Honorific.Applied == null))
            if (ImGui.Button("Take it off")) { plugin.Honorific.Clear(); tryProblem = null; }

        // An empty box isn't a mistake yet, so don't complain about it.
        var message = title.Text.Length == 0 ? null : problem ?? tryProblem;
        if (message != null) using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudOrange)) ImGui.TextWrapped(message);
    }

    public void Dispose() => preview.Dispose();
}
