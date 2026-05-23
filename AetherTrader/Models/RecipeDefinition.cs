using System.Collections.Generic;

namespace AetherTrader.Models;

public sealed record RecipeDefinition(
    uint ItemId,
    string ItemName,
    string Craft,
    int RequiredLevel,
    decimal ResultQuantity,
    IReadOnlyList<RecipeIngredientDefinition> Ingredients);

public sealed record RecipeIngredientDefinition(
    uint ItemId,
    string ItemName,
    decimal Quantity);
