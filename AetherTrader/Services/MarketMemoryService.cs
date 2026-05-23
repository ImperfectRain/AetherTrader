using System;
using System.Collections.Generic;
using System.Linq;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class MarketMemoryService
{
    private const int MaxObservations = 4000;

    public void RecordFlipScan(Configuration configuration, IEnumerable<FlipCandidate> candidates)
    {
        var now = DateTime.Now;
        foreach (var candidate in candidates.Take(250))
        {
            configuration.MarketObservations.Add(new MarketObservation
            {
                Timestamp = now,
                ItemId = candidate.ItemId,
                ItemName = candidate.ItemName,
                Quality = candidate.Quality,
                World = configuration.HomeWorld,
                ObservedSellPrice = candidate.EstimatedSellPrice,
                ObservedBuyPrice = candidate.BuyPrice,
                DailySales = candidate.DailySales,
                NetProfit = candidate.NetProfit,
                Source = "Flip Scan",
            });
        }

        if (configuration.MarketObservations.Count > MaxObservations)
        {
            configuration.MarketObservations = configuration.MarketObservations
                .OrderByDescending(observation => observation.Timestamp)
                .Take(MaxObservations)
                .OrderBy(observation => observation.Timestamp)
                .ToList();
        }
    }

    public MarketMemorySummary Summarize(Configuration configuration, uint itemId, string quality)
    {
        var observations = configuration.MarketObservations
            .Where(observation => observation.ItemId == itemId && observation.Quality == quality)
            .OrderBy(observation => observation.Timestamp)
            .ToArray();
        if (observations.Length < 2)
        {
            return new MarketMemorySummary("New", 0m, "Not enough local scan history yet.");
        }

        var sellPrices = observations.Select(observation => observation.ObservedSellPrice).Where(price => price > 0).ToArray();
        if (sellPrices.Length < 2)
        {
            return new MarketMemorySummary("Unknown", 0m, "Local observations exist, but not enough sell-price samples.");
        }

        var min = sellPrices.Min();
        var max = sellPrices.Max();
        var average = sellPrices.Average();
        var spread = average <= 0 ? 0m : (max - min) / average * 100m;
        var label = spread switch
        {
            <= 12m => "Locally stable",
            <= 35m => "Locally mixed",
            _ => "Locally volatile",
        };
        return new MarketMemorySummary(label, spread, $"{observations.Length:N0} local observations; sell estimate range {min:N0}-{max:N0} gil.");
    }
}

public sealed record MarketMemorySummary(string Label, decimal SpreadPercent, string Summary);
