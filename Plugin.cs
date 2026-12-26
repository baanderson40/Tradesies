using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Tradesies.Game;
using Tradesies.Session;
using Tradesies.Windows;

namespace Tradesies;

public sealed class Plugin : IDalamudPlugin
{
    public static IPluginLog Log { get; private set; } = null!;
    public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    public static IFramework Framework { get; private set; } = null!;
    public static IObjectTable Objects { get; private set; } = null!;
    public static ITargetManager Targets { get; private set; } = null!;
    public static ICondition Condition { get; private set; } = null!;
    public static IClientState ClientState { get; private set; } = null!;
    public static IDataManager Data { get; private set; } = null!;
    public static IPlayerState PlayerState { get; private set; } = null!;
    public static IGameGui GameGui { get; private set; } = null!;
    public static ITextureProvider Textures { get; private set; } = null!;

    public static IPlayerCharacter? ObjectsLocalPlayer() => Objects.LocalPlayer;

    private const string Command = "/tradesies";

    private readonly ICommandManager commands;
    private readonly WindowSystem windows = new("Tradesies");
    private readonly MainWindow mainWindow;
    private readonly SessionManager session;

    public Configuration Config { get; }

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IPluginLog log,
        IFramework framework,
        IObjectTable objects,
        ITargetManager targets,
        ICondition condition,
        IClientState clientState,
        IDataManager data,
        IPlayerState playerState,
        IGameGui gameGui,
        ITextureProvider textureProvider)
    {
        PluginInterface = pluginInterface;
        commands = commandManager;
        Log = log;
        Framework = framework;
        Objects = objects;
        Targets = targets;
        Condition = condition;
        ClientState = clientState;
        Data = data;
        PlayerState = playerState;
        GameGui = gameGui;
        Textures = textureProvider;

        Config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Migrate();
        Tradesies.Log.DebugEnabled = Config.DebugLogging;
        Tradesies.Log.Info("plugin loaded");

        Nav.Init();
        var characters = new Characters(pluginInterface);
        session = new SessionManager(Config, characters, () => pluginInterface.SavePluginConfig(Config));
        mainWindow = new MainWindow(Config, characters, session, () => pluginInterface.SavePluginConfig(Config));
        windows.AddWindow(mainWindow);

        commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "/tradesies: open window. /tradesies start|stop: run or stop the current role.",
        });

        pluginInterface.UiBuilder.Draw += windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += mainWindow.Toggle;
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": session.Start(); break;
            case "stop": session.Stop(); break;
            case "navprobe": Game.NavProbe.Start(); break;
            default: mainWindow.Toggle(); break;
        }
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.Toggle;
        commands.RemoveHandler(Command);
        windows.RemoveAllWindows();
        session.Dispose();
        Tradesies.Log.Info("plugin unloaded");
    }
}
