using System.Collections.Generic;

namespace AetherTrader.Models;

public sealed record CraftCandidate(
    uint ItemId,
    string ItemName,
    string Craft,
    int RequiredLevel,
    int PlayerLevel,
    bool IsCraftable,
    string Goal,
    decimal ResultQuantity,
    decimal SellPrice,
    decimal NetSellValue,
    decimal BoughtMaterialCost,
    decimal BoughtProfit,
    decimal SelfSourcedProfit,
    decimal RoiPercent,
    decimal DailySales,
    decimal Score,
    IReadOnlyList<string> Ingredients);
