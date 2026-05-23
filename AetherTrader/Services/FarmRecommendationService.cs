using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using LuminaSupplemental.Excel.Model;
using LuminaSupplemental.Excel.Services;

namespace AetherTrader.Services;

public sealed class FarmRecommendationService
{
    private const int BatchSize = 100;
    private const float ClusterSize = 90f;
    private const decimal LearnedRatePriorKills = 20m;
    private readonly UniversalisClient universalisClient;
    private readonly ItemCatalog itemCatalog;
    private readonly IDataManager dataManager;
    private IReadOnlyList<MobDrop>? mobDrops;
    private IReadOnlyList<MobSpawnPosition>? mobSpawns;

    public FarmRecommendationService(UniversalisClient universalisClient, ItemCatalog itemCatalog, IDataManager dataManager)
    {
        this.universalisClient = universalisClient;
        this.itemCatalog = itemCatalog;
        this.dataManager = dataManager;
    }

    public async Task<RecommendationScanResult<FarmCandidate>> ScanAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.HomeWorld))
        {
            throw new InvalidOperationException("Set a home sell world before scanning farm loops.");
        }

        LoadSupplementalData();
        var dropsByNpc = mobDrops!
            .Where(drop => drop.ItemId > 0 && drop.BNpcNameId > 0)
            .GroupBy(drop => drop.BNpcNameId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var pricedItemIds = dropsByNpc.Values.SelectMany(drops => drops.Select(drop => drop.ItemId)).Distinct().ToArray();
        var markets = await GetAggregatesAsync(configuration.HomeWorld, pricedItemIds, cancellationToken);
        var valuedDrops = BuildValuedDrops(dropsByNpc, markets, configuration);
        var spawns = mobSpawns!
            .Where(spawn => spawn.TerritoryTypeId > 0 && valuedDrops.ContainsKey(spawn.BNpcNameId))
            .ToArray();
        var clusters = spawns
            .GroupBy(spawn => new LoopCell(
                spawn.TerritoryTypeId,
                (int)MathF.Floor(spawn.Position.X / ClusterSize),
                (int)MathF.Floor(spawn.Position.Z / ClusterSize)))
            .Where(group => group.Count() >= 2)
            .ToArray();
        var candidates = new List<FarmCandidate>();

        foreach (var cluster in clusters)
        {
            var weightedPotential = 0m;
            var learnedPotential = 0m;
            var weightedVelocity = 0m;
            var spawnCount = 0;
            var enemies = new HashSet<string>();
            var drops = new Dictionary<uint, ValuedDrop>();
            var enemyDetails = new List<FarmEnemyDetail>();
            var detailDrops = new List<FarmDropDetail>();
            var usesLearnedRates = false;
            foreach (var spawnGroup in cluster.GroupBy(spawn => spawn.BNpcNameId))
            {
                if (!valuedDrops.TryGetValue(spawnGroup.Key, out var mobValue))
                {
                    continue;
                }

                var localCount = spawnGroup.Count();
                spawnCount += localCount;
                weightedPotential += mobValue.GilPerKill * localCount;
                learnedPotential += mobValue.Drops
                    .Where(drop => drop.IsLearned)
                    .Sum(drop => drop.NetPrice * drop.YieldPercent / 100m) * localCount;
                weightedVelocity += mobValue.AverageVelocity * localCount;
                enemies.Add(mobValue.EnemyName);
                enemyDetails.Add(new FarmEnemyDetail(
                    spawnGroup.Key,
                    mobValue.EnemyName,
                    localCount,
                    mobValue.Drops.Select(drop => drop.ToDetail(spawnGroup.Key, mobValue.EnemyName)).ToArray()));
                foreach (var drop in mobValue.Drops)
                {
                    drops.TryAdd(drop.ItemId, drop);
                    detailDrops.Add(drop.ToDetail(spawnGroup.Key, mobValue.EnemyName));
                    usesLearnedRates |= drop.IsLearned;
                }
            }

            if (spawnCount == 0 || drops.Count == 0)
            {
                continue;
            }

            var gilPerKill = weightedPotential / spawnCount;
            var killsPerHour = Math.Min(420m, 150m + spawnCount * 12m + Math.Max(0, enemies.Count - 1) * 18m);
            var gilPerHour = gilPerKill * killsPerHour;
            var velocity = weightedVelocity / spawnCount;
            var sellPrice = drops.Values.OrderByDescending(drop => drop.NetPrice).First().SellPrice;
            var topDrops = drops.Values.OrderByDescending(drop => drop.NetPrice).Take(4).ToArray();
            var territoryName = GetTerritoryName(cluster.Key.TerritoryTypeId);
            var enemyLabel = string.Join(", ", enemies.OrderBy(name => name).Take(4));
            var dropLabel = string.Join(", ", topDrops.Select(drop => drop.ItemName));
            var densityMultiplier = 1m + Math.Min(enemies.Count - 1, 4) * 0.12m + Math.Min(drops.Count - 1, 6) * 0.05m;
            var learnedShare = weightedPotential <= 0 ? 0m : Math.Clamp(learnedPotential / weightedPotential, 0m, 1m);
            var yieldConfidence = 0.65m + learnedShare * 0.35m;
            var score = Math.Round(gilPerHour * densityMultiplier * yieldConfidence * (0.55m + Math.Min(velocity, 80m) / 160m), 0);
            candidates.Add(new FarmCandidate(
                $"{territoryName} cluster {cluster.Key.X}:{cluster.Key.Z}",
                enemyLabel,
                territoryName,
                dropLabel,
                topDrops[0].ItemId,
                sellPrice,
                velocity,
                topDrops.Average(drop => drop.YieldPercent),
                killsPerHour,
                gilPerKill,
                gilPerHour,
                score,
                $"{spawnCount} known nearby spawns, {enemies.Count} enemy types, {drops.Count} sellable known drops. {(usesLearnedRates ? "At least one drop uses local learned yield." : "All yields are conservative estimates.")}",
                usesLearnedRates,
                new FarmLoopDetail(cluster.Key.TerritoryTypeId, enemyDetails.OrderByDescending(enemy => enemy.SpawnCount).ToArray(), detailDrops)));
        }

        return new RecommendationScanResult<FarmCandidate>(
            candidates
                .Where(candidate => candidate.GilPerHour > 0)
                .OrderByDescending(candidate => candidate.Score)
                .ThenByDescending(candidate => candidate.GilPerHour)
                .Take(200)
                .ToArray(),
            clusters.Length);
    }

    private void LoadSupplementalData()
    {
        mobDrops ??= CsvLoader.LoadResource<MobDrop>(
            CsvLoader.MobDropResourceName,
            true,
            out _,
            out _,
            dataManager.GameData,
            dataManager.GameData.Options.DefaultExcelLanguage);
        mobSpawns ??= CsvLoader.LoadResource<MobSpawnPosition>(
            CsvLoader.MobSpawnResourceName,
            true,
            out _,
            out _,
            dataManager.GameData,
            dataManager.GameData.Options.DefaultExcelLanguage);
    }

    private Dictionary<uint, MobValue> BuildValuedDrops(
        IReadOnlyDictionary<uint, MobDrop[]> dropsByNpc,
        IReadOnlyDictionary<uint, AggregatedMarketItem> markets,
        Configuration configuration)
    {
        var learnedRates = configuration.LearnedFarmDropRates
            .Where(rate => rate.Kills > 0)
            .GroupBy(rate => (rate.BNpcNameId, rate.ItemId))
            .ToDictionary(group => group.Key, group => group.Last());
        var mobs = new Dictionary<uint, MobValue>();
        foreach (var npcDrops in dropsByNpc)
        {
            var valued = npcDrops.Value
                .Select(drop => BuildValuedDrop(drop.ItemId, markets, configuration))
                .Where(drop => drop is not null)
                .Cast<ValuedDrop>()
                .GroupBy(drop => drop.ItemId)
                .Select(group => group.First())
                .ToArray();
            if (valued.Length == 0)
            {
                continue;
            }

            var enemyName = npcDrops.Value[0].BNpcName.Value.Singular.ToString();
            var defaultYield = Math.Clamp(40m / valued.Length, 8m, 25m);
            var rateAwareDrops = valued
                .Select(drop =>
                {
                    if (learnedRates.TryGetValue((npcDrops.Key, drop.ItemId), out var learned))
                    {
                        var smoothedYield = ((learned.Units + (defaultYield / 100m * LearnedRatePriorKills)) /
                                             (learned.Kills + LearnedRatePriorKills)) * 100m;
                        return drop with
                        {
                            YieldPercent = Math.Clamp(smoothedYield, 0m, 400m),
                            IsLearned = true,
                            LearnedKills = learned.Kills,
                            LearnedUnits = learned.Units,
                        };
                    }

                    return drop with { YieldPercent = defaultYield };
                })
                .ToArray();
            var gilPerKill = rateAwareDrops.Sum(drop => drop.NetPrice * drop.YieldPercent / 100m);
            mobs[npcDrops.Key] = new MobValue(
                string.IsNullOrWhiteSpace(enemyName) ? $"Enemy {npcDrops.Key}" : enemyName,
                rateAwareDrops,
                gilPerKill,
                rateAwareDrops.Average(drop => drop.DailySales));
        }

        return mobs;
    }

    private ValuedDrop? BuildValuedDrop(uint itemId, IReadOnlyDictionary<uint, AggregatedMarketItem> markets, Configuration configuration)
    {
        if (!markets.TryGetValue(itemId, out var market))
        {
            return null;
        }

        var sellPrice = market.NormalQuality?.AverageSalePrice?.World?.Price
                        ?? market.NormalQuality?.MedianListing?.World?.Price
                        ?? 0m;
        var dailySales = market.NormalQuality?.DailySaleVelocity?.World?.Quantity ?? 0m;
        if (sellPrice <= 0 || dailySales < (decimal)configuration.MinimumDailySales)
        {
            return null;
        }

        var netPrice = sellPrice * (1m - ((decimal)configuration.UndercutBufferPercent / 100m)) *
                       (1m - ((decimal)configuration.TaxRatePercent / 100m));
        return new ValuedDrop(itemId, itemCatalog.GetName(itemId), sellPrice, netPrice, dailySales, 0m, false, 0, 0);
    }

    private async Task<Dictionary<uint, AggregatedMarketItem>> GetAggregatesAsync(string scope, IReadOnlyCollection<uint> itemIds, CancellationToken cancellationToken)
    {
        var aggregates = new Dictionary<uint, AggregatedMarketItem>();
        foreach (var batch in itemIds.Chunk(BatchSize))
        {
            var response = await universalisClient.GetAggregatedAsync(scope, batch, cancellationToken);
            foreach (var item in response.Results)
            {
                aggregates.TryAdd(item.ItemId, item);
            }
        }

        return aggregates;
    }

    private string GetTerritoryName(uint territoryId)
    {
        var sheet = dataManager.GetExcelSheet<TerritoryType>();
        return sheet.TryGetRow(territoryId, out var territory) && !territory.PlaceName.Value.Name.IsEmpty
            ? territory.PlaceName.Value.Name.ToString()
            : $"Territory {territoryId}";
    }

    private sealed record MobValue(string EnemyName, IReadOnlyList<ValuedDrop> Drops, decimal GilPerKill, decimal AverageVelocity);

    private sealed record ValuedDrop(
        uint ItemId,
        string ItemName,
        decimal SellPrice,
        decimal NetPrice,
        decimal DailySales,
        decimal YieldPercent,
        bool IsLearned,
        int LearnedKills,
        int LearnedUnits)
    {
        public FarmDropDetail ToDetail(uint bNpcNameId, string enemyName)
        {
            return new FarmDropDetail(bNpcNameId, ItemId, enemyName, ItemName, SellPrice, DailySales, YieldPercent, IsLearned, LearnedKills, LearnedUnits);
        }
    }

    private sealed record LoopCell(uint TerritoryTypeId, int X, int Z);
}
