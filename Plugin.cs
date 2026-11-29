using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ULKHelper.Windows;
using ULKHelper.Inventory;
using ULKHelper.Automation;
using ULKHelper.Weather;
using ULKHelper.Fates;
using ULKHelper.Commands;

namespace ULKHelper;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/ulk";
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chat;
    private readonly WindowSystem windows = new("ULKHelper");
    private readonly MainWindow mainWindow;
    private readonly InventoryTracker inventoryTracker;
    private readonly AutomationHelpers automation;
    private readonly FateMapTracker fateTracker;
    private readonly Bunnies.BunnyTracker bunnies;
    private readonly Logos.LogosService logos = new();
    private readonly Logos.LogosInventoryReader logosInventory;
    private bool disposed;
    private readonly SettingsStore settings;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IFramework framework,
        IClientState clientState, IPlayerState playerState, IDataManager dataManager, IGameInventory gameInventory,
        IAddonLifecycle addonLifecycle, IPluginLog log, IGameGui gameGui, IObjectTable objects,
        IFateTable fates, ICondition conditions, IChatGui chat, ITextureProvider textures, ISigScanner scanner, IPartyList party,
        IGameInteropProvider interop, ITargetManager targets)
    {
        log.Information("ULKHelper构建：{Build}；加载路径：{Path}", typeof(Plugin).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "未知",typeof(Plugin).Assembly.Location);
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chat = chat;
        settings = new(Path.Combine(pluginInterface.GetPluginConfigDirectory(), "settings.json"), ex => log.Warning(ex, "保存或读取设置失败"));
        inventoryTracker = new(pluginInterface, framework, clientState, playerState, dataManager, gameInventory, addonLifecycle, log, gameGui, conditions);
        IReadOnlyList<WeatherZone> weatherZones = [];
        string? weatherError = null;
        try { weatherZones = WeatherCatalogLoader.Load(dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()!); }
        catch (Exception ex)
        {
            weatherError = "读取天气数据失败，请检查本机游戏数据并重新加载插件。";
            log.Error(ex, "加载优雷卡天气表失败");
        }
        automation = new(pluginInterface, framework, clientState, objects, fates, conditions, chat, gameGui, log, party, dataManager, interop, playerState, commandManager, targets, scanner, weatherZones.SingleOrDefault(zone => zone.TerritoryId == CommonJourney.Pagos), settings);
        var logosStock = new SettingsStore(Path.Combine(pluginInterface.GetPluginConfigDirectory(), "logos-stock.json"),
            ex => log.Warning(ex, "保存或读取文理库存缓存失败"));
        logosInventory = new(framework, objects, playerState, gameGui, logos.Catalog, logosStock);
        fateTracker = new(dataManager, framework, clientState, objects, fates, gameGui, log, scanner, playerState, chat, party, conditions, settings);
        automation.ElementalMaps = fateTracker;
        fateTracker.RecordsCleared += automation.ClearTriggerRecords;
        bunnies=new(framework,clientState,objects,playerState,chat,fateTracker,log,settings);
        automation.AttachBunnyTracker(bunnies);
        mainWindow = new(inventoryTracker, automation, weatherZones, fateTracker, new GameMapTextures(textures), weatherError, settings, new LogosPage(id=>dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()!.GetRow(id).Name.ExtractText(), id=>dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(id).Name.ExtractText(), () => objects.LocalPlayer is {} player ? new LogosWorld(player.CurrentWorld.RowId,player.CurrentWorld.Value.Name.ExtractText(),player.CurrentWorld.Value.DataCenter.Value.Name.ExtractText()) : null, logos, settings,()=>logosInventory.Snapshot), new BunnyPage(bunnies,id=>dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()!.GetRow(id).Name.ExtractText(),settings));
        windows.AddWindow(mainWindow);
        windows.AddWindow(mainWindow.CreateFloatingWindow(settings));
        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = PluginCommands.HelpMessage,
        });
        pluginInterface.UiBuilder.Draw += windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
    }

    private void OnCommand(string command, string arguments)
    {
        PluginCommands.Execute(arguments, ExecuteCommand, PrintCommand);
    }

    private void PrintCommand(string text) => chat.Print("[优雷卡助手] " + text);

    private void ExecuteCommand(PluginCommandAction action)
    {
        switch (action)
        {
            case PluginCommandAction.Main: OpenMainUi(); break;
            case PluginCommandAction.Mini: mainWindow.ShowFloating(); break;
            case PluginCommandAction.Hide: mainWindow.HideWindows(); break;
            case PluginCommandAction.Common: mainWindow.ShowMain(0); break;
            case PluginCommandAction.Items: mainWindow.ShowMain(1); break;
            case PluginCommandAction.Weather: mainWindow.ShowMain(2); break;
            case PluginCommandAction.Map: mainWindow.ShowMain(3); break;
            case PluginCommandAction.Logos: mainWindow.ShowMain(4); break;
            case PluginCommandAction.Stop: automation.Stop(); break;
            case PluginCommandAction.Emergency: automation.RunCommon(CommonAction.Emergency); break;
            case PluginCommandAction.Flag: automation.RunCommon(CommonAction.Coordinate); break;
            case PluginCommandAction.Camp: automation.GoToEntrance(); break;
            case PluginCommandAction.Crystal: automation.RunCommon(CommonAction.NearestCrystal); break;
            case PluginCommandAction.LeaderDestination: automation.Navigate(); break;
            case PluginCommandAction.Entry: automation.RunCommon(CommonAction.Entrance); break;
            case PluginCommandAction.FateGo: automation.RunCommon(CommonAction.Fate); break;
            case PluginCommandAction.FateEat: automation.RunCommon(CommonAction.EatFate); break;
            case PluginCommandAction.FateWait: automation.RunCommon(CommonAction.WaitForPull); break;
            case PluginCommandAction.FateSync: automation.RunCommon(CommonAction.Sync); break;
            case PluginCommandAction.BunnyFind: automation.RunCommon(CommonAction.BunnyTreasure); break;
            case PluginCommandAction.FollowOn: automation.Follow(true); break;
            case PluginCommandAction.FollowOff: automation.Follow(false); break;
            case PluginCommandAction.LeaderTarget: automation.SelectCurrentTargetAsLeader(); break;
            case PluginCommandAction.LeaderClear: automation.ClearLeader(); break;
            case PluginCommandAction.PlayersRefresh: automation.RefreshPlayers(); break;
            case PluginCommandAction.Wind: automation.RunCommon(CommonAction.Anemos); break;
            case PluginCommandAction.Ice: automation.RunCommon(CommonAction.Pagos); break;
            case PluginCommandAction.Fire: automation.RunCommon(CommonAction.Pyros); break;
            case PluginCommandAction.Water: automation.RunCommon(CommonAction.Hydatos); break;
            case PluginCommandAction.DiscordOn: automation.EnableDiscord(true); break;
            case PluginCommandAction.DiscordOff: automation.EnableDiscord(false); break;
            case PluginCommandAction.DiscordStop: automation.StopDiscord(); break;
            case PluginCommandAction.Status:
                var state = automation.Snapshot;
                PrintCommand("常用功能：" + automation.CommonStatus);
                PrintCommand("导航：" + state.NavigationStatus);
                PrintCommand("跟车：" + state.FollowStatus);
                PrintCommand("自动触发：" + automation.TriggerSnapshot.Status);
                PrintCommand("兔子：" + automation.BunnyAutomationStatus);
                PrintCommand("Discord：" + automation.DiscordSnapshot.Status);
                break;
        }
    }

    private void OpenMainUi() => mainWindow.ShowMain();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pluginInterface.UiBuilder.Draw -= windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        commandManager.RemoveHandler(CommandName);
        windows.RemoveAllWindows();
        bunnies.Dispose();
        logosInventory.Dispose();
        logos.Dispose();
        fateTracker.RecordsCleared -= automation.ClearTriggerRecords;
        automation.Dispose();
        fateTracker.Dispose();
        inventoryTracker.Dispose();
        settings.Flush(true);
    }
}
