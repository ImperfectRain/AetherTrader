using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AetherTrader.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly string[] BuyScopeLabels = ["North America", "Oceania", "Both"];
    private static readonly string[] CatalogModeLabels = ["Broad catalog sample", "Newest marketable items", "Oldest marketable items"];
    private static readonly string[] CraftLevelModeLabels = ["Craftable now", "Within 5 levels", "Show all data"];
    private readonly Configuration configuration;

    public ConfigWindow(Plugin plugin) : base("AetherTrader Settings###AetherTraderSettings")
    {
        Size = new Vector2(420, 330);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(380, 310),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        configuration = plugin.Configuration;
    }

    public void Dispose()
    {
    }

    public override void Draw()
    {
        var changed = false;

        var homeWorld = configuration.HomeWorld;
        if (ImGui.InputText("Home sell world", ref homeWorld, 40))
        {
            configuration.HomeWorld = homeWorld.Trim();
            changed = true;
        }

        var buyScope = (int)configuration.BuyScope;
        if (ImGui.Combo("Buy scope", ref buyScope, BuyScopeLabels, BuyScopeLabels.Length))
        {
            configuration.BuyScope = (BuyScope)buyScope;
            changed = true;
        }

        var itemLimit = configuration.ScanItemLimit;
        if (ImGui.InputInt("Item scan cap", ref itemLimit))
        {
            configuration.ScanItemLimit = Math.Clamp(itemLimit, 100, 50000);
            changed = true;
        }

        var catalogMode = (int)configuration.CatalogScanMode;
        if (ImGui.Combo("Catalog coverage", ref catalogMode, CatalogModeLabels, CatalogModeLabels.Length))
        {
            configuration.CatalogScanMode = (CatalogScanMode)catalogMode;
            changed = true;
        }

        var minimumProfit = configuration.MinimumProfit;
        if (ImGui.InputInt("Minimum net profit", ref minimumProfit))
        {
            configuration.MinimumProfit = Math.Max(0, minimumProfit);
            changed = true;
        }

        var craftScanLimit = configuration.CraftScanRecipeLimit;
        if (ImGui.InputInt("Craft recipe scan cap", ref craftScanLimit))
        {
            configuration.CraftScanRecipeLimit = Math.Clamp(craftScanLimit, 100, 8000);
            changed = true;
        }

        var craftIngredientLimit = configuration.CraftIngredientCandidateLimit;
        if (ImGui.InputInt("Craft ingredient price cap", ref craftIngredientLimit))
        {
            configuration.CraftIngredientCandidateLimit = Math.Clamp(craftIngredientLimit, 50, 1000);
            changed = true;
        }

        var minimumCraftProfit = configuration.MinimumCraftProfit;
        if (ImGui.InputInt("Minimum craft profit", ref minimumCraftProfit))
        {
            configuration.MinimumCraftProfit = Math.Max(0, minimumCraftProfit);
            changed = true;
        }

        var craftLevelMode = (int)configuration.CraftLevelFilterMode;
        if (ImGui.Combo("Craft level filter", ref craftLevelMode, CraftLevelModeLabels, CraftLevelModeLabels.Length))
        {
            configuration.CraftLevelFilterMode = (CraftLevelFilterMode)craftLevelMode;
            changed = true;
        }

        if (ImGui.CollapsingHeader("Crafter and gatherer levels", ImGuiTreeNodeFlags.DefaultOpen))
        {
            changed |= DrawLevelInput("Carpenter", value => configuration.CarpenterLevel = value, configuration.CarpenterLevel);
            changed |= DrawLevelInput("Blacksmith", value => configuration.BlacksmithLevel = value, configuration.BlacksmithLevel);
            changed |= DrawLevelInput("Armorer", value => configuration.ArmorerLevel = value, configuration.ArmorerLevel);
            changed |= DrawLevelInput("Goldsmith", value => configuration.GoldsmithLevel = value, configuration.GoldsmithLevel);
            changed |= DrawLevelInput("Leatherworker", value => configuration.LeatherworkerLevel = value, configuration.LeatherworkerLevel);
            changed |= DrawLevelInput("Weaver", value => configuration.WeaverLevel = value, configuration.WeaverLevel);
            changed |= DrawLevelInput("Alchemist", value => configuration.AlchemistLevel = value, configuration.AlchemistLevel);
            changed |= DrawLevelInput("Culinarian", value => configuration.CulinarianLevel = value, configuration.CulinarianLevel);
            ImGui.Separator();
            changed |= DrawLevelInput("Miner", value => configuration.MinerLevel = value, configuration.MinerLevel);
            changed |= DrawLevelInput("Botanist", value => configuration.BotanistLevel = value, configuration.BotanistLevel);
            changed |= DrawLevelInput("Fisher", value => configuration.FisherLevel = value, configuration.FisherLevel);
        }

        var liquidGil = configuration.LiquidGil;
        if (ImGui.InputInt("Liquid gil budget", ref liquidGil, 10000, 100000))
        {
            configuration.LiquidGil = Math.Max(0, liquidGil);
            changed = true;
        }

        var retainerSaleSlots = configuration.RetainerSaleSlotCapacity;
        if (ImGui.InputInt("Retainer sale slots", ref retainerSaleSlots, 20, 20))
        {
            configuration.RetainerSaleSlotCapacity = Math.Clamp(retainerSaleSlots, 0, 200);
            changed = true;
        }

        var minimumRoi = configuration.MinimumRoiPercent;
        if (ImGui.InputFloat("Minimum ROI percent", ref minimumRoi, 1f, 5f, "%.1f"))
        {
            configuration.MinimumRoiPercent = Math.Max(0f, minimumRoi);
            changed = true;
        }

        var minimumDailySales = configuration.MinimumDailySales;
        if (ImGui.InputFloat("Minimum daily sales", ref minimumDailySales, 0.5f, 2f, "%.1f"))
        {
            configuration.MinimumDailySales = Math.Max(0f, minimumDailySales);
            changed = true;
        }

        var taxRate = configuration.TaxRatePercent;
        if (ImGui.InputFloat("Tax percent", ref taxRate, 0.5f, 1f, "%.1f"))
        {
            configuration.TaxRatePercent = Math.Clamp(taxRate, 0f, 20f);
            changed = true;
        }

        var undercutBuffer = configuration.UndercutBufferPercent;
        if (ImGui.InputFloat("Undercut buffer percent", ref undercutBuffer, 0.5f, 1f, "%.1f"))
        {
            configuration.UndercutBufferPercent = Math.Clamp(undercutBuffer, 0f, 50f);
            changed = true;
        }

        var includeHighQuality = configuration.IncludeHighQuality;
        if (ImGui.Checkbox("Include HQ items", ref includeHighQuality))
        {
            configuration.IncludeHighQuality = includeHighQuality;
            changed = true;
        }

        var alwaysRecordFarmDrops = configuration.AlwaysRecordFarmDrops;
        if (ImGui.Checkbox("Always record farm observations", ref alwaysRecordFarmDrops))
        {
            configuration.AlwaysRecordFarmDrops = alwaysRecordFarmDrops;
            changed = true;
        }

        var trackGilFlow = configuration.TrackGilFlow;
        if (ImGui.Checkbox("Track gil inflow/outflow", ref trackGilFlow))
        {
            configuration.TrackGilFlow = trackGilFlow;
            changed = true;
        }

        ImGui.Spacing();
        ImGui.TextWrapped("Broad sampling spreads the scan cap across marketable items instead of only low item IDs. Use newest items for current-expansion cosmetics and gear.");
        ImGui.TextWrapped("Top leads are re-priced from recent home-world sale history and the live home listing floor. Stable Sell uses the lower conservative price.");
        ImGui.TextWrapped("Depth suppresses thin buy floors, live home-floor contradictions, heavy home competition, and volatile or thin sale histories.");
        ImGui.TextWrapped("Always farm recording uses the latest scanned monster-drop loops and pauses in duty territories.");
        ImGui.TextWrapped("Gil flow tracking records total gil deltas and tries to label item gains paired with spending as purchases.");
        ImGui.TextWrapped("Craft level filtering uses your configured crafter levels. Gatherer levels are saved for source-planning and future gathered-material filtering.");

        if (changed)
        {
            configuration.Save();
        }
    }

    private static bool DrawLevelInput(string label, Action<int> setValue, int current)
    {
        var value = current;
        if (!ImGui.InputInt($"{label} level", ref value, 1, 5))
        {
            return false;
        }

        setValue(Math.Clamp(value, 0, 100));
        return true;
    }
}
