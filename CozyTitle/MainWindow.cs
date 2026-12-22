using System.Numerics;
using CozyTitle.Client;
using CozyTitle.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace CozyTitle;

/// <summary>
/// The CozyTitle window: the first-run screen until CozyTitle is turned on, and after that four tabs. Every frame it takes the
/// newest <see cref="ClientView"/> and draws that. Buttons only tell the client what was pressed; the result shows up in a
/// later view.
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private const string LocalServer = "http://127.0.0.1:5210";

    private readonly Plugin plugin;
    private readonly TitleClient client;
    private readonly RequestList requests;
    private readonly TitlePreview preview = new();
    private readonly TitleEditor editor;
    private long sendTo;
    private bool showSettings, askingToDelete;
    private Task<string?>? deletion;
    private string? newServer;

    public MainWindow(Plugin plugin, RequestList requests) : base("CozyTitle###CozyTitleMain")
    {
        (this.plugin, this.requests) = (plugin, requests);
        client = plugin.Client;
        editor = new TitleEditor(plugin.Config, preview);
        Size = new Vector2(480, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 420), MaximumSize = new Vector2(900, 1400) };
    }

    public void OpenSettings()
    {
        IsOpen = true;
        showSettings = true;
    }

    public override void Draw()
    {
        var view = client.View;
        DrawHonorificState();
        if (!view.TurnedOn) { DrawFirstRun(view); return; }
        DrawConnection(view);

        using var tabs = ImRaii.TabBar("##tabs");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem("My title")) if (tab) DrawMyTitle(view);
        using (var tab = ImRaii.TabItem("Set a title")) if (tab) DrawSend(view);
        using (var tab = ImRaii.TabItem("People")) if (tab) DrawPeople(view);
        using (var tab = ImRaii.TabItem("Settings", showSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None)) if (tab) DrawSettings(view);
        showSettings = false;
    }

    // ───────────── above the tabs ─────────────

    private void DrawHonorificState()
    {
        var message = plugin.Honorific.State switch
        {
            HonorificState.Missing => "Honorific isn't installed or turned on. CozyTitle needs it to show titles.",
            HonorificState.WrongVersion => "This version of Honorific doesn't work with CozyTitle. Check both for updates.",
            _ => null,
        };
        if (message == null) return;
        Ui.Warning(message);
        ImGui.Spacing();
    }

    private void DrawConnection(ClientView view)
    {
        if (view.StatusText is { } text)
        {
            if (view.Status is ConnectionStatus.NameTaken or ConnectionStatus.Forgotten or ConnectionStatus.Stopped) Ui.Warning(text);
            else Ui.Note(text);
            if (view.Status is ConnectionStatus.NameTaken or ConnectionStatus.Stopped or ConnectionStatus.Reconnecting && ImGui.SmallButton("Try again now")) client.TryAgain();
            if (view.Status == ConnectionStatus.Forgotten && ImGui.SmallButton("Start again")) client.StartAgain();
            ImGui.Spacing();
        }
        // The same message is in chat, so it doesn't have to stay here long.
        if (plugin.Loop.LastNotice is { } last && Environment.TickCount64 - last.At < 15_000)
        {
            if (last.Notice.IsProblem) Ui.Warning(last.Notice.Text); else Ui.Text(last.Notice.Text);
            ImGui.Spacing();
        }
    }

    private void DrawFirstRun(ClientView view)
    {
        Ui.Text("CozyTitle lets people you approve set your Honorific title, and lets you set theirs once they approve you.");
        ImGui.Spacing();
        Ui.Text("Two plugins can't reach each other directly, so a small server passes titles along. Nothing has been sent to it yet. If you turn CozyTitle on, it stores:");
        foreach (var item in WhatIsStored.Items)
        {
            ImGui.Bullet();
            ImGui.SameLine();
            Ui.Text(item);
        }
        ImGui.Spacing();
        Ui.Text(WhatIsStored.Never + " Internet addresses are only used to stop floods: they stay in memory and aren't saved.");
        ImGui.Spacing();
        Ui.Text("\"Delete my data\" in Settings removes all of it. Backups are kept for 7 days, so deleted data can stay in one for up to a week.");
        ImGui.Spacing();
        if (ImGui.Button("Turn on", new Vector2(-1, 40f * ImGuiHelpers.GlobalScale))) client.TurnOn();
        DrawDevelopment(view);
    }

    // ───────────── My title ─────────────

    private void DrawMyTitle(ClientView view)
    {
        ImGui.Spacing();
        requests.Draw(view);

        if (view.Title is { } worn)
        {
            preview.Draw(MyName(), worn.Sent.Title, plugin.Config.LightPreview);
            Ui.Text($"Set by {worn.Sent.FromName} ({Plugin.WorldName(worn.Sent.FromWorld)}) on {DateTimeOffset.FromUnixTimeSeconds(worn.Sent.SetAt).LocalDateTime:g}.");
            if (!view.Accepting) Ui.Note("It's hidden while CozyTitle isn't accepting titles.");
            ImGui.Spacing();
            if (ImGui.Button("Clear title", new Vector2(-1, 48f * ImGuiHelpers.GlobalScale))) plugin.ClearTitle();
            Ui.Note("This brings back your own Honorific title. The person who set it can still set a new one, unless you revoke or block them under People.");
        }
        else Ui.Text("Nobody has set a title for you right now.");

        if (plugin.Loop.GaveUp)
        {
            ImGui.Spacing();
            Ui.Warning("Something else, maybe another plugin, keeps replacing this title, so CozyTitle stopped putting it back.");
            if (ImGui.SmallButton("Put it back")) plugin.Loop.TryAgain();
        }
        ImGui.Spacing();
        DrawAccepting(view);
    }

    private void DrawAccepting(ClientView view)
    {
        var accepting = view.Accepting;
        if (ImGui.Checkbox("Accept titles", ref accepting)) client.SetAccepting(accepting);
        Ui.Note("When this is off, the title someone set for you is hidden and new ones are refused.");
    }

    private static string MyName() => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.CharacterName : "Character Name";

    // ───────────── Set a title ─────────────

    private void DrawSend(ClientView view)
    {
        ImGui.Spacing();
        DrawAskTarget();
        ImGui.Spacing();

        var people = (view.State?.Friends ?? []).SelectMany(f => f.Characters).DistinctBy(c => c.Id).ToList();
        var to = people.Find(c => c.Id == sendTo) ?? people.FirstOrDefault();
        if (to == null) Ui.Note("Once someone approves you, you can pick them here.");
        else
        {
            sendTo = to.Id;
            ImGui.SetNextItemWidth(-1);
            using var combo = ImRaii.Combo("##person", Label(to));
            if (combo)
                foreach (var person in people)
                    if (ImGui.Selectable($"{Label(person)}##{person.Id}", person.Id == to.Id)) sendTo = person.Id;
        }

        var title = editor.Draw(to?.Name ?? "Character Name");
        var problem = TitleRules.Problem(title);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        using (ImRaii.Disabled(to == null || problem != null))
            if (ImGui.Button("Send", new Vector2(-1, 36f * ImGuiHelpers.GlobalScale)) && to != null) client.Send(to.Id, title);
        // An empty box isn't a mistake yet, so don't complain about it.
        if (title.Text.Length > 0 && problem != null) Ui.Warning(problem);

        if (to != null)
        {
            var on = view.SentTo(to.Id);
            var clearing = on != null && view.IsClearing(on.Revision);
            if (on != null) Ui.Text($"{to.Name} has your title 《{on.Title.Text}》.");
            if (clearing) Ui.Note("Taking it off...");
            else if (view.SendText(to.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is { } status) Ui.Note(status);
            if (on != null && !clearing && ImGui.SmallButton("Take my title off")) client.TakeBack(to.Id, on.Revision);
        }
        DrawTryOnMe(title, problem);
    }

    private static string Label(FriendCharacter c) => $"{c.Name} ({Plugin.WorldName(c.World)})";

    private void DrawAskTarget()
    {
        var target = AskMenu.Target;
        using (ImRaii.Disabled(target == null))
            if (ImGui.Button(target is { } t ? $"Ask to set {t.Name}'s title" : "Ask to set title") && target is { } who) client.Ask(who.Name, who.World);
        Ui.Note(target == null ? "Target a player first, or right-click them and choose \"Ask to set title\"." : "They approve you once. After that you can change their title whenever you like.");
    }

    // ───────────── People ─────────────

    private void DrawPeople(ClientView view)
    {
        if (view.State is not { } state)
        {
            ImGui.Spacing();
            Ui.Note("This list shows up once CozyTitle is connected.");
            return;
        }

        if (view.Requests.Any())
        {
            Ui.Heading("Waiting for your answer");
            requests.Draw(view);
        }

        Ui.Heading("Can set your title");
        if (state.Approved.Count == 0) Ui.Note("Nobody.");
        foreach (var p in state.Approved)
        {
            using var id = ImRaii.PushId($"approved{p.Id}");
            Ui.Text($"{p.Name} ({Plugin.WorldName(p.World)}), for {p.Character ?? "all your characters"}");
            if (view.IsWaiting(p.Id)) { Ui.Note("Waiting to tell the server."); continue; }
            if (ImGui.SmallButton("Revoke")) client.Revoke(p);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Takes the permission back and their title off. They can ask again.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Block")) client.Answer(p, Answers.Block);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Also stops them from asking again. They aren't told.");
        }

        Ui.Heading("Blocked");
        if (state.Blocked.Count == 0) Ui.Note("Nobody.");
        foreach (var b in state.Blocked)
        {
            using var id = ImRaii.PushId($"blocked{b.Id}");
            Ui.Text($"{b.Name} ({Plugin.WorldName(b.World)})");
            if (view.IsUnblocking(b.Id)) Ui.Note("Waiting to tell the server.");
            else if (ImGui.SmallButton("Unblock")) client.Unblock(b);
        }

        Ui.Heading("People you asked");
        if (state.Friends.Count == 0) Ui.Note("Nobody.");
        foreach (var f in state.Friends)
        {
            using var id = ImRaii.PushId($"asked{f.PermissionId}");
            var status = f.Status switch
            {
                PermissionStatus.Approved => "approved you",
                PermissionStatus.Declined => "declined",
                _ => "request sent",
            };
            Ui.Text($"{f.Name} ({Plugin.WorldName(f.World)}): {status}");
            if (view.IsWaiting(f.PermissionId)) Ui.Note("Waiting to tell the server.");
            else if (ImGui.SmallButton("Remove")) client.Forget(f);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Takes them off your list. To set their title after that, you'd have to ask again.");
        }
    }

    // ───────────── Settings ─────────────

    private void DrawSettings(ClientView view)
    {
        ImGui.Spacing();
        DrawAccepting(view);

        Ui.Heading("Your data");
        Ui.Text("Deleting removes everything the server stores about you, including titles you set for others and everyone's permissions. Your own title comes off. "
            + "If someone has blocked you, your character's name stays on their block list.");
        if (deletion is { IsCompleted: false }) Ui.Note("Deleting...");
        else if (!askingToDelete)
        {
            if (ImGui.Button("Delete my data")) { askingToDelete = true; deletion = null; }
        }
        else
        {
            Ui.Warning("Delete everything? This can't be undone.");
            if (ImGui.Button("Yes, delete it")) { askingToDelete = false; deletion = client.DeleteMyData(); }
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) askingToDelete = false;
        }
        if (deletion is { IsCompletedSuccessfully: true, Result: { } problem }) Ui.Warning(problem);
        if (deletion is { IsFaulted: true }) Ui.Warning("Something went wrong, so your data may still be there. Try again.");
        DrawDevelopment(view);
    }

    // ───────────── development only ─────────────

    /// <summary>For testing on one PC. Only there when the plugin is loaded as a dev plugin, so users never see it.</summary>
    private void DrawDevelopment(ClientView view)
    {
        if (!Plugin.PluginInterface.IsDev) return;
        Ui.Heading("Development");
        Ui.Text($"Server: {view.ServerAddress}");
        newServer ??= view.ServerAddress;
        ImGui.SetNextItemWidth(260f * ImGuiHelpers.GlobalScale);
        ImGui.InputText("##server", ref newServer, 200);
        ImGui.SameLine();
        using (ImRaii.Disabled(!Access.IsSafe(newServer) || newServer == view.ServerAddress))
            if (ImGui.Button("Change")) client.UseServer(newServer);
        if (ImGui.SmallButton("Use the server on this PC")) client.UseServer(newServer = LocalServer);
        ImGui.SameLine();
        if (ImGui.SmallButton("Use the real server")) client.UseServer(newServer = SavedData.DefaultServer);
        Ui.Note("Changing the server starts over at the first-run screen.");

        ImGui.Spacing();
        Ui.Text("Commands for the test friend's window. Copy one, then paste it there:");
        using (ImRaii.Disabled(AskMenu.Target == null))
            if (ImGui.SmallButton("Copy \"be my target\"") && AskMenu.Target is { } t) ImGui.SetClipboardText($"be {t.Name} {t.World}");
        ImGui.SameLine();
        using (ImRaii.Disabled(view.Playing == null))
            if (ImGui.SmallButton("Copy \"ask me\"") && view.Playing is { } me) ImGui.SetClipboardText($"ask {me.Name} {me.World}");
    }

    /// <summary>Puts the draft on your own character through Honorific, to compare it with the preview. Remove before release.</summary>
    private void DrawTryOnMe(TitleDesign title, string? problem)
    {
        ImGui.Spacing();
        ImGui.Separator();
        using (ImRaii.Disabled(problem != null || plugin.Honorific.State != HonorificState.Ready))
            if (ImGui.Button("Try on me")) plugin.Loop.TryingOn = title;
        ImGui.SameLine();
        using (ImRaii.Disabled(plugin.Loop.TryingOn == null))
            if (ImGui.Button("Take it off")) plugin.Loop.TryingOn = null;
    }

    public void Dispose() => preview.Dispose();
}
