using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class FlipScanService
{
    private const int UniversalisBatchSize = 100;
    private static readonly TimeSpan MaximumListingAge = TimeSpan.FromHours(12);
    private readonly UniversalisClient universalisClient;
    private readonly ItemCatalog itemCatalog;

    public FlipScanService(UniversalisClient universalisClient, ItemCatalog itemCatalog)
    {
        this.universalisClient = universalisClient;
        this.itemCatalog = itemCatalog;
    }

    public async Task<FlipScanResult> ScanAsync(
        Configuration configuration,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.HomeWorld))
        {
            throw new InvalidOperationException("Set a home sell world before scanning.");
        }

        progress?.Report(new ScanProgress(0, 0, "Loading marketable item and world reference data."));
        var marketableItemsTask = universalisClient.GetMarketableItemsAsync(cancellationToken);
        var worldsTask = universalisClient.GetWorldsAsync(cancellationToken);
        var dataCentersTask = universalisClient.GetDataCentersAsync(cancellationToken);
        await Task.WhenAll(marketableItemsTask, worldsTask, dataCentersTask);

        var itemIds = SelectItems(marketableItemsTask.Result, configuration);
        var worldNames = worldsTask.Result.ToDictionary(world => world.Id, world => world.Name);
        var dataCenters = dataCentersTask.Result
            .SelectMany(dataCenter => dataCenter.Worlds.Select(worldId => new { WorldId = worldId, dataCenter.Name }))
            .ToDictionary(entry => entry.WorldId, entry => entry.Name);
        var batches = itemIds.Chunk(UniversalisBatchSize).ToArray();
        var buyScopes = GetBuyScopes(configuration.BuyScope);
        var candidates = new List<FlipCandidate>();

        for (var index = 0; index < batches.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress(index, batches.Length, "Screening cached aggregate prices."));

            var batch = batches[index];
            var homeTask = universalisClient.GetAggregatedAsync(configuration.HomeWorld, batch, cancellationToken);
            var buyTasks = buyScopes
                .Select(scope => universalisClient.GetAggregatedAsync(scope, batch, cancellationToken))
                .ToArray();

            await Task.WhenAll(buyTasks.Prepend(homeTask));

            var homeItems = homeTask.Result.Results.ToDictionary(item => item.ItemId);
            foreach (var buyScope in buyScopes.Zip(buyTasks))
            {
                AddCandidates(
                    candidates,
                    configuration,
                    buyScope.First,
                    buyScope.Second.Result.Results,
                    homeItems,
                    worldNames,
                    dataCenters);
            }
        }

        progress?.Report(new ScanProgress(batches.Length, batches.Length, "Ranking aggregate flip leads."));
        var rankedCandidates = candidates
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.NetProfit)
            .Take(configuration.StabilityCandidateLimit)
            .ToArray();

        progress?.Report(new ScanProgress(batches.Length, batches.Length, "Checking home-world sale stability and live listing depth."));
        var validatedCandidates = await ValidateCandidatesAsync(rankedCandidates, configuration, dataCenters, cancellationToken);
        var filteredCandidates = validatedCandidates
            .Where(candidate =>
                candidate.NetProfit >= configuration.MinimumProfit &&
                candidate.RoiPercent >= (decimal)configuration.MinimumRoiPercent &&
                candidate.Stability.Label is "Stable" or "Mixed" &&
                candidate.Depth.Risk is "Strong" or "Watch")
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.NetProfit)
            .Take(200)
            .ToArray();

        return new FlipScanResult(filteredCandidates, itemIds.Length, candidates.Count, configuration.CatalogScanMode);
    }

    private void AddCandidates(
        ICollection<FlipCandidate> candidates,
        Configuration configuration,
        string buyRegion,
        IEnumerable<AggregatedMarketItem> buyItems,
        IReadOnlyDictionary<uint, AggregatedMarketItem> homeItems,
        IReadOnlyDictionary<uint, string> worldNames,
        IReadOnlyDictionary<uint, string> dataCenters)
    {
        foreach (var buyItem in buyItems)
        {
            if (!homeItems.TryGetValue(buyItem.ItemId, out var homeItem))
            {
                continue;
            }

            AddQualityCandidate(candidates, configuration, buyRegion, buyItem, homeItem, worldNames, dataCenters, "NQ", buyItem.NormalQuality, homeItem.NormalQuality);
            if (configuration.IncludeHighQuality)
            {
                AddQualityCandidate(candidates, configuration, buyRegion, buyItem, homeItem, worldNames, dataCenters, "HQ", buyItem.HighQuality, homeItem.HighQuality);
            }
        }
    }

    private void AddQualityCandidate(
        ICollection<FlipCandidate> candidates,
        Configuration configuration,
        string buyRegion,
        AggregatedMarketItem buyItem,
        AggregatedMarketItem homeItem,
        IReadOnlyDictionary<uint, string> worldNames,
        IReadOnlyDictionary<uint, string> dataCenters,
        string quality,
        QualityMarketAggregate? buyQuality,
        QualityMarketAggregate? homeQuality)
    {
        var buyMetric = buyQuality?.MinListing?.Region;
        var sellEstimate = homeQuality?.AverageSalePrice?.World?.Price
            ?? homeQuality?.MedianListing?.World?.Price
            ?? 0m;
        var dailySales = homeQuality?.DailySaleVelocity?.World?.Quantity ?? 0m;

        if (buyMetric is null || buyMetric.Price <= 0 || sellEstimate <= 0 || dailySales < (decimal)configuration.MinimumDailySales)
        {
            return;
        }

        var netSellPrice = EstimateNetSellPrice(sellEstimate, configuration);
        var netProfit = netSellPrice - buyMetric.Price;
        var roi = netProfit / buyMetric.Price * 100m;
        if (netProfit < configuration.MinimumProfit || roi < (decimal)configuration.MinimumRoiPercent)
        {
            return;
        }

        var buyWorld = ResolveWorldName(buyMetric.WorldId, worldNames);
        var buyDataCenter = ResolveDataCenterName(buyMetric.WorldId, dataCenters);
        var buyDataAge = DescribeAge(FindUploadTime(buyItem, buyMetric.WorldId));
        var maxBuyPrice = Math.Max(0m, Math.Floor(netSellPrice - configuration.MinimumProfit));
        var score = Score(netProfit, roi, dailySales);

        candidates.Add(new FlipCandidate(
            buyItem.ItemId,
            itemCatalog.GetName(buyItem.ItemId),
            quality,
            buyRegion,
            buyDataCenter,
            buyWorld,
            buyMetric.Price,
            sellEstimate,
            netProfit,
            roi,
            dailySales,
            maxBuyPrice,
            1,
            score,
            buyDataAge,
            SaleStability.Pending,
            ListingDepth.Pending));
    }

    private async Task<FlipCandidate[]> ValidateCandidatesAsync(
        IReadOnlyCollection<FlipCandidate> candidates,
        Configuration configuration,
        IReadOnlyDictionary<uint, string> dataCenters,
        CancellationToken cancellationToken)
    {
        using var throttle = new SemaphoreSlim(4);
        var historyTasks = candidates
            .Select(async candidate =>
            {
                await throttle.WaitAsync(cancellationToken);
                try
                {
                    return await ValidateCandidateAsync(candidate, configuration, dataCenters, cancellationToken);
                }
                finally
                {
                    throttle.Release();
                }
            })
            .ToArray();

        return await Task.WhenAll(historyTasks);
    }

    private async Task<FlipCandidate> ValidateCandidateAsync(
        FlipCandidate candidate,
        Configuration configuration,
        IReadOnlyDictionary<uint, string> dataCenters,
        CancellationToken cancellationToken)
    {
        try
        {
            var history = await universalisClient.GetHistoryAsync(
                configuration.HomeWorld,
                candidate.ItemId,
                configuration.HistoryEntriesPerItem,
                cancellationToken);
            var qualitySales = history.Entries
                .Where(entry => entry.HighQuality == (candidate.Quality == "HQ") && entry.PricePerUnit > 0)
                .OrderBy(entry => entry.PricePerUnit)
                .ToArray();

            if (qualitySales.Length < 6)
            {
                return candidate.WithValidatedSellEstimate(
                    candidate.EstimatedSellPrice,
                    candidate.NetProfit,
                    candidate.RoiPercent,
                    candidate.MaxBuyPrice,
                    1,
                    candidate.Score * 0.25m,
                    BuildThinHistory(candidate, qualitySales));
            }

            var conservativePrice = Percentile(qualitySales.Select(entry => entry.PricePerUnit).ToArray(), 0.25m);
            var medianPrice = Percentile(qualitySales.Select(entry => entry.PricePerUnit).ToArray(), 0.50m);
            var lowPrice = qualitySales[0].PricePerUnit;
            var highPrice = qualitySales[^1].PricePerUnit;
            var spread = medianPrice <= 0 ? 0m : (highPrice - lowPrice) / medianPrice * 100m;
            var span = DescribeSpan(qualitySales);
            var stableSellEstimate = Math.Min(candidate.EstimatedSellPrice, conservativePrice);
            var suggestedStackSize = RecommendStackSize(qualitySales);
            var netSellPrice = EstimateNetSellPrice(stableSellEstimate, configuration);
            var netProfit = netSellPrice - candidate.BuyPrice;
            var roi = candidate.BuyPrice <= 0 ? 0m : netProfit / candidate.BuyPrice * 100m;
            var maxBuyPrice = Math.Max(0m, Math.Floor(netSellPrice - configuration.MinimumProfit));
            var stability = new SaleStability(
                spread <= 55m ? "Stable" : spread <= 110m ? "Mixed" : "Volatile",
                conservativePrice,
                medianPrice,
                spread,
                qualitySales.Length,
                qualitySales.Sum(entry => entry.Quantity),
                span,
                $"{qualitySales.Length} {candidate.Quality} sales across {span}; recent prices {lowPrice:N0}-{highPrice:N0}, median {medianPrice:N0}.");
            var stabilityMultiplier = spread switch
            {
                <= 55m => 1m,
                <= 110m => 0.62m,
                _ => 0.08m,
            };

            var stabilityValidated = candidate.WithValidatedSellEstimate(
                stableSellEstimate,
                netProfit,
                roi,
                maxBuyPrice,
                suggestedStackSize,
                Score(netProfit, roi, candidate.DailySales, qualitySales.Length, qualitySales.Sum(entry => entry.Quantity)) * stabilityMultiplier,
                stability);
            return await ValidateListingDepthAsync(stabilityValidated, configuration, dataCenters, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Plugin.Log.Warning(exception, "Could not load sale history for {ItemId}.", candidate.ItemId);
            return candidate.WithValidatedSellEstimate(
                candidate.EstimatedSellPrice,
                candidate.NetProfit,
                candidate.RoiPercent,
                candidate.MaxBuyPrice,
                candidate.SuggestedStackSize,
                candidate.Score * 0.25m,
                SaleStability.Pending with { Label = "History failed", Summary = "Home-world sale history could not be loaded." });
        }
    }

    private async Task<FlipCandidate> ValidateListingDepthAsync(
        FlipCandidate candidate,
        Configuration configuration,
        IReadOnlyDictionary<uint, string> dataCenters,
        CancellationToken cancellationToken)
    {
        var buyTask = universalisClient.GetCurrentListingsAsync(
            candidate.BuyRegion,
            candidate.ItemId,
            configuration.ListingValidationCount,
            cancellationToken);
        var homeTask = universalisClient.GetCurrentListingsAsync(
            configuration.HomeWorld,
            candidate.ItemId,
            configuration.ListingValidationCount,
            cancellationToken);

        await Task.WhenAll(buyTask, homeTask);

        var highQuality = candidate.Quality == "HQ";
        var buyListings = buyTask.Result.Listings
            .Where(listing => listing.HighQuality == highQuality && listing.PricePerUnit > 0 && IsFreshListing(listing))
            .OrderBy(listing => listing.PricePerUnit)
            .ToArray();
        var homeListings = homeTask.Result.Listings
            .Where(listing => listing.HighQuality == highQuality && listing.PricePerUnit > 0 && IsFreshListing(listing))
            .OrderBy(listing => listing.PricePerUnit)
            .ToArray();

        if (buyListings.Length == 0 || homeListings.Length == 0)
        {
            return candidate.WithValidatedSellEstimate(
                candidate.EstimatedSellPrice,
                candidate.NetProfit,
                candidate.RoiPercent,
                candidate.MaxBuyPrice,
                candidate.SuggestedStackSize,
                0m,
                candidate.Stability,
                ListingDepth.Pending with { Risk = "No depth", Summary = "Current buy or home listings were not available." });
        }

        var homeFloor = homeListings[0].PricePerUnit;
        var executableSellEstimate = Math.Min(candidate.EstimatedSellPrice, homeFloor);
        var netSellPrice = EstimateNetSellPrice(executableSellEstimate, configuration);
        var maxProfitableBuy = Math.Max(0m, netSellPrice - configuration.MinimumProfit);
        var buyableListings = buyListings
            .Where(listing => listing.PricePerUnit <= Math.Min(candidate.MaxBuyPrice, maxProfitableBuy))
            .ToArray();
        var buyableUnits = buyableListings.Sum(listing => listing.Quantity);
        var homeUnitsBelowSell = homeListings
            .Where(listing => listing.PricePerUnit <= executableSellEstimate)
            .Sum(listing => listing.Quantity);
        var sellFloorRatio = candidate.EstimatedSellPrice <= 0 ? 0m : homeFloor / candidate.EstimatedSellPrice * 100m;
        var demandUnits = Math.Max(1m, Math.Min(candidate.Stability.QuantitySold, candidate.DailySales * 2m));
        var suggestedUnits = Math.Min(buyableUnits, demandUnits);
        var liveBuyPrice = buyableListings.Length == 0 ? candidate.BuyPrice : WeightedBuyPrice(buyableListings, suggestedUnits);
        var refreshedNetProfit = netSellPrice - liveBuyPrice;
        var refreshedRoi = liveBuyPrice <= 0 ? 0m : refreshedNetProfit / liveBuyPrice * 100m;
        var priceCliff = buyListings.Length > 1 && buyListings[1].PricePerUnit > buyListings[0].PricePerUnit * 2m;
        var lowBuyDepth = buyableUnits < configuration.MinimumValidatedBuyUnits || suggestedUnits < 1m;
        var homeContradictsHistory = sellFloorRatio < 70m;
        var overloadedHomeCompetition = homeUnitsBelowSell > Math.Max(3m, candidate.DailySales * 3m);
        var singleCheapListing = buyableListings.Length < 2;
        var risk = lowBuyDepth || homeContradictsHistory
            ? "Reject"
            : singleCheapListing || priceCliff || overloadedHomeCompetition || candidate.Stability.Label == "Mixed"
                ? "Watch"
                : "Strong";
        var riskMultiplier = risk switch
        {
            "Strong" => 1m,
            "Watch" => 0.42m,
            _ => 0m,
        };
        var competitionMultiplier = 1m / (1m + Math.Min(homeUnitsBelowSell / Math.Max(1m, candidate.DailySales), 6m) * 0.18m);
        var depth = new ListingDepth(
            risk,
            buyableUnits,
            suggestedUnits,
            buyableListings.Length,
            homeUnitsBelowSell,
            homeFloor,
            sellFloorRatio,
            $"{buyableUnits:N0} buyable units in {buyableListings.Length} live cheap listings; suggest {suggestedUnits:N0}. Home floor {homeFloor:N0} with {homeUnitsBelowSell:N0} units at or below executable sell.");
        var liveBuyCandidate = buyableListings.FirstOrDefault();
        var liveBuyWorld = liveBuyCandidate?.WorldName ?? candidate.BuyWorld;
        var liveBuyDataCenter = ResolveDataCenterName(liveBuyCandidate?.WorldId, dataCenters);

        return candidate.WithValidatedSellEstimate(
            executableSellEstimate,
            refreshedNetProfit,
            refreshedRoi,
            Math.Max(0m, Math.Floor(maxProfitableBuy)),
            candidate.SuggestedStackSize,
            Score(refreshedNetProfit, refreshedRoi, candidate.DailySales, candidate.Stability.SaleCount, candidate.Stability.QuantitySold) * riskMultiplier * competitionMultiplier,
            candidate.Stability,
            depth) with
        {
            BuyWorld = liveBuyWorld,
            BuyDataCenter = liveBuyDataCenter == "Unknown" ? candidate.BuyDataCenter : liveBuyDataCenter,
        };
    }

    private static SaleStability BuildThinHistory(FlipCandidate candidate, IReadOnlyCollection<SaleHistoryEntry> sales)
    {
        return new SaleStability(
            "Thin",
            0m,
            0m,
            0m,
            sales.Count,
            sales.Sum(entry => entry.Quantity),
            DescribeSpan(sales),
            $"Only {sales.Count} recent {candidate.Quality} home-world sales were available.");
    }

    private static decimal Percentile(IReadOnlyList<decimal> sortedValues, decimal percentile)
    {
        if (sortedValues.Count == 0)
        {
            return 0m;
        }

        var rawIndex = (sortedValues.Count - 1) * percentile;
        var lowerIndex = (int)Math.Floor(rawIndex);
        var upperIndex = (int)Math.Ceiling(rawIndex);
        if (lowerIndex == upperIndex)
        {
            return sortedValues[lowerIndex];
        }

        var weight = rawIndex - lowerIndex;
        return sortedValues[lowerIndex] + ((sortedValues[upperIndex] - sortedValues[lowerIndex]) * weight);
    }

    private static int RecommendStackSize(IReadOnlyCollection<SaleHistoryEntry> sales)
    {
        var quantities = sales
            .Where(entry => entry.Quantity > 0)
            .GroupBy(entry => (int)Math.Min(int.MaxValue, entry.Quantity))
            .Select(group => new
            {
                Quantity = group.Key,
                Count = group.Count(),
                RecentScore = group.Sum(entry => entry.Timestamp <= 0 ? 1m : 1m / Math.Max(1m, (decimal)(DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(entry.Timestamp)).TotalDays)),
            })
            .OrderByDescending(entry => entry.Count * 2m + entry.RecentScore)
            .ThenBy(entry => entry.Quantity)
            .FirstOrDefault();

        return Math.Clamp(quantities?.Quantity ?? 1, 1, 999);
    }

    private static string DescribeSpan(IEnumerable<SaleHistoryEntry> sales)
    {
        var timestamps = sales
            .Where(entry => entry.Timestamp > 0)
            .Select(entry => DateTimeOffset.FromUnixTimeSeconds(entry.Timestamp))
            .ToArray();
        if (timestamps.Length == 0)
        {
            return "unknown span";
        }

        var age = timestamps.Max() - timestamps.Min();
        return age.TotalDays >= 1
            ? $"{Math.Max(1, Math.Round(age.TotalDays)):N0}d"
            : $"{Math.Max(1, Math.Round(age.TotalHours)):N0}h";
    }

    private static decimal EstimateNetSellPrice(decimal sellEstimate, Configuration configuration)
    {
        var afterUndercut = sellEstimate * (1m - ((decimal)configuration.UndercutBufferPercent / 100m));
        return afterUndercut * (1m - ((decimal)configuration.TaxRatePercent / 100m));
    }

    private static decimal WeightedBuyPrice(IReadOnlyCollection<CurrentListing> listings, decimal targetUnits)
    {
        var unitsRemaining = targetUnits <= 0 ? listings.Sum(listing => listing.Quantity) : targetUnits;
        var spent = 0m;
        var units = 0m;
        foreach (var listing in listings)
        {
            if (unitsRemaining <= 0)
            {
                break;
            }

            var unitsTaken = Math.Min(unitsRemaining, listing.Quantity);
            spent += unitsTaken * listing.PricePerUnit;
            units += unitsTaken;
            unitsRemaining -= unitsTaken;
        }

        return units <= 0 ? 0m : spent / units;
    }

    private static bool IsFreshListing(CurrentListing listing)
    {
        if (listing.LastReviewTime <= 0)
        {
            return false;
        }

        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(listing.LastReviewTime);
        return age <= MaximumListingAge;
    }

    private static decimal Score(decimal netProfit, decimal roi, decimal dailySales, decimal historySales = 0m, decimal historyQuantity = 0m)
    {
        var liquidSales = Math.Min(dailySales, 20m);
        var roiMultiplier = 1m + Math.Min(Math.Max(roi, 0m), 220m) / 125m;
        var evidenceMultiplier = 0.7m +
                                 Math.Min(historySales, 24m) / 80m +
                                 Math.Min(historyQuantity, 120m) / 400m;
        return Math.Max(0m, Math.Round(netProfit * liquidSales * roiMultiplier * evidenceMultiplier, 0));
    }

    private static string[] GetBuyScopes(BuyScope buyScope)
    {
        return buyScope switch
        {
            BuyScope.NorthAmerica => ["North-America"],
            BuyScope.Oceania => ["Oceania"],
            BuyScope.Both => ["North-America", "Oceania"],
            _ => ["North-America"],
        };
    }

    private static uint[] SelectItems(IReadOnlyList<uint> marketableItems, Configuration configuration)
    {
        var limit = Math.Clamp(configuration.ScanItemLimit, 1, marketableItems.Count);
        return configuration.CatalogScanMode switch
        {
            CatalogScanMode.NewestItems => marketableItems.TakeLast(limit).ToArray(),
            CatalogScanMode.OldestItems => marketableItems.Take(limit).ToArray(),
            _ => SelectBroadSample(marketableItems, limit),
        };
    }

    private static uint[] SelectBroadSample(IReadOnlyList<uint> marketableItems, int limit)
    {
        if (limit >= marketableItems.Count)
        {
            return marketableItems.ToArray();
        }

        var selected = new uint[limit];
        var lastIndex = marketableItems.Count - 1;
        for (var index = 0; index < limit; index++)
        {
            var marketableIndex = (int)Math.Round(index * lastIndex / (double)Math.Max(1, limit - 1));
            selected[index] = marketableItems[marketableIndex];
        }

        return selected;
    }

    private static string ResolveWorldName(uint? worldId, IReadOnlyDictionary<uint, string> worldNames)
    {
        return worldId is { } id && worldNames.TryGetValue(id, out var worldName)
            ? worldName
            : worldId?.ToString() ?? "Unknown";
    }

    private static string ResolveDataCenterName(uint? worldId, IReadOnlyDictionary<uint, string> dataCenters)
    {
        return worldId is { } id && dataCenters.TryGetValue(id, out var dataCenter)
            ? dataCenter
            : "Unknown";
    }

    private static DateTimeOffset? FindUploadTime(AggregatedMarketItem item, uint? worldId)
    {
        var timestamp = item.WorldUploadTimes
            .FirstOrDefault(upload => upload.WorldId == worldId)
            ?.Timestamp;

        return timestamp is > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp.Value)
            : null;
    }

    private static string DescribeAge(DateTimeOffset? timestamp)
    {
        if (timestamp is null)
        {
            return "Unknown";
        }

        var age = DateTimeOffset.UtcNow - timestamp.Value;
        return age.TotalMinutes < 90
            ? $"{Math.Max(1, Math.Round(age.TotalMinutes)):N0}m"
            : $"{Math.Max(1, Math.Round(age.TotalHours)):N0}h";
    }
}
