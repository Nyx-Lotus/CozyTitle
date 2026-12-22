using CozyTitle.Client;
using CozyTitle.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace CozyTitle;

/// <summary>
/// What happens every frame, on the game's main thread. It connects the parts that know the game with the parts that don't:
/// it tells the client who's logged in, has <see cref="TitleKeeper"/> decide about the title and does what it says, and shows
/// messages and requests at a good moment. Nothing here waits for the network.
/// </summary>
public sealed class GameLoop : IDisposable
{
    private readonly TitleClient client;
    private readonly HonorificLink honorific;
    private readonly Action openRequests;
    private readonly TitleKeeper keeper = new();
    private readonly RequestPrompts prompts = new();
    private volatile bool honorificRestarted;

    public GameLoop(TitleClient client, HonorificLink honorific, Action openRequests)
    {
        (this.client, this.honorific, this.openRequests) = (client, honorific, openRequests);
        honorific.Restarted += OnHonorificRestarted;
        Plugin.ClientState.TerritoryChanged += OnZoneChanged;
        Plugin.Framework.Update += OnUpdate;
    }

    /// <summary>Something else kept replacing the title, so we stopped putting it back.</summary>
    public bool GaveUp => keeper.GaveUp;
    /// <summary>The last message, for the window to show as well.</summary>
    public (Notice Notice, long At)? LastNotice { get; private set; }
    /// <summary>Development only: a title to show instead of the real one. Remove with "Try on me".</summary>
    public TitleDesign? TryingOn { get; set; }

    public void TryAgain() => keeper.TryAgain();

    // Any fixed starting point will do, because only differences count.
    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private void OnUpdate(IFramework framework)
    {
        var who = CurrentCharacter();
        if (who != client.View.Playing)
        {
            honorific.LoggedOut();
            keeper.Disturbed(Now);
            TryingOn = null;
            client.SetCharacter(who);
        }

        while (client.NextNotice() is { } notice)
        {
            LastNotice = (notice, Environment.TickCount64);
            Say(notice.Text);
        }

        if (honorificRestarted)
        {
            honorificRestarted = false;
            keeper.HonorificRestarted(Now);
        }
        if (who == null) return;
        var view = client.View; // one picture for the whole frame
        KeepTitleOn(view);
        AskForAnswers(view);
    }

    private static PlayerId? CurrentCharacter()
    {
        var player = Plugin.PlayerState;
        return Plugin.ClientState.IsLoggedIn && player.IsLoaded && player.HomeWorld.RowId != 0
            ? new PlayerId(player.CharacterName, (int)player.HomeWorld.RowId) : null;
    }

    private void KeepTitleOn(ClientView view)
    {
        var want = TryingOn != null ? new WantedTitle(-1, TryingOn) : view.Wanted;
        var loaded = Plugin.Objects.LocalPlayer != null && !Plugin.Condition[ConditionFlag.BetweenAreas] && !Plugin.Condition[ConditionFlag.BetweenAreas51];
        var game = new GameNow(honorific.State == HonorificState.Ready, loaded, honorific.Applied != null);
        switch (keeper.Next(want, game, Now, () => honorific.IsShowing(want!.Title)))
        {
            case KeeperStep.Apply: keeper.Applied(honorific.Apply(want!.Title) == null, Now); break;
            case KeeperStep.Clear: honorific.Clear(); break;
        }
        // Only after Honorific really shows it, so "Delivered" on the other side is true.
        if (TryingOn == null && keeper.IsOn && view.Title is { Shown: false } worn && client.TitleShown(worn.Sent.Revision) is { } title)
            Say($"{title.FromName} set your title to 《{title.Title.Text}》. To take it off: /cozytitle clear");
    }

    private void AskForAnswers(ClientView view)
    {
        if (!view.Accepting) return; // switched off, so don't disturb; the requests are still in the window
        switch (prompts.Next(view.Requests.Select(r => r.Id), IsBusy()))
        {
            case Prompt.OpenWindow: openRequests(); break;
            case Prompt.ChatNotice: Say("Someone asked to set your title. You can answer when you're done here, or now with /cozytitle."); break;
        }
    }

    private static bool IsBusy() => Plugin.ClientState.IsPvPExcludingDen || Plugin.ClientState.IsGPosing || Plugin.Condition.Any(
        ConditionFlag.InCombat, ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    /// <summary>One line in chat, only visible to you. As plain text: colors or codes in a title don't work here.</summary>
    public static void Say(string text) => Plugin.Chat.Print(text, "CozyTitle");

    private void OnHonorificRestarted() => honorificRestarted = true; // can come from another thread, so OnUpdate handles it
    private void OnZoneChanged(uint territory) => keeper.Disturbed(Now);

    public void Dispose()
    {
        Plugin.Framework.Update -= OnUpdate;
        Plugin.ClientState.TerritoryChanged -= OnZoneChanged;
        honorific.Restarted -= OnHonorificRestarted;
    }
}
