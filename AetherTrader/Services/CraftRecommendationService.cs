using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class CraftRecommendationService
{
    private const int BatchSize = 100;
    private readonly UniversalisClient universalisClient;
    private readonly ItemCatalog itemCatalog;

    public CraftRecommendationService(UniversalisClient universalisClient, ItemCatalog itemCatalog)
    {
        this.universalisClient = universalisClient;
        this.itemCatalog = itemCatalog;
    }

    public async Task<RecommendationScanResult<CraftCandidate>> ScanAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.HomeWorld))
        {
            throw new InvalidOperationException("Set a home sell world before scanning crafts.");
        }

        var allRecipes = itemCatalog.GetRecipes(0);
        var visibleRecipes = allRecipes
            .Where(recipe => IsRecipeVisibleForLevelMode(recipe, configuration))
            .ToArray();
        var recipes = SelectStageAwareRecipes(visibleRecipes, configuration).ToArray();
        var recipeByResult = allRecipes
            .GroupBy(recipe => recipe.ItemId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(recipe => recipe.ResultQuantity).First());
        var resultAggregates = await GetAggregatesAsync(configuration.HomeWorld, recipes.Select(recipe => recipe.ItemId).Distinct().ToArray(), cancellationToken);
        var recipesWithDemand = recipes
            .Where(recipe => ResultLooksWorthCosting(recipe, resultAggregates, configuration) || IsStageGoal(recipe, configuration))
            .OrderByDescending(recipe => EstimateStageOpportunity(recipe, resultAggregates, configuration))
            .Take(configuration.CraftIngredientCandidateLimit)
            .ToArray();
        var ingredientAggregates = await GetAggregatesAsync(
            configuration.HomeWorld,
            ExpandIngredientIds(recipesWithDemand, recipeByResult).Distinct().ToArray(),
            cancellationToken);
        var candidates = new List<CraftCandidate>();

        foreach (var recipe in recipesWithDemand)
        {
            if (!resultAggregates.TryGetValue(recipe.ItemId, out var resultAggregate))
            {
                continue;
            }

            var sellPrice = GetSellPrice(resultAggregate.NormalQuality);
            var dailySales = resultAggregate.NormalQuality?.DailySaleVelocity?.World?.Quantity ?? 0m;
            var stageGoal = IsStageGoal(recipe, configuration);
            var adaptiveMinimumSales = stageGoal ? Math.Min((decimal)configuration.MinimumDailySales, 0.1m) : (decimal)configuration.MinimumDailySales;
            if (sellPrice <= 0 || dailySales < adaptiveMinimumSales || recipe.ResultQuantity <= 0)
            {
                continue;
            }

            var ingredientLines = new List<string>();
            var ingredientCost = 0m;
            var missingCost = false;
            foreach (var ingredient in recipe.Ingredients)
            {
                var costing = CostIngredient(ingredient, ingredientAggregates, recipeByResult);
                if (costing is null)
                {
                    missingCost = true;
                    break;
                }

                ingredientCost += costing.TotalCost;
                ingredientLines.Add(costing.Line);
            }

            if (missingCost)
            {
                continue;
            }

            var netSellValue = EstimateNetSellPrice(sellPrice * recipe.ResultQuantity, configuration);
            var boughtProfit = netSellValue - ingredientCost;
            if (boughtProfit < configuration.MinimumCraftProfit && !stageGoal)
            {
                continue;
            }

            if (stageGoal && boughtProfit < -Math.Max(500m, ingredientCost * 0.25m))
            {
                continue;
            }

            var roi = ingredientCost <= 0 ? 0m : boughtProfit / ingredientCost * 100m;
            var selfSourcedProfit = netSellValue;
            var playerLevel = GetConfiguredCraftLevel(recipe.Craft, configuration);
            var goal = DescribeGoal(recipe, playerLevel, boughtProfit, stageGoal);
            var stageBonus = stageGoal ? 1m + Math.Max(0, 8 - Math.Abs(recipe.RequiredLevel - playerLevel)) * 0.08m : 1m;
            var score = Math.Round((Math.Max(250m, boughtProfit) * Math.Min(Math.Max(dailySales, 0.5m), 20m) * (1m + Math.Clamp(roi, -50m, 180m) / 180m)) * stageBonus, 0);
            candidates.Add(new CraftCandidate(
                recipe.ItemId,
                recipe.ItemName,
                recipe.Craft,
                recipe.RequiredLevel,
                playerLevel,
                playerLevel >= recipe.RequiredLevel,
                goal,
                recipe.ResultQuantity,
                sellPrice,
                netSellValue,
                ingredientCost,
                boughtProfit,
                selfSourcedProfit,
                roi,
                dailySales,
                score,
                ingredientLines));
        }

        return new RecommendationScanResult<CraftCandidate>(
            candidates
                .OrderByDescending(candidate => candidate.IsCraftable)
                .ThenByDescending(candidate => candidate.Score)
                .ThenByDescending(candidate => candidate.BoughtProfit)
                .Take(150)
                .ToArray(),
            visibleRecipes.Length);
    }

    private static IEnumerable<RecipeDefinition> SelectStageAwareRecipes(
        IReadOnlyCollection<RecipeDefinition> recipes,
        Configuration configuration)
    {
        var limit = Math.Max(100, configuration.CraftScanRecipeLimit);
        var selected = recipes
            .OrderBy(recipe => Math.Abs(recipe.RequiredLevel - GetConfiguredCraftLevel(recipe.Craft, configuration)))
            .ThenBy(recipe => StableMix(recipe.ItemId, configuration.CraftIdeaSeed))
            .ThenBy(recipe => recipe.Craft)
            .Take(limit)
            .ToList();

        if (selected.Count >= limit)
        {
            return selected;
        }

        var selectedIds = selected.Select(recipe => recipe.ItemId).ToHashSet();
        selected.AddRange(recipes
            .Where(recipe => selectedIds.Add(recipe.ItemId))
            .OrderBy(recipe => recipe.RequiredLevel)
            .ThenBy(recipe => StableMix(recipe.ItemId, configuration.CraftIdeaSeed))
            .Take(limit - selected.Count));
        return selected;
    }

    private static uint StableMix(uint value, int seed)
    {
        unchecked
        {
            var mixed = value ^ (uint)(seed * 2654435761);
            mixed ^= mixed >> 16;
            mixed *= 2246822519u;
            mixed ^= mixed >> 13;
            mixed *= 3266489917u;
            mixed ^= mixed >> 16;
            return mixed;
        }
    }

    private static bool IsStageGoal(RecipeDefinition recipe, Configuration configuration)
    {
        var playerLevel = GetConfiguredCraftLevel(recipe.Craft, configuration);
        return recipe.RequiredLevel <= playerLevel + 5 && recipe.RequiredLevel >= Math.Max(1, playerLevel - 15);
    }

    private static string DescribeGoal(RecipeDefinition recipe, int playerLevel, decimal boughtProfit, bool stageGoal)
    {
        if (playerLevel < recipe.RequiredLevel)
        {
            return $"Goal +{recipe.RequiredLevel - playerLevel:N0}";
        }

        if (boughtProfit >= 0)
        {
            return "Profit";
        }

        return stageGoal ? "Leveling" : "Data";
    }

    private static bool IsRecipeVisibleForLevelMode(RecipeDefinition recipe, Configuration configuration)
    {
        var configuredLevel = GetConfiguredCraftLevel(recipe.Craft, configuration);
        return configuration.CraftLevelFilterMode switch
        {
            CraftLevelFilterMode.AllData => true,
            CraftLevelFilterMode.WithinFiveLevels => recipe.RequiredLevel <= configuredLevel + 5,
            _ => recipe.RequiredLevel <= configuredLevel,
        };
    }

    private static int GetConfiguredCraftLevel(string craft, Configuration configuration)
    {
        var normalized = craft.Replace(" ", string.Empty).ToLowerInvariant();
        return normalized switch
        {
            "carpentry" or "woodworking" => configuration.CarpenterLevel,
            "blacksmithing" or "smithing" => configuration.BlacksmithLevel,
            "armorer" or "armorsmithing" or "armorcraft" => configuration.ArmorerLevel,
            "goldsmithing" or "goldsmith" => configuration.GoldsmithLevel,
            "leatherworking" or "leatherwork" => configuration.LeatherworkerLevel,
            "weaving" or "clothcraft" => configuration.WeaverLevel,
            "alchemy" => configuration.AlchemistLevel,
            "cooking" or "culinarian" => configuration.CulinarianLevel,
            _ => 0,
        };
    }

    private static IEnumerable<uint> ExpandIngredientIds(
        IEnumerable<RecipeDefinition> recipes,
        IReadOnlyDictionary<uint, RecipeDefinition> recipeByResult)
    {
        foreach (var recipe in recipes)
        {
            foreach (var ingredient in recipe.Ingredients)
            {
                yield return ingredient.ItemId;
                if (!recipeByResult.TryGetValue(ingredient.ItemId, out var intermediate))
                {
                    continue;
                }

                foreach (var subIngredient in intermediate.Ingredients)
                {
                    yield return subIngredient.ItemId;
                }
            }
        }
    }

    private static IngredientCost? CostIngredient(
        RecipeIngredientDefinition ingredient,
        IReadOnlyDictionary<uint, AggregatedMarketItem> aggregates,
        IReadOnlyDictionary<uint, RecipeDefinition> recipeByResult)
    {
        if (!aggregates.TryGetValue(ingredient.ItemId, out var ingredientAggregate))
        {
            return null;
        }

        var marketPrice = ingredientAggregate.NormalQuality?.MinListing?.World?.Price ?? 0m;
        if (marketPrice <= 0)
        {
            return null;
        }

        var buyCost = marketPrice * ingredient.Quantity;
        if (!recipeByResult.TryGetValue(ingredient.ItemId, out var intermediate) || intermediate.ResultQuantity <= 0)
        {
            return new IngredientCost(buyCost, $"{ingredient.Quantity:N0} x {ingredient.ItemName} @ {marketPrice:N0}");
        }

        var craftedBatchCost = 0m;
        var missing = false;
        foreach (var subIngredient in intermediate.Ingredients)
        {
            if (!aggregates.TryGetValue(subIngredient.ItemId, out var subAggregate))
            {
                missing = true;
                break;
            }

            var subPrice = subAggregate.NormalQuality?.MinListing?.World?.Price ?? 0m;
            if (subPrice <= 0)
            {
                missing = true;
                break;
            }

            craftedBatchCost += subPrice * subIngredient.Quantity;
        }

        if (missing || craftedBatchCost <= 0)
        {
            return new IngredientCost(buyCost, $"{ingredient.Quantity:N0} x {ingredient.ItemName} @ {marketPrice:N0}");
        }

        var craftedUnitCost = craftedBatchCost / intermediate.ResultQuantity;
        var craftedCost = craftedUnitCost * ingredient.Quantity;
        return craftedCost < buyCost
            ? new IngredientCost(craftedCost, $"{ingredient.Quantity:N0} x {ingredient.ItemName} craft @ {craftedUnitCost:N0} instead of buy @ {marketPrice:N0}")
            : new IngredientCost(buyCost, $"{ingredient.Quantity:N0} x {ingredient.ItemName} buy @ {marketPrice:N0}");
    }

    private static bool ResultLooksWorthCosting(
        RecipeDefinition recipe,
        IReadOnlyDictionary<uint, AggregatedMarketItem> aggregates,
        Configuration configuration)
    {
        if (!aggregates.TryGetValue(recipe.ItemId, out var resultAggregate))
        {
            return false;
        }

        var dailySales = resultAggregate.NormalQuality?.DailySaleVelocity?.World?.Quantity ?? 0m;
        return recipe.ResultQuantity > 0 &&
               dailySales >= (decimal)configuration.MinimumDailySales &&
               GetSellPrice(resultAggregate.NormalQuality) * recipe.ResultQuantity >= configuration.MinimumCraftProfit;
    }

    private static decimal EstimateStageOpportunity(
        RecipeDefinition recipe,
        IReadOnlyDictionary<uint, AggregatedMarketItem> aggregates,
        Configuration configuration)
    {
        if (!aggregates.TryGetValue(recipe.ItemId, out var aggregate))
        {
            return 0m;
        }

        var playerLevel = GetConfiguredCraftLevel(recipe.Craft, configuration);
        var levelDistance = Math.Abs(recipe.RequiredLevel - playerLevel);
        var levelWeight = 1m / (1m + levelDistance * 0.18m);
        return EstimateGrossOpportunity(recipe, aggregate, configuration) * levelWeight;
    }

    private static decimal EstimateGrossOpportunity(
        RecipeDefinition recipe,
        AggregatedMarketItem aggregate,
        Configuration configuration)
    {
        var sellPrice = GetSellPrice(aggregate.NormalQuality);
        var dailySales = aggregate.NormalQuality?.DailySaleVelocity?.World?.Quantity ?? 0m;
        return EstimateNetSellPrice(sellPrice * recipe.ResultQuantity, configuration) * Math.Min(dailySales, 20m);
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

            await Task.Delay(TimeSpan.FromMilliseconds(160), cancellationToken);
        }

        return aggregates;
    }

    private static decimal GetSellPrice(QualityMarketAggregate? aggregate)
    {
        return aggregate?.AverageSalePrice?.World?.Price
               ?? aggregate?.MedianListing?.World?.Price
               ?? aggregate?.MinListing?.World?.Price
               ?? 0m;
    }

    private static decimal EstimateNetSellPrice(decimal sellValue, Configuration configuration)
    {
        var afterUndercut = sellValue * (1m - ((decimal)configuration.UndercutBufferPercent / 100m));
        return afterUndercut * (1m - ((decimal)configuration.TaxRatePercent / 100m));
    }

    private sealed record IngredientCost(decimal TotalCost, string Line);
}
