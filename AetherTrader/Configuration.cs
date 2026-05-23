using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace AetherTrader;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public string HomeWorld { get; set; } = string.Empty;
    public BuyScope BuyScope { get; set; } = BuyScope.NorthAmerica;
    public int ScanItemLimit { get; set; } = 2400;
    public CatalogScanMode CatalogScanMode { get; set; } = CatalogScanMode.BroadSample;
    public int MinimumProfit { get; set; } = 10000;
    public float MinimumRoiPercent { get; set; } = 25f;
    public float MinimumDailySales { get; set; } = 2f;
    public float TaxRatePercent { get; set; } = 5f;
    public float UndercutBufferPercent { get; set; } = 2f;
    public bool IncludeHighQuality { get; set; }
    public int StabilityCandidateLimit { get; set; } = 120;
    public int HistoryEntriesPerItem { get; set; } = 40;
    public int ListingValidationCount { get; set; } = 40;
    public int MinimumValidatedBuyUnits { get; set; } = 2;
    public int CraftScanRecipeLimit { get; set; } = 1200;
    public int CraftIngredientCandidateLimit { get; set; } = 240;
    public int MinimumCraftProfit { get; set; } = 3000;
    public int CraftIdeaSeed { get; set; }
    public CraftLevelFilterMode CraftLevelFilterMode { get; set; } = CraftLevelFilterMode.CraftableNow;
    public int CarpenterLevel { get; set; } = 1;
    public int BlacksmithLevel { get; set; } = 1;
    public int ArmorerLevel { get; set; } = 1;
    public int GoldsmithLevel { get; set; } = 1;
    public int LeatherworkerLevel { get; set; } = 1;
    public int WeaverLevel { get; set; } = 1;
    public int AlchemistLevel { get; set; } = 1;
    public int CulinarianLevel { get; set; } = 1;
    public int MinerLevel { get; set; } = 1;
    public int BotanistLevel { get; set; } = 1;
    public int FisherLevel { get; set; } = 1;
    public bool AlwaysRecordFarmDrops { get; set; }
    public bool TrackGilFlow { get; set; }
    public bool LimitFlipRoutesByOpenSaleSlots { get; set; }
    public int LiquidGil { get; set; } = 1000000;
    public int RetainerSaleSlotCapacity { get; set; } = 40;
    public int LastScannedRetainerSaleSlotsUsed { get; set; }
    public string LastRetainerScanStatus { get; set; } = string.Empty;
    public List<LearnedFarmDropRate> LearnedFarmDropRates { get; set; } = [];
    public List<TrackedSaleEntry> TrackedSales { get; set; } = [];
    public List<GilLedgerEntry> GilLedger { get; set; } = [];
    public List<RetainerSnapshot> Retainers { get; set; } = [];
    public List<MarketObservation> MarketObservations { get; set; } = [];

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}

[Serializable]
public sealed class LearnedFarmDropRate
{
    public uint BNpcNameId { get; set; }
    public uint ItemId { get; set; }
    public int Kills { get; set; }
    public int Units { get; set; }
}

[Serializable]
public sealed class TrackedSaleEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string Quality { get; set; } = string.Empty;
    public string BuyWorld { get; set; } = string.Empty;
    public string BuyDataCenter { get; set; } = string.Empty;
    public ulong RetainerId { get; set; }
    public string RetainerName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal BuyCost { get; set; }
    public decimal ExpectedRevenue { get; set; }
    public decimal ActualRevenue { get; set; }
    public decimal EstimatedUnitPrice { get; set; }
    public int ListingStackSize { get; set; } = 1;
    public int ListingCount { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? SoldAt { get; set; }
    public bool Sold { get; set; }
    public string Source { get; set; } = string.Empty;
}

[Serializable]
public sealed class RetainerSnapshot
{
    public ulong RetainerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int OpenSaleSlots { get; set; }
    public int SaleSlotCapacity { get; set; } = 20;
    public uint Gil { get; set; }
    public int ItemCount { get; set; }
    public DateTime LastSeen { get; set; } = DateTime.Now;
}

[Serializable]
public sealed class GilLedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Kind { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public int Quantity { get; set; }
    public decimal GilDelta { get; set; }
    public string Notes { get; set; } = string.Empty;
}

[Serializable]
public sealed class MarketObservation
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string Quality { get; set; } = string.Empty;
    public string World { get; set; } = string.Empty;
    public decimal ObservedSellPrice { get; set; }
    public decimal ObservedBuyPrice { get; set; }
    public decimal DailySales { get; set; }
    public decimal NetProfit { get; set; }
    public string Source { get; set; } = string.Empty;
}

public enum BuyScope
{
    NorthAmerica,
    Oceania,
    Both,
}

public enum CatalogScanMode
{
    BroadSample,
    NewestItems,
    OldestItems,
}

public enum CraftLevelFilterMode
{
    CraftableNow,
    WithinFiveLevels,
    AllData,
}
