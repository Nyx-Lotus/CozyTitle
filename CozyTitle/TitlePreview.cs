using System.Numerics;
using CozyTitle.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ImGuiSeStringRenderer;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Lumina.Text;

namespace CozyTitle;

/// <summary>
/// Draws a name with a title above or below it, inside our window only. The game stores colored text as a "SeString": plain
/// text with small codes in it, like "outline color red from here" and "back to the color before". We write those codes, and
/// Dalamud's own renderer draws them.
/// </summary>
public sealed class TitlePreview : IDisposable
{
    private static readonly Vector4 Dark = new(0.07f, 0.08f, 0.11f, 1f);
    private static readonly Vector4 Light = new(0.80f, 0.83f, 0.86f, 1f);
    // Stand-ins for the game's nameplate colors, used wherever the title doesn't set its own.
    private const uint PlateText = 0xFFFFFFFF, PlateOutline = 0xFF3A2A1A; // ImGui stores colors as alpha, blue, green, red

    private readonly IFontHandle font = Plugin.PluginInterface.UiBuilder.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, 26f));
    private readonly SeStringBuilder text = new();

    public void Draw(string name, TitleDesign title, bool light)
    {
        using var background = ImRaii.PushColor(ImGuiCol.ChildBg, light ? Light : Dark);
        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 8f * ImGuiHelpers.GlobalScale);
        using var panel = ImRaii.Child("##preview", new Vector2(0, 110f * ImGuiHelpers.GlobalScale), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!panel) return;
        using var pushed = font.Push();

        var line = ImGui.GetFontSize() * 1.15f;
        var top = (ImGui.GetWindowHeight() - line * 2) / 2;
        var titleTop = title.AboveName ? top : top + line;
        var nameTop = title.AboveName ? top + line : top;

        text.Clear();
        text.Append(name);
        DrawCentered(name, nameTop);
        if (title.Text.Length == 0) return;
        Write(title);
        DrawCentered($"《{title.Text}》", titleTop);
    }

    /// <summary>
    /// The title as game text. The 《 》 take the text color but never the glow, and a gradient takes the place of the glow,
    /// both like Honorific.
    /// </summary>
    private void Write(TitleDesign title)
    {
        text.Clear();
        if (title.Color is { } color) text.PushColorRgba(new Vector4(color.R, color.G, color.B, 1f));
        text.Append("《");
        foreach (var piece in Gradients.Pieces(title, Environment.TickCount64))
        {
            if (piece.Glow is { } glow) text.PushEdgeColorRgba(new Vector4(glow.R, glow.G, glow.B, 1f));
            text.Append(piece.Text);
            if (piece.Glow != null) text.PopEdgeColor();
        }
        text.Append("》");
        if (title.Color != null) text.PopColor();
    }

    /// <summary>Draws what's in <see cref="text"/> in the middle of the panel, smaller if it wouldn't fit.</summary>
    private void DrawCentered(string plain, float top)
    {
        var room = ImGui.GetWindowWidth() - 24f * ImGuiHelpers.GlobalScale;
        var width = ImGui.CalcTextSize(plain).X;
        var shrink = width > room ? room / width : 1f;
        ImGui.SetCursorPos(new Vector2((ImGui.GetWindowWidth() - width * shrink) / 2, top));
        ImGuiHelpers.SeStringWrapped(text.GetViewAsSpan(), new SeStringDrawParams
        {
            FontSize = ImGui.GetFontSize() * shrink,
            WrapWidth = float.MaxValue, // never break the line
            Color = PlateText,
            Edge = true,
            EdgeColor = PlateOutline,
        });
    }

    public void Dispose() => font.Dispose();
}
