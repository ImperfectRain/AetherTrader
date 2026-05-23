using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Inventory;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace AetherTrader.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private static readonly string[] FlipSortLabels = ["Score", "Net Profit", "ROI", "Sales/Day", "Buy Price", "Suggested Stack", "Item"];
    private static readonly string[] RouteSortLabels = ["Route Order", "Expected Profit", "ROI", "Spend", "Listings", "World"];
    private static readonly string[] SalesSortLabels = ["Newest", "Profit", "Expected Revenue", "Cost", "Open First", "Item"];
    private readonly Plugin plugin;
    private IReadOnlyList<FlipCandidate> candidates = [];
    private IReadOnlyList<CraftCandidate> craftCandidates = [];
    private IReadOnlyList<FarmCandidate> farmCandidates = [];
    private readonly Dictionary<(uint BNpcNameId, uint ItemId), LearnedRateDraft> learnedRateDrafts = [];
    private readonly Dictionary<Guid, string> saleRevenueDrafts = [];
    private string? selectedFarm;
    private int flipSortMode;
    private bool flipSortDescending = true;
    private int routeSortMode;
    private bool routeSortDescending = true;
    private int salesSortMode;
    private bool salesSortDescending = true;
    private DateTime nextFarmAutoSave = DateTime.MinValue;
    private CancellationTokenSource? scanCancellation;
    private Task<FlipScanResult>? scanTask;
    private Task<RecommendationScanResult<CraftCandidate>>? craftScanTask;
    private Task<RecommendationScanResult<FarmCandidate>>? farmScanTask;
    private ScanProgress progress = ScanProgress.NotStarted;
    private string status = "Configure a home sell world, then scan for flip leads.";
    private string craftStatus = "Scan recipes to compare bought-material and self-sourced craft profit.";
    private string farmStatus = "Discover nearby monster spawn clusters with market-priced known drops.";

    public MainWindow(Plugin plugin) : base("AetherTrader###AetherTraderMain")
    {
        Size = new Vector2(1180, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(820, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        this.plugin = plugin;
    }

    public void Dispose()
    {
        scanCancellation?.Cancel();
        scanCancellation?.Dispose();
    }

    public override void Draw()
    {
        FinishCompletedScan();
        FinishCompletedCraftScan();
        FinishCompletedFarmScan();
        FlushAlwaysFarmObservations(false);
        FlushGilLedger();

        if (ImGui.Button("Settings"))
        {
            plugin.ToggleConfigUi();
        }

        ImGui.SameLine();
        ImGui.TextUnformatted($"Sell world: {DisplayHomeWorld()}");

        ImGui.Separator();
        using var tabs = ImRaii.TabBar("RecommendationTabs");
        if (!tabs.Success)
        {
            return;
        }

        using (var bestNow = ImRaii.TabItem("Best Now"))
        {
            if (bestNow.Success)
            {
                DrawOpportunityDashboard();
            }
        }

        using (var flips = ImRaii.TabItem("Flips"))
        {
            if (flips.Success)
            {
                DrawFlipToolbar();
                DrawCandidates();
            }
        }

        using (var crafts = ImRaii.TabItem("Crafts"))
        {
            if (crafts.Success)
            {
                DrawCraftToolbar();
                DrawCraftCandidates();
            }
        }

        using (var route = ImRaii.TabItem("Flip Route"))
        {
            if (route.Success)
            {
                DrawFlipRoutePlanner();
            }
        }

        using (var farms = ImRaii.TabItem("Monster Drops"))
        {
            if (farms.Success)
            {
                DrawFarmToolbar();
                DrawFarmCandidates();
            }
        }

        using (var sales = ImRaii.TabItem("Sales"))
        {
            if (sales.Success)
            {
                DrawSalesTracker();
            }
        }
    }

    private void DrawFlipToolbar()
    {
        if (ImGui.Button("Scan Flips"))
        {
            StartScan();
        }

        ImGui.SameLine();
        DrawStopButton();
        ImGui.TextWrapped(status);
        if (scanTask is not null)
        {
            ImGui.TextUnformatted($"Scanning batch {progress.CompletedBatches}/{progress.TotalBatches}: {progress.Message}");
        }

        DrawSortControls("Flip sort", FlipSortLabels, ref flipSortMode, ref flipSortDescending);
    }

    private void DrawCraftToolbar()
    {
        if (ImGui.Button("Scan Crafts"))
        {
            StartCraftScan();
        }

        ImGui.SameLine();
        if (ImGui.Button("Fresh Ideas"))
        {
            plugin.Configuration.CraftIdeaSeed++;
            plugin.Configuration.Save();
            StartCraftScan();
        }

        ImGui.SameLine();
        DrawStopButton();
        ImGui.TextWrapped(craftStatus);
    }

    private void DrawFarmToolbar()
    {
        if (ImGui.Button("Scan Drops"))
        {
            StartFarmScan();
        }

        ImGui.SameLine();
        DrawStopButton();
        ImGui.SameLine();
        var alwaysRecord = plugin.Configuration.AlwaysRecordFarmDrops;
        if (ImGui.Checkbox("Always record", ref alwaysRecord))
        {
            plugin.Configuration.AlwaysRecordFarmDrops = alwaysRecord;
            plugin.Configuration.Save();
            ConfigureAlwaysFarmRecording();
        }

        ImGui.TextWrapped(farmStatus);
        DrawAlwaysFarmRecordingStatus();
    }

    private void DrawStopButton()
    {
        if (ImGui.Button("Stop") && scanCancellation is not null)
        {
            scanCancellation.Cancel();
        }
    }

    private void DrawCandidates()
    {
        using var child = ImRaii.Child("FlipResults", Vector2.Zero, false);
        if (!child.Success)
        {
            return;
        }

        using var table = ImRaii.Table(
            "FlipCandidates",
            24,
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollX |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.Resizable |
            ImGuiTableFlags.Sortable |
            ImGuiTableFlags.SizingFixedFit);

        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 250f);
        ImGui.TableSetupColumn("Q", ImGuiTableColumnFlags.WidthFixed, 34f);
        ImGui.TableSetupColumn("Buy DC", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("Buy", ImGuiTableColumnFlags.WidthFixed, 100f);
        ImGui.TableSetupColumn("Buy Price", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("Stable Sell", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Net", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("ROI", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Sales/Day", ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("Stability", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("Local Memory", ImGuiTableColumnFlags.WidthFixed, 108f);
        ImGui.TableSetupColumn("History", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Hist Sales", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Price Spread", ImGuiTableColumnFlags.WidthFixed, 82f);
        ImGui.TableSetupColumn("Depth", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Buyable", ImGuiTableColumnFlags.WidthFixed, 68f);
        ImGui.TableSetupColumn("Suggest", ImGuiTableColumnFlags.WidthFixed, 64f);
        ImGui.TableSetupColumn("List Stack", ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("Home Floor", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("Home Comp.", ImGuiTableColumnFlags.WidthFixed, 84f);
        ImGui.TableSetupColumn("Max Buy", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableSetupColumn("Buy Region", ImGuiTableColumnFlags.WidthFixed, 112f);
        ImGui.TableSetupColumn("Buy Data", ImGuiTableColumnFlags.WidthFixed, 70f);
        ImGui.TableHeadersRow();

        foreach (var candidate in SortFlipCandidates(candidates))
        {
            ImGui.TableNextRow();
            TextCell(candidate.ItemName, candidate.Stability.Summary);
            TextCell(candidate.Quality);
            TextCell(candidate.BuyDataCenter);
            TextCell(candidate.BuyWorld);
            TextCell($"{candidate.BuyPrice:N0}");
            TextCell($"{candidate.EstimatedSellPrice:N0}");
            TextCell($"{candidate.NetProfit:N0}");
            TextCell($"{candidate.RoiPercent:N1}%");
            TextCell($"{candidate.DailySales:N1}");
            TextCell(candidate.Stability.Label, candidate.Stability.Summary);
            var memory = plugin.MarketMemoryService.Summarize(plugin.Configuration, candidate.ItemId, candidate.Quality);
            TextCell(memory.Label, memory.Summary);
            TextCell(candidate.Stability.PriceAge);
            TextCell($"{candidate.Stability.SaleCount:N0}");
            TextCell(candidate.Stability.PriceSpreadPercent <= 0 ? "-" : $"{candidate.Stability.PriceSpreadPercent:N0}%");
            TextCell(candidate.Depth.Risk, candidate.Depth.Summary);
            TextCell($"{candidate.Depth.BuyableUnits:N0}", candidate.Depth.Summary);
            TextCell($"{candidate.Depth.SuggestedUnits:N0}", candidate.Depth.Summary);
            TextCell($"{candidate.SuggestedStackSize:N0}", "Recommended stack size based on the most common recent sale quantities for this item.");
            TextCell($"{candidate.Depth.HomeFloorPrice:N0}", candidate.Depth.Summary);
            TextCell($"{candidate.Depth.HomeUnitsBelowSell:N0}", candidate.Depth.Summary);
            TextCell($"{candidate.MaxBuyPrice:N0}");
            TextCell($"{candidate.Score:N0}");
            TextCell(candidate.BuyRegion);
            TextCell(candidate.BuyDataAge);
        }
    }

    private void DrawCraftCandidates()
    {
        using var child = ImRaii.Child("CraftResults", Vector2.Zero, false);
        using var table = ImRaii.Table("CraftCandidates", 14, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
        if (!child.Success || !table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 260f);
        ImGui.TableSetupColumn("Craft", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Level", ImGuiTableColumnFlags.WidthFixed, 58f);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 84f);
        ImGui.TableSetupColumn("Goal", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("Yield", ImGuiTableColumnFlags.WidthFixed, 52f);
        ImGui.TableSetupColumn("Sell", ImGuiTableColumnFlags.WidthFixed, 88f);
        ImGui.TableSetupColumn("Mat Cost", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Buy Mats Profit", ImGuiTableColumnFlags.WidthFixed, 112f);
        ImGui.TableSetupColumn("Self-Source Profit", ImGuiTableColumnFlags.WidthFixed, 122f);
        ImGui.TableSetupColumn("ROI", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Sales/Day", ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableSetupColumn("Ingredients", ImGuiTableColumnFlags.WidthFixed, 320f);
        ImGui.TableHeadersRow();

        foreach (var candidate in craftCandidates)
        {
            var ingredients = string.Join("; ", candidate.Ingredients);
            ImGui.TableNextRow();
            TextCell(candidate.ItemName, ingredients);
            TextCell(candidate.Craft);
            TextCell($"{candidate.RequiredLevel:N0}", $"{candidate.Craft} level {candidate.RequiredLevel:N0}; configured level {candidate.PlayerLevel:N0}.");
            TextCell(candidate.IsCraftable ? "Now" : "Soon", candidate.IsCraftable ? "Your configured crafter level can craft this." : "Shown because your craft level mode allows above-level recipes.");
            TextCell(candidate.Goal);
            TextCell($"{candidate.ResultQuantity:N0}");
            TextCell($"{candidate.SellPrice:N0}");
            TextCell($"{candidate.BoughtMaterialCost:N0}", ingredients);
            TextCell($"{candidate.BoughtProfit:N0}", ingredients);
            TextCell($"{candidate.SelfSourcedProfit:N0}", "Self-source treats direct recipe inputs as your own supply.");
            TextCell($"{candidate.RoiPercent:N1}%");
            TextCell($"{candidate.DailySales:N1}");
            TextCell($"{candidate.Score:N0}");
            TextCell(ingredients, ingredients);
        }
    }

    private void DrawFarmCandidates()
    {
        var resultHeight = selectedFarm is null
            ? Vector2.Zero
            : new Vector2(0, MathF.Max(220f, ImGui.GetContentRegionAvail().Y * 0.48f));
        using (var child = ImRaii.Child("FarmResults", resultHeight, false))
        {
            using var table = ImRaii.Table("FarmCandidates", 13, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
            if (child.Success && table.Success)
            {
                ImGui.TableSetupScrollFreeze(1, 1);
                ImGui.TableSetupColumn("Farm", ImGuiTableColumnFlags.WidthFixed, 180f);
                ImGui.TableSetupColumn("Enemy", ImGuiTableColumnFlags.WidthFixed, 180f);
                ImGui.TableSetupColumn("Zone", ImGuiTableColumnFlags.WidthFixed, 190f);
                ImGui.TableSetupColumn("Drop", ImGuiTableColumnFlags.WidthFixed, 180f);
                ImGui.TableSetupColumn("Sell", ImGuiTableColumnFlags.WidthFixed, 80f);
                ImGui.TableSetupColumn("Sales/Day", ImGuiTableColumnFlags.WidthFixed, 76f);
                ImGui.TableSetupColumn("Est Yield", ImGuiTableColumnFlags.WidthFixed, 72f);
                ImGui.TableSetupColumn("Est Kills/Hr", ImGuiTableColumnFlags.WidthFixed, 84f);
                ImGui.TableSetupColumn("Est Gil/Kill", ImGuiTableColumnFlags.WidthFixed, 96f);
                ImGui.TableSetupColumn("Est Gil/Hr", ImGuiTableColumnFlags.WidthFixed, 96f);
                ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 96f);
                ImGui.TableSetupColumn("Yield Data", ImGuiTableColumnFlags.WidthFixed, 88f);
                ImGui.TableSetupColumn("Notes", ImGuiTableColumnFlags.WidthFixed, 340f);
                ImGui.TableHeadersRow();

                foreach (var candidate in farmCandidates)
                {
                    ImGui.TableNextRow();
                    SelectableCell(candidate.Farm, candidate.Farm == selectedFarm, candidate.Notes, () =>
                    {
                        selectedFarm = candidate.Farm;
                        SeedLearnedRateDrafts(candidate);
                    });
                    TextCell(candidate.Enemy);
                    TextCell(candidate.Zone);
                    TextCell(candidate.DropName);
                    TextCell($"{candidate.SellPrice:N0}");
                    TextCell($"{candidate.DailySales:N1}");
                    TextCell($"{candidate.DropChancePercent:N0}%");
                    TextCell($"{candidate.KillsPerHour:N0}");
                    TextCell($"{candidate.GilPerKill:N0}");
                    TextCell($"{candidate.GilPerHour:N0}");
                    TextCell($"{candidate.Score:N0}");
                    YieldSourceCell(candidate.UsesLearnedRates);
                    TextCell(candidate.Notes, candidate.Notes);
                }
            }
        }

        DrawFarmLoopDetail();
    }

    private void StartScan()
    {
        if (IsBusy())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(plugin.Configuration.HomeWorld))
        {
            status = "A home sell world is required before scanning.";
            plugin.ToggleConfigUi();
            return;
        }

        progress = ScanProgress.NotStarted;
        status = "Starting Universalis aggregate scan.";
        scanCancellation = new CancellationTokenSource();
        var progressReporter = new Progress<ScanProgress>(next => progress = next);
        scanTask = plugin.FlipScanService.ScanAsync(plugin.Configuration, progressReporter, scanCancellation.Token);
    }

    private void StartCraftScan()
    {
        if (IsBusy())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(plugin.Configuration.HomeWorld))
        {
            craftStatus = "A home sell world is required before scanning crafts.";
            plugin.ToggleConfigUi();
            return;
        }

        craftStatus = "Loading local recipes and home-world material prices.";
        scanCancellation = new CancellationTokenSource();
        craftScanTask = plugin.CraftRecommendationService.ScanAsync(plugin.Configuration, scanCancellation.Token);
    }

    private void StartFarmScan()
    {
        if (IsBusy())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(plugin.Configuration.HomeWorld))
        {
            farmStatus = "A home sell world is required before scanning drop loops.";
            plugin.ToggleConfigUi();
            return;
        }

        farmStatus = "Loading mob drop/spawn data and pricing discovered clusters on the home world.";
        scanCancellation = new CancellationTokenSource();
        farmScanTask = plugin.FarmRecommendationService.ScanAsync(plugin.Configuration, scanCancellation.Token);
    }

    private void FinishCompletedScan()
    {
        if (scanTask is null || !scanTask.IsCompleted)
        {
            return;
        }

        try
        {
            var result = scanTask.GetAwaiter().GetResult();
            candidates = result.Candidates;
            plugin.MarketMemoryService.RecordFlipScan(plugin.Configuration, candidates);
            plugin.Configuration.Save();
            status = candidates.Count > 0
                ? $"Found {candidates.Count} history and live-depth checked flip leads from {result.ScannedItemCount:N0} screened items."
                : $"No leads passed filters after screening {result.ScannedItemCount:N0} items with {DescribeCatalogMode(result.CatalogScanMode)} coverage. Lower thresholds or raise the item scan cap.";
        }
        catch (OperationCanceledException)
        {
            status = "Scan stopped.";
        }
        catch (Exception exception)
        {
            status = $"Scan failed: {exception.Message}";
            Plugin.Log.Error(exception, "AetherTrader scan failed.");
        }
        finally
        {
            scanTask = null;
            scanCancellation?.Dispose();
            scanCancellation = null;
        }
    }

    private void FinishCompletedCraftScan()
    {
        if (craftScanTask is null || !craftScanTask.IsCompleted)
        {
            return;
        }

        try
        {
            var result = craftScanTask.GetAwaiter().GetResult();
            craftCandidates = result.Candidates;
            craftStatus = $"Found {craftCandidates.Count} craft leads after level filtering {result.ScannedCount:N0} recipes and pricing the sell-side shortlist.";
        }
        catch (OperationCanceledException)
        {
            craftStatus = "Craft scan stopped.";
        }
        catch (Exception exception)
        {
            craftStatus = $"Craft scan failed: {exception.Message}";
            Plugin.Log.Error(exception, "AetherTrader craft scan failed.");
        }
        finally
        {
            craftScanTask = null;
            scanCancellation?.Dispose();
            scanCancellation = null;
        }
    }

    private void FinishCompletedFarmScan()
    {
        if (farmScanTask is null || !farmScanTask.IsCompleted)
        {
            return;
        }

        try
        {
            var result = farmScanTask.GetAwaiter().GetResult();
            farmCandidates = result.Candidates;
            if (selectedFarm is not null && farmCandidates.All(candidate => candidate.Farm != selectedFarm))
            {
                selectedFarm = null;
            }

            farmStatus = $"Found {farmCandidates.Count} dynamic farm clusters from {result.ScannedCount:N0} nearby spawn groups with valued drops.";
            ConfigureAlwaysFarmRecording();
        }
        catch (OperationCanceledException)
        {
            farmStatus = "Drop scan stopped.";
        }
        catch (Exception exception)
        {
            farmStatus = $"Drop scan failed: {exception.Message}";
            Plugin.Log.Error(exception, "AetherTrader farm scan failed.");
        }
        finally
        {
            farmScanTask = null;
            scanCancellation?.Dispose();
            scanCancellation = null;
        }
    }

    private bool IsBusy()
    {
        return scanTask is not null || craftScanTask is not null || farmScanTask is not null;
    }

    private string DisplayHomeWorld()
    {
        return string.IsNullOrWhiteSpace(plugin.Configuration.HomeWorld) ? "not set" : plugin.Configuration.HomeWorld;
    }

    private static void TextCell(string value, string? tooltip = null)
    {
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(value);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(string.IsNullOrWhiteSpace(tooltip) ? value : $"{value}\n{tooltip}");
        }
    }

    private void DrawFarmLoopDetail()
    {
        var candidate = farmCandidates.FirstOrDefault(candidate => candidate.Farm == selectedFarm);
        if (candidate is null)
        {
            return;
        }

        ImGui.Spacing();
        using var detail = ImRaii.Child("FarmLoopDetail", Vector2.Zero, true);
        if (!detail.Success)
        {
            return;
        }

        ImGui.TextUnformatted(candidate.Farm);
        ImGui.SameLine();
        YieldSourceBadge(candidate.UsesLearnedRates);
        ImGui.TextWrapped($"{candidate.Zone}. {candidate.Notes}");
        ImGui.TextWrapped("Enter kills observed and units received for drops you measured locally. Recalculate uses a smoothed version of those observations for this enemy and drop pair.");
        DrawFarmTrackingControls(candidate);
        if (ImGui.Button("Save Learned Rates"))
        {
            SaveLearnedRateDrafts(candidate);
            farmStatus = "Saved local farm yield observations. Recalculate to rerank farm loops.";
        }

        ImGui.SameLine();
        if (ImGui.Button("Recalculate Farm Stats"))
        {
            SaveLearnedRateDrafts(candidate);
            StartFarmScan();
        }

        using var table = ImRaii.Table(
            "FarmLoopDropDetails",
            10,
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollX |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.Resizable |
            ImGuiTableFlags.SizingFixedFit,
            new Vector2(0, MathF.Max(160f, ImGui.GetContentRegionAvail().Y)));
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Enemy", ImGuiTableColumnFlags.WidthFixed, 190f);
        ImGui.TableSetupColumn("Spawns", ImGuiTableColumnFlags.WidthFixed, 58f);
        ImGui.TableSetupColumn("Drop", ImGuiTableColumnFlags.WidthFixed, 200f);
        ImGui.TableSetupColumn("Sell", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("Sales/Day", ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("Yield", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthFixed, 86f);
        ImGui.TableSetupColumn("Kills Seen", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Units Dropped", ImGuiTableColumnFlags.WidthFixed, 104f);
        ImGui.TableSetupColumn("Observation", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableHeadersRow();

        foreach (var enemy in candidate.Detail.Enemies)
        {
            foreach (var drop in enemy.Drops.OrderByDescending(drop => drop.SellPrice * drop.YieldPercent))
            {
                var key = (drop.BNpcNameId, drop.ItemId);
                var draft = GetLearnedRateDraft(drop);
                var displayedDraft = GetDisplayedLearnedRateDraft(drop);
                ImGui.PushID($"{drop.BNpcNameId}:{drop.ItemId}");
                ImGui.TableNextRow();
                TextCell(enemy.Name);
                TextCell($"{enemy.SpawnCount:N0}");
                TextCell(drop.ItemName);
                TextCell($"{drop.SellPrice:N0}");
                TextCell($"{drop.DailySales:N1}");
                TextCell($"{drop.YieldPercent:N1}%");
                YieldSourceCell(drop.IsLearned);
                if (plugin.FarmTrackingService.IsTracking && plugin.FarmTrackingService.ActiveFarmName == candidate.Farm)
                {
                    TextCell($"{displayedDraft.Kills:N0}", "Saved kills plus kills counted in the current automatic tracking session.");
                    TextCell($"{displayedDraft.Units:N0}", "Saved units plus units counted in the current automatic tracking session.");
                }
                else
                {
                    draft = draft with { Kills = InputObservationCell("##Kills", draft.Kills) };
                    draft = draft with { Units = InputObservationCell("##Units", draft.Units) };
                }

                TextCell(displayedDraft.Kills > 0 ? $"{displayedDraft.Units / (decimal)displayedDraft.Kills:P1}" : "Not learned", "Raw observed units divided by observed kills. Ranking smooths small observations toward the estimate; multi-unit drops can exceed 100%.");
                learnedRateDrafts[key] = draft;
                ImGui.PopID();
            }
        }
    }

    private void DrawFlipRoutePlanner()
    {
        ImGui.TextWrapped("Builds a buy itinerary from the latest flip scan using your liquid gil budget, live suggested units, and risk-adjusted score.");
        var liquidGil = plugin.Configuration.LiquidGil;
        if (ImGui.InputInt("Liquid gil", ref liquidGil, 10000, 100000))
        {
            plugin.Configuration.LiquidGil = Math.Max(0, liquidGil);
            plugin.Configuration.Save();
        }

        var limitBySlots = plugin.Configuration.LimitFlipRoutesByOpenSaleSlots;
        if (ImGui.Checkbox("Limit by open sale slots", ref limitBySlots))
        {
            plugin.Configuration.LimitFlipRoutesByOpenSaleSlots = limitBySlots;
            plugin.Configuration.Save();
        }

        if (!limitBySlots)
        {
            ImGui.TextWrapped("Route planning is showing the full purchase itinerary for your gil budget. Enable slot limiting when you only want items you can list immediately.");
        }

        DrawSortControls("Route sort", RouteSortLabels, ref routeSortMode, ref routeSortDescending);

        var plan = plugin.FlipRoutePlannerService.BuildPlan(candidates, plugin.Configuration, plugin.Configuration.LiquidGil);
        var spent = plan.Sum(item => item.TotalCost);
        var profit = plan.Sum(item => item.ExpectedProfit);
        ImGui.TextUnformatted($"Planned spend: {spent:N0} / {plugin.Configuration.LiquidGil:N0} gil. Expected net profit: {profit:N0}. Stops: {plan.Select(item => (item.BuyDataCenter, item.BuyWorld)).Distinct().Count():N0}.");
        if (ImGui.Button("Add Plan to Sales Tracker"))
        {
            foreach (var item in plan)
            {
                plugin.Configuration.TrackedSales.Add(new TrackedSaleEntry
                {
                    ItemId = item.ItemId,
                    ItemName = item.ItemName,
                    Quality = item.Quality,
                    BuyWorld = item.BuyWorld,
                    BuyDataCenter = item.BuyDataCenter,
                    Quantity = item.Quantity,
                    BuyCost = item.TotalCost,
                    ExpectedRevenue = item.ExpectedRevenue,
                    EstimatedUnitPrice = item.SellEstimate,
                    ListingStackSize = item.ListingStackSize,
                    ListingCount = item.ListingCount,
                    Source = "Flip Plan",
                });
            }

            plugin.Configuration.Save();
        }

        using var child = ImRaii.Child("FlipRoutePlanner", Vector2.Zero, false);
        using var table = ImRaii.Table("FlipRoutePlan", 13, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
        if (!child.Success || !table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("DC", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthFixed, 104f);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 250f);
        ImGui.TableSetupColumn("Q", ImGuiTableColumnFlags.WidthFixed, 36f);
        ImGui.TableSetupColumn("Units", ImGuiTableColumnFlags.WidthFixed, 54f);
        ImGui.TableSetupColumn("List Stack", ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("Listings", ImGuiTableColumnFlags.WidthFixed, 64f);
        ImGui.TableSetupColumn("Buy", ImGuiTableColumnFlags.WidthFixed, 84f);
        ImGui.TableSetupColumn("Spend", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Sell Est.", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Profit", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Reason", ImGuiTableColumnFlags.WidthFixed, 300f);
        ImGui.TableHeadersRow();

        var order = 1;
        var routeRows = routeSortMode == 0
            ? plan.GroupBy(item => new { item.BuyDataCenter, item.BuyWorld })
                .OrderBy(group => group.Key.BuyDataCenter)
                .ThenByDescending(group => group.Sum(item => item.ExpectedProfit))
                .SelectMany(group => group.OrderByDescending(item => item.Priority))
            : SortRoutePlan(plan);
        foreach (var item in routeRows)
        {
            ImGui.TableNextRow();
            TextCell($"{order++:N0}");
            TextCell(item.BuyDataCenter);
            TextCell(item.BuyWorld);
            TextCell(item.ItemName);
            TextCell(item.Quality);
            TextCell($"{item.Quantity:N0}");
            TextCell($"{item.ListingStackSize:N0}");
            TextCell($"{item.ListingCount:N0}");
            TextCell($"{item.BuyPrice:N0}");
            TextCell($"{item.TotalCost:N0}");
            TextCell($"{item.SellEstimate:N0}");
            TextCell($"{item.ExpectedProfit:N0}");
            TextCell(item.Reason, item.Reason);
        }
    }

    private void DrawOpportunityDashboard()
    {
        var dashboard = plugin.OpportunityDashboardService.Build(plugin.Configuration, candidates, craftCandidates, farmCandidates);
        ImGui.TextWrapped(dashboard.Summary);
        ImGui.TextUnformatted($"Planned flip spend: {dashboard.PlannedSpend:N0}. Planned flip profit: {dashboard.PlannedProfit:N0}. Planned sale slots: {dashboard.PlannedSaleSlots:N0}. Open slots: {dashboard.OpenSaleSlots:N0}.");
        ImGui.TextUnformatted($"Capital in open tracked listings: {dashboard.LockedCapital:N0}. Expected open revenue: {dashboard.ExpectedOpenRevenue:N0}. Seven-day realized profit: {dashboard.RecentRealizedProfit:N0}.");

        if (ImGui.Button("Add Optimized Flip Route to Sales Tracker"))
        {
            foreach (var item in plugin.FlipRoutePlannerService.BuildPlan(candidates, plugin.Configuration, plugin.Configuration.LiquidGil, dashboard.OpenSaleSlots))
            {
                plugin.Configuration.TrackedSales.Add(new TrackedSaleEntry
                {
                    ItemId = item.ItemId,
                    ItemName = item.ItemName,
                    Quality = item.Quality,
                    BuyWorld = item.BuyWorld,
                    BuyDataCenter = item.BuyDataCenter,
                    Quantity = item.Quantity,
                    BuyCost = item.TotalCost,
                    ExpectedRevenue = item.ExpectedRevenue,
                    EstimatedUnitPrice = item.SellEstimate,
                    ListingStackSize = item.ListingStackSize,
                    ListingCount = item.ListingCount,
                    Source = "Best Now",
                });
            }

            plugin.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("Record Market Memory"))
        {
            plugin.MarketMemoryService.RecordFlipScan(plugin.Configuration, candidates);
            plugin.Configuration.Save();
        }

        using var child = ImRaii.Child("BestNowDashboard", Vector2.Zero, false);
        using var table = ImRaii.Table("BestNowRecommendations", 10, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
        if (!child.Success || !table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Kind", ImGuiTableColumnFlags.WidthFixed, 82f);
        ImGui.TableSetupColumn("Recommendation", ImGuiTableColumnFlags.WidthFixed, 260f);
        ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 360f);
        ImGui.TableSetupColumn("Profit", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Gil/Hr", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Capital", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Slots", ImGuiTableColumnFlags.WidthFixed, 54f);
        ImGui.TableSetupColumn("Confidence", ImGuiTableColumnFlags.WidthFixed, 84f);
        ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.WidthFixed, 460f);
        ImGui.TableHeadersRow();

        foreach (var recommendation in dashboard.Recommendations)
        {
            ImGui.TableNextRow();
            TextCell(recommendation.Kind.ToString());
            TextCell(recommendation.Title, recommendation.Rationale);
            TextCell(recommendation.Action, recommendation.Action);
            TextCell($"{recommendation.ExpectedProfit:N0}");
            TextCell(recommendation.ExpectedGilPerHour > 0 ? $"{recommendation.ExpectedGilPerHour:N0}" : "-");
            TextCell(recommendation.CapitalRequired > 0 ? $"{recommendation.CapitalRequired:N0}" : "-");
            TextCell(recommendation.SaleSlotsRequired > 0 ? $"{recommendation.SaleSlotsRequired:N0}" : "-");
            TextCell($"{recommendation.Confidence:P0}");
            TextCell($"{recommendation.Score:N0}");
            TextCell(recommendation.Rationale, recommendation.Rationale);
        }
    }

    private void DrawSalesTracker()
    {
        var open = plugin.Configuration.TrackedSales.Where(entry => !entry.Sold).ToArray();
        var sold = plugin.Configuration.TrackedSales.Where(entry => entry.Sold).OrderBy(entry => entry.SoldAt).ToArray();
        var trackedOpenListings = open.Sum(entry => Math.Max(1, entry.ListingCount));
        var scannedUsed = plugin.Configuration.Retainers.Sum(retainer => retainer.OpenSaleSlots);
        var slotsUsed = Math.Max(trackedOpenListings, scannedUsed);
        var totalSlots = Math.Max(plugin.Configuration.RetainerSaleSlotCapacity, plugin.Configuration.Retainers.Sum(retainer => retainer.SaleSlotCapacity));
        var slotsRemaining = Math.Max(0, totalSlots - slotsUsed);
        var income = plugin.Configuration.GilLedger.Where(entry => entry.GilDelta > 0).Sum(entry => entry.GilDelta);
        var outflow = plugin.Configuration.GilLedger.Where(entry => entry.GilDelta < 0).Sum(entry => -entry.GilDelta);
        ImGui.TextUnformatted($"Current gil: {plugin.GilFlowTrackerService.CurrentGil:N0}. Open flip listings: {open.Sum(entry => entry.Quantity):N0} items / {open.Sum(entry => entry.BuyCost):N0} gil cost. Realized flip profit: {sold.Sum(entry => entry.ActualRevenue - entry.BuyCost):N0} gil.");
        ImGui.TextUnformatted($"Sale slots remaining: {slotsRemaining:N0}/{totalSlots:N0} ({slotsUsed:N0} filled from tracked retainers).");
        ImGui.TextUnformatted($"Tracked cashflow: {income:N0} in / {outflow:N0} out / net {income - outflow:N0}.");
        var trackGilFlow = plugin.Configuration.TrackGilFlow;
        if (ImGui.Checkbox("Track gil inflow/outflow", ref trackGilFlow))
        {
            plugin.Configuration.TrackGilFlow = trackGilFlow;
            plugin.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear Cashflow Ledger"))
        {
            plugin.Configuration.GilLedger.Clear();
            plugin.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("Refresh Retainer Listings"))
        {
            plugin.RetainerListingTrackerService.RequestRescan();
        }

        ImGui.SameLine();
        if (ImGui.Button("Scan Sale History"))
        {
            plugin.Configuration.LastRetainerScanStatus = "Retainer sale-history backfill is not available from the loaded RetainerMarket inventory container. Exact historical sale import needs retainer history addon/client-struct parsing; current Gil Flow can still record future sale payouts.";
            plugin.Configuration.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear Retainer Scan Rows"))
        {
            plugin.Configuration.TrackedSales.RemoveAll(entry => entry.Source == "Retainer Scan");
            plugin.Configuration.LastScannedRetainerSaleSlotsUsed = 0;
            foreach (var retainer in plugin.Configuration.Retainers)
            {
                retainer.OpenSaleSlots = 0;
            }

            plugin.Configuration.LastRetainerScanStatus = "Cleared retainer scan rows.";
            plugin.Configuration.Save();
        }

        if (plugin.RetainerListingTrackerService.IsScanning)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted("Syncing loaded retainer listings...");
        }

        if (!string.IsNullOrWhiteSpace(plugin.Configuration.LastRetainerScanStatus))
        {
            ImGui.TextWrapped(plugin.Configuration.LastRetainerScanStatus);
        }

        DrawSortControls("Sales sort", SalesSortLabels, ref salesSortMode, ref salesSortDescending);

        DrawRetainerSummary();
        DrawSalesGraph(sold, plugin.Configuration.GilLedger);

        using var child = ImRaii.Child("RetainerSalesTracker", Vector2.Zero, false);
        using var table = ImRaii.Table("TrackedSales", 14, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
        if (!child.Success || !table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 240f);
        ImGui.TableSetupColumn("Q", ImGuiTableColumnFlags.WidthFixed, 36f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("Stack", ImGuiTableColumnFlags.WidthFixed, 54f);
        ImGui.TableSetupColumn("Slots", ImGuiTableColumnFlags.WidthFixed, 50f);
        ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("Bought", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Unit Est.", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Expected", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Actual", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Profit", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Bought At", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 210f);
        ImGui.TableHeadersRow();

        foreach (var row in BuildSalesDisplayRows(SortSales(plugin.Configuration.TrackedSales)).ToArray())
        {
            var entry = row.Primary;
            ImGui.PushID(entry.Id.ToString());
            ImGui.TableNextRow();
            TextCell(entry.ItemName);
            TextCell(entry.Quality);
            TextCell($"{row.Quantity:N0}");
            TextCell($"{row.StackSize:N0}");
            TextCell($"{row.ListingCount:N0}");
            TextCell(row.Retainers, row.Retainers);
            TextCell($"{row.BuyCost:N0}");
            TextCell($"{row.EstimatedUnitPrice:N0}");
            TextCell($"{row.ExpectedRevenue:N0}");
            TextCell(entry.Sold ? $"{entry.ActualRevenue:N0}" : "-");
            TextCell(entry.Sold ? $"{entry.ActualRevenue - entry.BuyCost:N0}" : $"{row.ExpectedRevenue - row.BuyCost:N0}");
            TextCell($"{entry.BuyDataCenter}/{entry.BuyWorld}");
            TextCell(entry.Sold ? "Sold" : "Listed");
            ImGui.TableNextColumn();
            if (!entry.Sold && row.Entries.Count == 1)
            {
                if (!saleRevenueDrafts.TryGetValue(entry.Id, out var revenueText))
                {
                    revenueText = $"{entry.ExpectedRevenue:N0}";
                    saleRevenueDrafts[entry.Id] = revenueText;
                }

                ImGui.SetNextItemWidth(90f);
                if (ImGui.InputText("##Revenue", ref revenueText, 24))
                {
                    saleRevenueDrafts[entry.Id] = revenueText;
                }

                ImGui.SameLine();
                if (ImGui.Button("Mark Sold"))
                {
                    entry.ActualRevenue = ParseGil(revenueText, entry.ExpectedRevenue);
                    entry.Sold = true;
                    entry.SoldAt = DateTime.Now;
                    plugin.Configuration.GilLedger.Add(new GilLedgerEntry
                    {
                        Kind = "Flip Sale",
                        ItemId = entry.ItemId,
                        ItemName = entry.ItemName,
                        Quantity = entry.Quantity,
                        GilDelta = entry.ActualRevenue,
                        Notes = $"Confirmed sale from tracker. Cost basis {entry.BuyCost:N0}; profit {entry.ActualRevenue - entry.BuyCost:N0}.",
                    });
                    saleRevenueDrafts.Remove(entry.Id);
                    plugin.Configuration.Save();
                }
            }
            else if (ImGui.Button("Remove"))
            {
                foreach (var rowEntry in row.Entries)
                {
                    plugin.Configuration.TrackedSales.Remove(rowEntry);
                }

                plugin.Configuration.Save();
            }

            ImGui.PopID();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Gil Cashflow");
        using var ledgerTable = ImRaii.Table("GilLedger", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit, new Vector2(0, 220f));
        if (!ledgerTable.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 132f);
        ImGui.TableSetupColumn("Kind", ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 220f);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 50f);
        ImGui.TableSetupColumn("Gil", ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("Notes", ImGuiTableColumnFlags.WidthFixed, 380f);
        ImGui.TableHeadersRow();
        foreach (var entry in plugin.Configuration.GilLedger.OrderByDescending(entry => entry.Timestamp).Take(200))
        {
            ImGui.TableNextRow();
            TextCell(entry.Timestamp.ToString("MM-dd HH:mm"));
            TextCell(entry.Kind);
            TextCell(string.IsNullOrWhiteSpace(entry.ItemName) ? "-" : entry.ItemName);
            TextCell(entry.Quantity > 0 ? $"{entry.Quantity:N0}" : "-");
            TextCell($"{entry.GilDelta:N0}");
            TextCell(entry.Notes, entry.Notes);
        }
    }

    private void DrawRetainerSummary()
    {
        if (plugin.Configuration.Retainers.Count == 0)
        {
            ImGui.TextUnformatted("Retainers: open each retainer once to populate names and sale slots.");
            return;
        }

        using var table = ImRaii.Table("RetainerSummary", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Retainer", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("Sale Slots", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Inventory", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Gil", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Last Seen", ImGuiTableColumnFlags.WidthFixed, 120f);
        ImGui.TableHeadersRow();
        foreach (var retainer in plugin.Configuration.Retainers.OrderBy(retainer => retainer.Name))
        {
            ImGui.TableNextRow();
            TextCell(retainer.Name);
            TextCell($"{retainer.OpenSaleSlots:N0}/{retainer.SaleSlotCapacity:N0}");
            TextCell($"{retainer.ItemCount:N0}/175");
            TextCell($"{retainer.Gil:N0}");
            TextCell(retainer.LastSeen.ToString("MM-dd HH:mm"));
        }
    }

    private string DescribeRetainersForEntry(TrackedSaleEntry entry)
    {
        if (entry.RetainerId != 0 || !string.IsNullOrWhiteSpace(entry.RetainerName))
        {
            return string.IsNullOrWhiteSpace(entry.RetainerName) ? $"Retainer {entry.RetainerId:X}" : entry.RetainerName;
        }

        var matching = plugin.Configuration.TrackedSales
            .Where(other =>
                !other.Sold &&
                other.ItemId == entry.ItemId &&
                other.ListingStackSize == entry.ListingStackSize &&
                Math.Round(other.EstimatedUnitPrice, 0) == Math.Round(entry.EstimatedUnitPrice, 0) &&
                !string.IsNullOrWhiteSpace(other.RetainerName))
            .Select(other => other.RetainerName)
            .Distinct()
            .ToArray();
        return matching.Length == 0 ? "-" : string.Join(", ", matching);
    }

    private static IEnumerable<SalesDisplayRow> BuildSalesDisplayRows(IEnumerable<TrackedSaleEntry> entries)
    {
        var rows = new List<SalesDisplayRow>();
        var retainerRows = entries
            .Where(entry => !entry.Sold && entry.Source == "Retainer Scan")
            .GroupBy(entry => new
            {
                entry.ItemId,
                entry.Quality,
                entry.ListingStackSize,
                UnitPrice = Math.Round(entry.EstimatedUnitPrice, 0),
            });
        foreach (var group in retainerRows)
        {
            var grouped = group.ToArray();
            rows.Add(new SalesDisplayRow(
                grouped[0],
                grouped,
                grouped.Sum(entry => entry.Quantity),
                Math.Max(1, grouped[0].ListingStackSize),
                grouped.Sum(entry => Math.Max(1, entry.ListingCount)),
                grouped.Sum(entry => entry.BuyCost),
                grouped[0].EstimatedUnitPrice,
                grouped.Sum(entry => entry.ExpectedRevenue),
                string.Join(", ", grouped.Select(entry => entry.RetainerName).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct())));
        }

        rows.AddRange(entries
            .Where(entry => entry.Sold || entry.Source != "Retainer Scan")
            .Select(entry => new SalesDisplayRow(
                entry,
                [entry],
                entry.Quantity,
                Math.Max(1, entry.ListingStackSize),
                Math.Max(1, entry.ListingCount),
                entry.BuyCost,
                entry.EstimatedUnitPrice,
                entry.ExpectedRevenue,
                string.IsNullOrWhiteSpace(entry.RetainerName) ? "-" : entry.RetainerName)));
        return rows;
    }

    private void DrawSalesGraph(IReadOnlyCollection<TrackedSaleEntry> sold, IReadOnlyCollection<GilLedgerEntry> ledger)
    {
        var days = Enumerable.Range(0, 14)
            .Select(offset => DateTime.Today.AddDays(offset - 13))
            .ToArray();
        var values = days
            .Select(day =>
                sold.Where(entry => entry.SoldAt?.Date == day).Sum(entry => entry.ActualRevenue - entry.BuyCost) +
                ledger.Where(entry => entry.Timestamp.Date == day).Sum(entry => entry.GilDelta))
            .ToArray();
        var max = Math.Max(1m, values.Max());
        ImGui.TextUnformatted("Daily realized profit");
        using var table = ImRaii.Table("SalesProfitBars", values.Length, ImGuiTableFlags.SizingStretchSame);
        if (!table.Success)
        {
            return;
        }

        foreach (var value in values)
        {
            ImGui.TableNextColumn();
            var height = (float)(80m * Math.Max(0m, value) / max);
            ImGui.Dummy(new Vector2(1f, 80f - height));
            ImGui.ProgressBar(1f, new Vector2(-1f, Math.Max(4f, height)), value > 0 ? $"{value:N0}" : string.Empty);
        }
    }

    private void DrawFarmTrackingControls(FarmCandidate candidate)
    {
        var tracker = plugin.FarmTrackingService;
        var isThisLoopTracking = tracker.IsTracking && tracker.ActiveFarmName == candidate.Farm;
        if (!tracker.IsTracking)
        {
            if (ImGui.Button("Start Auto Tracking"))
            {
                tracker.Start(candidate);
                farmStatus = $"Tracking nearby matching enemy deaths and bag gains for {candidate.Farm}.";
            }
        }
        else if (isThisLoopTracking)
        {
            ImGui.TextColored(new Vector4(0.31f, 0.72f, 0.47f, 1f), "Auto tracking active");
            ImGui.SameLine();
            if (ImGui.Button("Stop Tracking and Save"))
            {
                ApplyTrackingObservations(tracker.Stop());
                SaveLearnedRateDrafts(candidate);
                farmStatus = "Saved automatic farm observations. Recalculate to rerank farm loops.";
            }
        }
        else
        {
            ImGui.TextColored(new Vector4(0.92f, 0.73f, 0.25f, 1f), $"Auto tracking {tracker.ActiveFarmName}.");
            ImGui.SameLine();
            if (ImGui.Button("Stop Other Tracking"))
            {
                _ = tracker.Stop();
                farmStatus = "Automatic farm tracking stopped without saving.";
            }
        }

        if (isThisLoopTracking)
        {
            ImGui.TextWrapped("Kills are counted from matching visible enemies that transition to dead while this tracker is on. Drop units are positive bag deltas assigned to the most recent matching tracked kill.");
        }
    }

    private void DrawAlwaysFarmRecordingStatus()
    {
        var tracker = plugin.FarmTrackingService;
        if (!plugin.Configuration.AlwaysRecordFarmDrops)
        {
            return;
        }

        if (!tracker.IsTracking)
        {
            ImGui.TextColored(new Vector4(0.92f, 0.73f, 0.25f, 1f), "Always recording will start after a drop scan discovers farm loops.");
            return;
        }

        ImGui.TextColored(
            tracker.IsPausedByDuty ? new Vector4(0.92f, 0.73f, 0.25f, 1f) : new Vector4(0.31f, 0.72f, 0.47f, 1f),
            tracker.IsPausedByDuty ? "Always recording paused in duty territory." : "Always recording farm observations from scanned loops.");
    }

    private void SeedLearnedRateDrafts(FarmCandidate candidate)
    {
        foreach (var drop in candidate.Detail.Drops)
        {
            _ = GetLearnedRateDraft(drop);
        }
    }

    private LearnedRateDraft GetLearnedRateDraft(FarmDropDetail drop)
    {
        var key = (drop.BNpcNameId, drop.ItemId);
        if (learnedRateDrafts.TryGetValue(key, out var draft))
        {
            return draft;
        }

        var saved = plugin.Configuration.LearnedFarmDropRates
            .LastOrDefault(rate => rate.BNpcNameId == drop.BNpcNameId && rate.ItemId == drop.ItemId);
        draft = saved is null
            ? new LearnedRateDraft(drop.LearnedKills, drop.LearnedUnits)
            : new LearnedRateDraft(saved.Kills, saved.Units);
        learnedRateDrafts[key] = draft;
        return draft;
    }

    private LearnedRateDraft GetDisplayedLearnedRateDraft(FarmDropDetail drop)
    {
        var draft = GetLearnedRateDraft(drop);
        if (!plugin.FarmTrackingService.IsTracking || plugin.FarmTrackingService.ActiveFarmName != selectedFarm)
        {
            return draft;
        }

        var observed = plugin.FarmTrackingService.GetObservation(drop.BNpcNameId, drop.ItemId);
        return observed is null
            ? draft
            : new LearnedRateDraft(draft.Kills + observed.Kills, draft.Units + observed.Units);
    }

    private void ApplyTrackingObservations(IEnumerable<FarmTrackingObservation> observations)
    {
        foreach (var observation in observations)
        {
            var key = (observation.BNpcNameId, observation.ItemId);
            learnedRateDrafts.TryGetValue(key, out var draft);
            learnedRateDrafts[key] = new LearnedRateDraft(
                draft.Kills + observation.Kills,
                draft.Units + observation.Units);
        }
    }

    private void FlushAlwaysFarmObservations(bool force)
    {
        if (!plugin.Configuration.AlwaysRecordFarmDrops || !plugin.FarmTrackingService.IsAlwaysRecording)
        {
            return;
        }

        if (!force && DateTime.UtcNow < nextFarmAutoSave)
        {
            return;
        }

        var observations = plugin.FarmTrackingService.DrainObservations();
        if (observations.Count == 0)
        {
            nextFarmAutoSave = DateTime.UtcNow.AddSeconds(10);
            return;
        }

        MergeLearnedRates(observations);
        plugin.Configuration.Save();
        nextFarmAutoSave = DateTime.UtcNow.AddSeconds(10);
    }

    private void FlushGilLedger()
    {
        var entries = plugin.GilFlowTrackerService.DrainEntries();
        if (!plugin.Configuration.TrackGilFlow || entries.Count == 0)
        {
            return;
        }

        plugin.Configuration.GilLedger.AddRange(entries);
        if (plugin.Configuration.GilLedger.Count > 1000)
        {
            plugin.Configuration.GilLedger = plugin.Configuration.GilLedger
                .OrderByDescending(entry => entry.Timestamp)
                .Take(1000)
                .OrderBy(entry => entry.Timestamp)
                .ToList();
        }

        plugin.Configuration.Save();
    }

    private void ConfigureAlwaysFarmRecording()
    {
        FlushAlwaysFarmObservations(true);
        if (!plugin.Configuration.AlwaysRecordFarmDrops)
        {
            if (plugin.FarmTrackingService.IsAlwaysRecording)
            {
                _ = plugin.FarmTrackingService.Stop();
            }

            return;
        }

        if (farmCandidates.Count > 0)
        {
            plugin.FarmTrackingService.StartAlways(farmCandidates);
        }
    }

    private void MergeLearnedRates(IEnumerable<FarmTrackingObservation> observations)
    {
        foreach (var observation in observations.Where(observation => observation.Kills > 0 || observation.Units > 0))
        {
            var existing = plugin.Configuration.LearnedFarmDropRates
                .LastOrDefault(rate => rate.BNpcNameId == observation.BNpcNameId && rate.ItemId == observation.ItemId);
            if (existing is null)
            {
                plugin.Configuration.LearnedFarmDropRates.Add(new LearnedFarmDropRate
                {
                    BNpcNameId = observation.BNpcNameId,
                    ItemId = observation.ItemId,
                    Kills = observation.Kills,
                    Units = observation.Units,
                });
            }
            else
            {
                existing.Kills += observation.Kills;
                existing.Units += observation.Units;
            }
        }
    }

    private IEnumerable<FlipCandidate> SortFlipCandidates(IEnumerable<FlipCandidate> source)
    {
        return ApplySort(source, flipSortMode, flipSortDescending, candidate => flipSortMode switch
        {
            1 => candidate.NetProfit,
            2 => candidate.RoiPercent,
            3 => candidate.DailySales,
            4 => candidate.BuyPrice,
            5 => candidate.SuggestedStackSize,
            6 => candidate.ItemName,
            _ => candidate.Score,
        });
    }

    private IEnumerable<FlipRoutePlanItem> SortRoutePlan(IEnumerable<FlipRoutePlanItem> source)
    {
        return ApplySort(source, routeSortMode, routeSortDescending, item => routeSortMode switch
        {
            1 => item.ExpectedProfit,
            2 => item.TotalCost <= 0 ? 0m : item.ExpectedProfit / item.TotalCost * 100m,
            3 => item.TotalCost,
            4 => item.ListingCount,
            5 => $"{item.BuyDataCenter}/{item.BuyWorld}",
            _ => item.Priority,
        });
    }

    private IEnumerable<TrackedSaleEntry> SortSales(IEnumerable<TrackedSaleEntry> source)
    {
        return ApplySort(source, salesSortMode, salesSortDescending, entry => salesSortMode switch
        {
            1 => entry.Sold ? entry.ActualRevenue - entry.BuyCost : entry.ExpectedRevenue - entry.BuyCost,
            2 => entry.ExpectedRevenue,
            3 => entry.BuyCost,
            4 => entry.Sold ? 0 : 1,
            5 => entry.ItemName,
            _ => entry.CreatedAt,
        });
    }

    private static IEnumerable<T> ApplySort<T>(IEnumerable<T> source, int _, bool descending, Func<T, object> selector)
    {
        return descending ? source.OrderByDescending(selector) : source.OrderBy(selector);
    }

    private void SaveLearnedRateDrafts(FarmCandidate candidate)
    {
        var keys = candidate.Detail.Drops
            .Select(drop => (drop.BNpcNameId, drop.ItemId))
            .Distinct()
            .ToHashSet();
        plugin.Configuration.LearnedFarmDropRates.RemoveAll(rate => keys.Contains((rate.BNpcNameId, rate.ItemId)));
        foreach (var key in keys)
        {
            if (!learnedRateDrafts.TryGetValue(key, out var draft) || draft.Kills <= 0 || draft.Units < 0)
            {
                continue;
            }

            plugin.Configuration.LearnedFarmDropRates.Add(new LearnedFarmDropRate
            {
                BNpcNameId = key.BNpcNameId,
                ItemId = key.ItemId,
                Kills = draft.Kills,
                Units = draft.Units,
            });
        }

        plugin.Configuration.Save();
    }

    private static void SelectableCell(string value, bool isSelected, string tooltip, Action onSelected)
    {
        ImGui.TableNextColumn();
        if (ImGui.Selectable(value, isSelected, ImGuiSelectableFlags.SpanAllColumns))
        {
            onSelected();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"{value}\n{tooltip}\nSelect to inspect the loop.");
        }
    }

    private static int InputObservationCell(string label, int value)
    {
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputInt(label, ref value, 1, 10))
        {
            value = Math.Max(0, value);
        }

        return value;
    }

    private static void YieldSourceCell(bool isLearned)
    {
        ImGui.TableNextColumn();
        YieldSourceBadge(isLearned);
    }

    private static void YieldSourceBadge(bool isLearned)
    {
        var color = isLearned
            ? new Vector4(0.31f, 0.72f, 0.47f, 1f)
            : new Vector4(0.92f, 0.73f, 0.25f, 1f);
        ImGui.TextColored(color, isLearned ? "Learned" : "Estimated");
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(isLearned
                ? "Uses at least one locally observed drop yield."
                : "Uses estimated yield because no measured drop observation is saved.");
        }
    }

    private static string DescribeCatalogMode(CatalogScanMode mode)
    {
        return mode switch
        {
            CatalogScanMode.BroadSample => "broad sample",
            CatalogScanMode.NewestItems => "newest item",
            CatalogScanMode.OldestItems => "oldest item",
            _ => "selected",
        };
    }

    private static decimal ParseGil(string value, decimal fallback)
    {
        var normalized = value.Replace(",", string.Empty).Trim();
        return decimal.TryParse(normalized, out var parsed) ? Math.Max(0m, parsed) : fallback;
    }

    private static void DrawSortControls(string label, string[] labels, ref int sortMode, ref bool descending)
    {
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(170f);
        ImGui.Combo($"##{label}", ref sortMode, labels, labels.Length);
        ImGui.SameLine();
        ImGui.Checkbox($"Descending##{label}", ref descending);
    }

    private readonly record struct LearnedRateDraft(int Kills, int Units);

    private sealed record SalesDisplayRow(
        TrackedSaleEntry Primary,
        IReadOnlyList<TrackedSaleEntry> Entries,
        int Quantity,
        int StackSize,
        int ListingCount,
        decimal BuyCost,
        decimal EstimatedUnitPrice,
        decimal ExpectedRevenue,
        string Retainers);
}
