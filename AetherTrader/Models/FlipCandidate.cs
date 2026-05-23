namespace AetherTrader.Models;

public sealed record FlipCandidate(
    uint ItemId,
    string ItemName,
    string Quality,
    string BuyRegion,
    string BuyDataCenter,
    string BuyWorld,
    decimal BuyPrice,
    decimal EstimatedSellPrice,
    decimal NetProfit,
    decimal RoiPercent,
    decimal DailySales,
    decimal MaxBuyPrice,
    int SuggestedStackSize,
    decimal Score,
    string BuyDataAge,
    SaleStability Stability,
    ListingDepth Depth)
{
    public FlipCandidate WithValidatedSellEstimate(
        decimal estimatedSellPrice,
        decimal netProfit,
        decimal roiPercent,
        decimal maxBuyPrice,
        int suggestedStackSize,
        decimal score,
        SaleStability stability,
        ListingDepth? depth = null)
    {
        return this with
        {
            EstimatedSellPrice = estimatedSellPrice,
            NetProfit = netProfit,
            RoiPercent = roiPercent,
            MaxBuyPrice = maxBuyPrice,
            SuggestedStackSize = suggestedStackSize,
            Score = score,
            Stability = stability,
            Depth = depth ?? Depth,
        };
    }
}
