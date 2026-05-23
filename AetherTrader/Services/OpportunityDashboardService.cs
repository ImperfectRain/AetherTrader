using System;
using System.Collections.Generic;
using System.Linq;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class OpportunityDashboardService
{
    private readonly FlipRoutePlannerService routePlanner;

    public OpportunityDashboardService(FlipRoutePlannerService routePlanner)
    {
        this.routePlanner = routePlanner;
    }

    public OpportunityDashboard Build(
        Configuration configuration,
        IReadOnlyCollection<FlipCandidate> flips,
        IReadOnlyCollection<CraftCandidate> crafts,
        IReadOnlyCollection<FarmCandidate> farms)
    {
        var openSales = configuration.TrackedSales.Where(entry => !entry.Sold).ToArray();
        var sold = configuration.TrackedSales.Where(entry => entry.Sold && entry.SoldAt >= DateTime.Now.AddDays(-7)).ToArray();
        var openSlots = routePlanner.EstimateRemainingSlots(configuration);
        var route = routePlanner.BuildPlan(flips, configuration, configuration.LiquidGil, openSlots);
        var recommendations = new List<OpportunityRecommendation>();

        if (route.Count > 0)
        {
            var spend = route.Sum(item => item.TotalCost);
            var profit = route.Sum(item => item.ExpectedProfit);
            recommendations.Add(new OpportunityRecommendation(
                OpportunityKind.Flip,
                "Run the optimized flip route",
                $"Spend {spend:N0} gil across {route.Select(item => (item.BuyDataCenter, item.BuyWorld)).Distinct().Count():N0} stops for {route.Sum(item => item.ListingCount):N0} sale slots.",
                profit,
                profit,
                spend,
                route.Sum(item => item.ListingCount),
                AverageConfidence(route, flips),
                Score(profit, spend, route.Sum(item => item.ListingCount), AverageConfidence(route, flips)),
                string.Join("; ", route.Take(3).Select(item => $"{item.BuyDataCenter}/{item.BuyWorld}: {item.Quantity:N0} x {item.ItemName}"))));
        }

        foreach (var craft in crafts.OrderByDescending(craft => craft.Score).Take(5))
        {
            var confidence = CraftConfidence(craft);
            var levelPenalty = craft.IsCraftable ? 1m : 0.35m;
            recommendations.Add(new OpportunityRecommendation(
                OpportunityKind.Craft,
                craft.IsCraftable ? $"Craft {craft.ItemName}" : $"Level toward {craft.ItemName}",
                craft.IsCraftable
                    ? $"Buy direct materials for {craft.BoughtMaterialCost:N0}; sell result for about {craft.NetSellValue:N0}."
                    : $"Requires {craft.Craft} {craft.RequiredLevel:N0}; your configured level is {craft.PlayerLevel:N0}.",
                craft.BoughtProfit,
                craft.BoughtProfit * Math.Min(craft.DailySales, 20m),
                craft.BoughtMaterialCost,
                1,
                confidence,
                Score(craft.BoughtProfit * Math.Min(craft.DailySales, 12m), craft.BoughtMaterialCost, 1, confidence) * levelPenalty,
                $"{craft.Goal}. {craft.Craft} {craft.RequiredLevel:N0}, {craft.RoiPercent:N1}% ROI, {craft.DailySales:N1} sales/day. Bottleneck: {craft.Ingredients.FirstOrDefault() ?? "unknown"}"));
        }

        foreach (var farm in farms.OrderByDescending(farm => farm.Score).Take(5))
        {
            recommendations.Add(new OpportunityRecommendation(
                OpportunityKind.Farm,
                $"Farm {farm.Farm}",
                $"Go to {farm.Zone}; target {farm.Enemy}.",
                farm.GilPerHour,
                farm.GilPerHour,
                0m,
                0,
                farm.UsesLearnedRates ? 0.82m : 0.58m,
                farm.Score * (farm.UsesLearnedRates ? 1.1m : 0.82m),
                $"{farm.GilPerHour:N0} gil/hour estimate from {farm.DropName}. {farm.Notes}"));
        }

        var staleListings = openSales
            .Where(entry => entry.CreatedAt < DateTime.Now.AddDays(-2))
            .OrderByDescending(entry => entry.ExpectedRevenue - entry.BuyCost)
            .Take(5);
        foreach (var listing in staleListings)
        {
            recommendations.Add(new OpportunityRecommendation(
                OpportunityKind.Retainer,
                $"Review stale listing: {listing.ItemName}",
                $"Open {IfBlank(listing.RetainerName, "the retainer")} and compare the current board.",
                listing.ExpectedRevenue - listing.BuyCost,
                0m,
                listing.BuyCost,
                Math.Max(1, listing.ListingCount),
                0.75m,
                Math.Max(1m, listing.ExpectedRevenue - listing.BuyCost) * 0.35m,
                $"Listed since {listing.CreatedAt:MM-dd HH:mm}; stale slots can quietly cost more than bad flips."));
        }

        var ordered = recommendations
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.ExpectedProfit)
            .Take(20)
            .ToArray();
        var summary = ordered.Length == 0
            ? "Scan flips, crafts, or farms to populate the unified opportunity dashboard."
            : $"Best action: {ordered[0].Title}. Open slots: {openSlots:N0}; liquid gil budget: {configuration.LiquidGil:N0}.";
        return new OpportunityDashboard(
            ordered,
            route.Sum(item => item.TotalCost),
            route.Sum(item => item.ExpectedProfit),
            route.Sum(item => item.ListingCount),
            openSlots,
            openSales.Sum(entry => entry.BuyCost),
            openSales.Sum(entry => entry.ExpectedRevenue),
            sold.Sum(entry => entry.ActualRevenue - entry.BuyCost),
            summary);
    }

    private static decimal AverageConfidence(IReadOnlyCollection<FlipRoutePlanItem> route, IReadOnlyCollection<FlipCandidate> flips)
    {
        if (route.Count == 0)
        {
            return 0m;
        }

        var byItem = flips.ToDictionary(candidate => (candidate.ItemId, candidate.Quality, candidate.BuyWorld), candidate => candidate);
        return route
            .Select(item => byItem.TryGetValue((item.ItemId, item.Quality, item.BuyWorld), out var candidate) ? FlipConfidence(candidate) : 0.5m)
            .Average();
    }

    private static decimal FlipConfidence(FlipCandidate candidate)
    {
        var stability = candidate.Stability.Label switch
        {
            "Stable" => 0.95m,
            "Mixed" => 0.76m,
            "Volatile" => 0.48m,
            "Thin" => 0.38m,
            _ => 0.55m,
        };
        var depth = candidate.Depth.Risk switch
        {
            "Deep" => 0.95m,
            "Limited" => 0.78m,
            "Risky" => 0.52m,
            "Thin" => 0.38m,
            _ => 0.6m,
        };
        return Math.Clamp((stability + depth) / 2m, 0.1m, 1m);
    }

    private static decimal CraftConfidence(CraftCandidate craft)
    {
        var velocity = Math.Clamp(craft.DailySales / 12m, 0.25m, 1m);
        var roi = Math.Clamp(craft.RoiPercent / 160m, 0.25m, 1m);
        return (velocity + roi) / 2m;
    }

    private static decimal Score(decimal profit, decimal capital, int slots, decimal confidence)
    {
        var capitalPenalty = capital <= 0 ? 1m : Math.Clamp(250000m / capital, 0.25m, 2m);
        var slotPenalty = slots <= 0 ? 1m : Math.Clamp(8m / slots, 0.35m, 1.6m);
        return Math.Max(0m, profit) * confidence * capitalPenalty * slotPenalty;
    }

    private static string IfBlank(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
