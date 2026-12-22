using CozyTitle.Client;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace CozyTitle;

/// <summary>Where Dalamud starts the plugin. It creates the parts, connects them, and takes everything down again on unload.</summary>
public sealed class Plugin : IDalamudPlugin
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager Commands { get; private set; } = null!;
    [PluginService] public static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static IObjectTable Objects { get; private set; } = null!;
    [PluginService] public static ITargetManager Targets { get; private set; } = null!;
    [PluginService] public static ICondition Condition { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] public static IChatGui Chat { get; private set; } = null!;
    [PluginService] public static IDataManager Data { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;

    private const string Command = "/cozytitle";

    public Configuration Config { get; }
    public HonorificLink Honorific { get; }
    public TitleClient Client { get; }
    public GameLoop Loop { get; }
    private readonly AskMenu askMenu;
    private readonly WindowSystem windows = new("CozyTitle");
    private readonly MainWindow mainWindow;
    private readonly RequestWindow requestWindow;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Honorific = new HonorificLink();
        Client = new TitleClient(new SavedFile(Path.Combine(PluginInterface.GetPluginConfigDirectory(), "connection.json")), text => Log.Information(text));

        var requests = new RequestList(Client);
        mainWindow = new MainWindow(this, requests);
        requestWindow = new RequestWindow(Client, requests);
        windows.AddWindow(mainWindow);
        windows.AddWindow(requestWindow);
        askMenu = new AskMenu(Client);
        Loop = new GameLoop(Client, Honorific, () => requestWindow.IsOpen = true);

        Commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open CozyTitle. \"/cozytitle clear\" takes off the title someone set for you." });
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.OpenSettings;
    }

    /// <summary>Takes off the title someone set for you. The Clear title button and the command both come here.</summary>
    public void ClearTitle()
    {
        Loop.TryingOn = null;
        GameLoop.Say(Client.Clear() ? "Title cleared." : "There's no title to clear.");
    }

    /// <summary>A world's name, from the game's own data.</summary>
    public static string WorldName(int world) =>
        Data.GetExcelSheet<World>().GetRowOrDefault((uint)world)?.Name.ExtractText() is { Length: > 0 } name ? name : $"world {world}";

    private void OpenMain() => mainWindow.IsOpen = true;

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("clear", StringComparison.OrdinalIgnoreCase)) ClearTitle();
        else mainWindow.Toggle();
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.OpenSettings;
        Commands.RemoveHandler(Command);
        Loop.Dispose(); // first, so nothing puts the title back on while the rest shuts down
        askMenu.Dispose();
        windows.RemoveAllWindows();
        mainWindow.Dispose();
        Honorific.Dispose();
        Client.Dispose();
    }
}
