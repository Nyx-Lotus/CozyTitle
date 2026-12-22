using CozyTitle.Client;
using CozyTitle.Core;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;

namespace CozyTitle;

/// <summary>Finding the player to ask: your target, or whoever you right-click (in the world, chat, party or friend list).</summary>
public sealed class AskMenu : IDisposable
{
    private readonly TitleClient client;

    public AskMenu(TitleClient client)
    {
        this.client = client;
        Plugin.ContextMenu.OnMenuOpened += OnMenuOpened;
    }

    /// <summary>The player you're targeting, or null if that isn't another player.</summary>
    public static PlayerId? Target => Plugin.Targets.Target is IPlayerCharacter player ? OtherPlayer(player.Name.TextValue, player.HomeWorld.RowId) : null;

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (client.View.Disconnected || args.Target is not MenuTargetDefault target) return;
        // Pets, shopkeepers and furniture have this menu too.
        if (target.TargetObject is not (null or IPlayerCharacter)) return;
        if (OtherPlayer(target.TargetName, target.TargetHomeWorld.RowId) is not { } who) return;
        args.AddMenuItem(new MenuItem { Name = "Ask to set title", UseDefaultPrefix = true, OnClicked = _ => client.Ask(who.Name, who.World) });
    }

    private static PlayerId? OtherPlayer(string name, uint world)
    {
        if (world is 0 or >= ushort.MaxValue || !PlayerNames.IsValid(name)) return null;
        return IsMe(name, (int)world) ? null : new PlayerId(name, (int)world);
    }

    private static bool IsMe(string name, int world) => new PlayerId(Plugin.PlayerState.CharacterName, (int)Plugin.PlayerState.HomeWorld.RowId).Is(name, world);

    public void Dispose() => Plugin.ContextMenu.OnMenuOpened -= OnMenuOpened;
}
