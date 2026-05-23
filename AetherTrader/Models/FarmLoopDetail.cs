using System.Collections.Generic;

namespace AetherTrader.Models;

public sealed record FarmLoopDetail(
    uint TerritoryTypeId,
    IReadOnlyList<FarmEnemyDetail> Enemies,
    IReadOnlyList<FarmDropDetail> Drops);

public sealed record FarmEnemyDetail(
    uint BNpcNameId,
    string Name,
    int SpawnCount,
    IReadOnlyList<FarmDropDetail> Drops);

public sealed record FarmDropDetail(
    uint BNpcNameId,
    uint ItemId,
    string EnemyName,
    string ItemName,
    decimal SellPrice,
    decimal DailySales,
    decimal YieldPercent,
    bool IsLearned,
    int LearnedKills,
    int LearnedUnits);
