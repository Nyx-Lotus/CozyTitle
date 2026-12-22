using CozyTitle.Core;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CozyTitle;

/// <summary>Where Dalamud starts the plugin. It creates the parts, connects them, and takes everything down again on unload.</summary>
public sealed class Plugin : IDalamudPlugin
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager Commands { get; private set; } = null!;
    [PluginService] public static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] public static IObjectTable Objects { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;

    private const string Command = "/cozytitle";

    public Configuration Config { get; }
    public HonorificLink Honorific { get; }
    private readonly WindowSystem windows = new("CozyTitle");
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Honorific = new HonorificLink();
        mainWindow = new MainWindow(this);
        windows.AddWindow(mainWindow);

        Commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open CozyTitle. \"/cozytitle clear\" takes off the title it set." });
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += OpenMain;
    }

    private void OpenMain() => mainWindow.IsOpen = true;

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("clear", StringComparison.OrdinalIgnoreCase)) Honorific.Clear();
        else mainWindow.Toggle();
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        Commands.RemoveHandler(Command);
        windows.RemoveAllWindows();
        mainWindow.Dispose();
        Honorific.Dispose();
    }
}
