namespace AetherTrader.Models;

public sealed record SaleStability(
    string Label,
    decimal ConservativePrice,
    decimal MedianPrice,
    decimal PriceSpreadPercent,
    int SaleCount,
    decimal QuantitySold,
    string PriceAge,
    string Summary)
{
    public static SaleStability Pending { get; } = new(
        "Aggregate only",
        0m,
        0m,
        0m,
        0,
        0m,
        "Unknown",
        "Not validated against home-world sale history yet.");
}
