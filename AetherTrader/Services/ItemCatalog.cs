using System.Collections.Generic;
using System.Linq;
using AetherTrader.Models;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace AetherTrader.Services;

public sealed class ItemCatalog
{
    private readonly ExcelSheet<Item> itemSheet;
    private readonly ExcelSheet<Recipe> recipeSheet;

    public ItemCatalog(IDataManager dataManager)
    {
        itemSheet = dataManager.GetExcelSheet<Item>();
        recipeSheet = dataManager.GetExcelSheet<Recipe>();
    }

    public string GetName(uint itemId)
    {
        return itemSheet.TryGetRow(itemId, out var item) && !item.Name.IsEmpty
            ? item.Name.ToString()
            : $"Item {itemId}";
    }

    public uint? FindItemId(string name)
    {
        foreach (var item in itemSheet)
        {
            if (item.Name.ToString() == name)
            {
                return item.RowId;
            }
        }

        return null;
    }

    public IReadOnlyList<RecipeDefinition> GetRecipes(int limit)
    {
        var recipes = new List<RecipeDefinition>();
        foreach (var recipe in recipeSheet)
        {
            var result = recipe.ItemResult.Value;
            if (result.RowId == 0 || result.Name.IsEmpty)
            {
                continue;
            }

            var ingredients = recipe.Ingredient
                .Zip(recipe.AmountIngredient)
                .Where(pair => pair.First.RowId > 0 && pair.Second > 0 && pair.First.IsValid)
                .Select(pair => new RecipeIngredientDefinition(
                    pair.First.RowId,
                    pair.First.Value.Name.ToString(),
                    pair.Second))
                .ToArray();
            if (ingredients.Length == 0)
            {
                continue;
            }

            recipes.Add(new RecipeDefinition(
                result.RowId,
                result.Name.ToString(),
                recipe.CraftType.Value.Name.ToString(),
                recipe.RecipeLevelTable.Value.ClassJobLevel,
                recipe.AmountResult,
                ingredients));
        }

        if (limit <= 0 || recipes.Count <= limit)
        {
            return recipes;
        }

        var selected = new RecipeDefinition[limit];
        var lastIndex = recipes.Count - 1;
        for (var index = 0; index < limit; index++)
        {
            var recipeIndex = (int)System.Math.Round(index * lastIndex / (double)System.Math.Max(1, limit - 1));
            selected[index] = recipes[recipeIndex];
        }

        return selected;
    }
}
