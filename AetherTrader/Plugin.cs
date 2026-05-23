using AetherTrader.Services;
using AetherTrader.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AetherTrader;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IGameInventory GameInventory { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/atrader";

    public Configuration Configuration { get; }
    public FlipScanService FlipScanService { get; }
    public CraftRecommendationService CraftRecommendationService { get; }
    public FarmRecommendationService FarmRecommendationService { get; }
    public FarmTrackingService FarmTrackingService { get; }
    public GilFlowTrackerService GilFlowTrackerService { get; }
    public RetainerRegistryService RetainerRegistryService { get; }
    public RetainerListingTrackerService RetainerListingTrackerService { get; }
    public FlipRoutePlannerService FlipRoutePlannerService { get; }
    public MarketMemoryService MarketMemoryService { get; }
    public OpportunityDashboardService OpportunityDashboardService { get; }
    public ItemCatalog ItemCatalog { get; }
    public UniversalisClient MarketClient => UniversalisClient;

    public readonly WindowSystem WindowSystem = new("AetherTrader");
    private ConfigWindow ConfigWindow { get; }
    private MainWindow MainWindow { get; }
    private UniversalisClient UniversalisClient { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        var itemCatalog = new ItemCatalog(DataManager);
        ItemCatalog = itemCatalog;
        UniversalisClient = new UniversalisClient();
        FlipScanService = new FlipScanService(UniversalisClient, itemCatalog);
        CraftRecommendationService = new CraftRecommendationService(UniversalisClient, itemCatalog);
        FarmRecommendationService = new FarmRecommendationService(UniversalisClient, itemCatalog, DataManager);
        FarmTrackingService = new FarmTrackingService(Framework, GameInventory, ObjectTable, ClientState, DataManager);
        GilFlowTrackerService = new GilFlowTrackerService(GameInventory, itemCatalog);
        RetainerRegistryService = new RetainerRegistryService(Framework, Configuration);
        RetainerListingTrackerService = new RetainerListingTrackerService(Framework, GameInventory, UniversalisClient, itemCatalog, Configuration, RetainerRegistryService);
        FlipRoutePlannerService = new FlipRoutePlannerService();
        MarketMemoryService = new MarketMemoryService();
        OpportunityDashboardService = new OpportunityDashboardService(FlipRoutePlannerService);

        ConfigWindow = new ConfigWindow(this);
        MainWindow = new MainWindow(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open AetherTrader's flip scanner.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        Log.Information("AetherTrader initialized.");
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();
        ConfigWindow.Dispose();
        MainWindow.Dispose();
        FarmTrackingService.Dispose();
        GilFlowTrackerService.Dispose();
        RetainerRegistryService.Dispose();
        RetainerListingTrackerService.Dispose();
        UniversalisClient.Dispose();
        CommandManager.RemoveHandler(CommandName);
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();

    public void ToggleMainUi() => MainWindow.Toggle();

    private void OnCommand(string command, string args)
    {
        MainWindow.Toggle();
    }
}
