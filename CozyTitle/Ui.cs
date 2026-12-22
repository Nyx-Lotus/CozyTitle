using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;

namespace CozyTitle;

/// <summary>
/// Drawing text. Names and titles come from other people, so everything goes through "unformatted" text: ImGui's normal text
/// functions give a % in the text a special meaning.
/// </summary>
internal static class Ui
{
    public static void Text(string text)
    {
        using var wrap = ImRaii.TextWrapPos(0f); // break lines at the window's edge
        ImGui.TextUnformatted(text);
    }

    public static void Note(string text) => Colored(text, ImGuiColors.DalamudGrey);
    public static void Warning(string text) => Colored(text, ImGuiColors.DalamudOrange);

    public static void Heading(string text)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(text);
        ImGui.Separator();
    }

    private static void Colored(string text, Vector4 color)
    {
        using var push = ImRaii.PushColor(ImGuiCol.Text, color);
        Text(text);
    }
}
