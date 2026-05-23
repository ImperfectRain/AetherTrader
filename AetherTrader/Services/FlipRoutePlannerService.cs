using System;
using System.Collections.Generic;
using System.Linq;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class FlipRoutePlannerService
{
    public IReadOnlyList<FlipRoutePlanItem> BuildPlan(
        IEnumerable<FlipCandidate> candidates,
        Configuration configuration,
        int? liquidGilOverride = null,
        int? saleSlotsOverride = null)
    {
        var remainingGil = (decimal)Math.Max(0, liquidGilOverride ?? configuration.LiquidGil);
        var remainingSlots = Math.Max(0, saleSlotsOverride ?? (configuration.LimitFlipRoutesByOpenSaleSlots ? EstimateRemainingSlots(configuration) : int.MaxValue / 4));
        var plan = new List<FlipRoutePlanItem>();

        foreach (var candidate in candidates
                     .Where(candidate => candidate.Depth.SuggestedUnits >= 1 && candidate.BuyPrice > 0 && candidate.NetProfit > 0)
                     .OrderByDescending(CapitalEfficiency)
                     .ThenByDescending(candidate => candidate.Score)
                     .ThenByDescending(candidate => candidate.RoiPercent))
        {
            if (remainingGil < candidate.BuyPrice || remainingSlots <= 0)
            {
                continue;
            }

            var stackSize = Math.Max(1, candidate.SuggestedStackSize);
            var affordableUnits = (int)Math.Floor(remainingGil / candidate.BuyPrice);
            var depthUnits = (int)Math.Floor(candidate.Depth.SuggestedUnits);
            var slotLimitedUnits = remainingSlots * stackSize;
            var units = Math.Min(Math.Min(affordableUnits, depthUnits), slotLimitedUnits);
            if (units <= 0)
            {
                continue;
            }

            var listingCount = (int)Math.Ceiling(units / (double)stackSize);
            if (listingCount > remainingSlots)
            {
                units = remainingSlots * stackSize;
                listingCount = remainingSlots;
            }

            var totalCost = units * candidate.BuyPrice;
            var expectedRevenue = units * candidate.EstimatedSellPrice * (1m - ((decimal)configuration.TaxRatePercent / 100m));
            var expectedProfit = units * candidate.NetProfit;
            plan.Add(new FlipRoutePlanItem(
                candidate.ItemId,
                candidate.ItemName,
                candidate.Quality,
                candidate.BuyDataCenter,
                candidate.BuyWorld,
                units,
                stackSize,
                listingCount,
                candidate.BuyPrice,
                candidate.EstimatedSellPrice,
                totalCost,
                expectedRevenue,
                expectedProfit,
                CapitalEfficiency(candidate),
                $"{candidate.Depth.Risk} depth, {candidate.Stability.Label} history, {candidate.RoiPercent:N1}% ROI. List in stacks of {stackSize:N0}."));

            remainingGil -= totalCost;
            remainingSlots -= listingCount;
        }

        return plan;
    }

    public int EstimateRemainingSlots(Configuration configuration)
    {
        var trackedOpenListings = configuration.TrackedSales
            .Where(entry => !entry.Sold)
            .Sum(entry => Math.Max(1, entry.ListingCount));
        var scannedUsed = configuration.Retainers.Sum(retainer => retainer.OpenSaleSlots);
        var used = Math.Max(trackedOpenListings, scannedUsed);
        var total = Math.Max(configuration.RetainerSaleSlotCapacity, configuration.Retainers.Sum(retainer => retainer.SaleSlotCapacity));
        return Math.Max(0, total - used);
    }

    private static decimal CapitalEfficiency(FlipCandidate candidate)
    {
        var riskMultiplier = candidate.Depth.Risk switch
        {
            "Thin" => 0.45m,
            "Risky" => 0.65m,
            "Limited" => 0.82m,
            _ => 1m,
        };
        var stabilityMultiplier = candidate.Stability.Label switch
        {
            "Stable" => 1m,
            "Mixed" => 0.8m,
            "Volatile" => 0.55m,
            "Thin" => 0.45m,
            _ => 0.7m,
        };
        var velocityMultiplier = 0.55m + Math.Min(candidate.DailySales, 20m) / 40m;
        return candidate.NetProfit / Math.Max(1m, candidate.BuyPrice) * riskMultiplier * stabilityMultiplier * velocityMultiplier;
    }
}
