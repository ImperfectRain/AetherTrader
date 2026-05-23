namespace AetherTrader.Models;

public sealed record ListingDepth(
    string Risk,
    decimal BuyableUnits,
    decimal SuggestedUnits,
    decimal CheapBuyListings,
    decimal HomeUnitsBelowSell,
    decimal HomeFloorPrice,
    decimal HomeFloorToSellPercent,
    string Summary)
{
    public static ListingDepth Pending { get; } = new(
        "Unchecked",
        0m,
        0m,
        0m,
        0m,
        0m,
        0m,
        "Current listing depth has not been validated.");
}
