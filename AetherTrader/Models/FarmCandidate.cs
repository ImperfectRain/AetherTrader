namespace AetherTrader.Models;

public sealed record FarmCandidate(
    string Farm,
    string Enemy,
    string Zone,
    string DropName,
    uint DropItemId,
    decimal SellPrice,
    decimal DailySales,
    decimal DropChancePercent,
    decimal KillsPerHour,
    decimal GilPerKill,
    decimal GilPerHour,
    decimal Score,
    string Notes,
    bool UsesLearnedRates,
    FarmLoopDetail Detail);
