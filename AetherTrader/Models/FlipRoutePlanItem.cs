namespace AetherTrader.Models;

public sealed record FlipRoutePlanItem(
    uint ItemId,
    string ItemName,
    string Quality,
    string BuyDataCenter,
    string BuyWorld,
    int Quantity,
    int ListingStackSize,
    int ListingCount,
    decimal BuyPrice,
    decimal SellEstimate,
    decimal TotalCost,
    decimal ExpectedRevenue,
    decimal ExpectedProfit,
    decimal Priority,
    string Reason);
