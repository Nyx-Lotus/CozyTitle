using CozyTitle.Client;
using CozyTitle.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace CozyTitle;

/// <summary>The people waiting for your answer, with the buttons to answer them. The popup and the main window both use this.</summary>
public sealed class RequestList(TitleClient client)
{
    private readonly HashSet<long> forAll = [];

    public void Draw(ClientView view)
    {
        foreach (var request in view.Requests.ToList())
        {
            using var id = ImRaii.PushId($"request{request.Id}");
            Ui.Text($"{request.Name} ({Plugin.WorldName(request.World)}) wants to set titles for {request.Character ?? "your characters"}.");
            Ui.Note("If you approve, they can change your title whenever they like. You can clear it or take this back at any time.");

            var all = forAll.Contains(request.Id);
            if (ImGui.Checkbox("Allow on all my characters", ref all)) { if (all) forAll.Add(request.Id); else forAll.Remove(request.Id); }
            Ui.Note("This shows them which characters are yours.");

            if (ImGui.Button("Approve")) client.Answer(request, Answers.Approve, all);
            ImGui.SameLine();
            if (ImGui.Button("Decline")) client.Answer(request, Answers.Decline);
            ImGui.SameLine();
            if (ImGui.Button("Block")) client.Answer(request, Answers.Block);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("They can't ask you again, and they aren't told.\nYou can unblock them under People.");
            ImGui.Separator();
        }
    }
}

/// <summary>The small window that opens by itself when someone asks. <see cref="RequestPrompts"/> decides when.</summary>
public sealed class RequestWindow : Window
{
    private readonly TitleClient client;
    private readonly RequestList requests;

    // Without the first option, a request arriving while you type in chat would take over the keyboard.
    public RequestWindow(TitleClient client, RequestList requests)
        : base("Someone wants to set your title###CozyTitleRequests", ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        (this.client, this.requests) = (client, requests);
        RespectCloseHotkey = false;
    }

    public override void Draw()
    {
        ImGui.Dummy(new(380f * ImGuiHelpers.GlobalScale, 0)); // sets the width that text wraps to
        requests.Draw(client.View);
        if (!client.View.Requests.Any()) IsOpen = false;
    }
}
