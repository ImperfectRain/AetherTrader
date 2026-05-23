using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace AetherTrader.Models;

public sealed class AggregatedMarketResponse
{
    [JsonPropertyName("results")]
    public List<AggregatedMarketItem> Results { get; init; } = [];

    [JsonPropertyName("failedItems")]
    public List<uint> FailedItems { get; init; } = [];
}

public sealed class AggregatedMarketItem
{
    [JsonPropertyName("itemId")]
    public uint ItemId { get; init; }

    [JsonPropertyName("nq")]
    public QualityMarketAggregate? NormalQuality { get; init; }

    [JsonPropertyName("hq")]
    public QualityMarketAggregate? HighQuality { get; init; }

    [JsonPropertyName("worldUploadTimes")]
    public List<WorldUploadTime> WorldUploadTimes { get; init; } = [];
}

public sealed class QualityMarketAggregate
{
    [JsonPropertyName("minListing")]
    public ScopedPriceMetric? MinListing { get; init; }

    [JsonPropertyName("medianListing")]
    public ScopedPriceMetric? MedianListing { get; init; }

    [JsonPropertyName("averageSalePrice")]
    public ScopedPriceMetric? AverageSalePrice { get; init; }

    [JsonPropertyName("dailySaleVelocity")]
    public ScopedQuantityMetric? DailySaleVelocity { get; init; }
}

public sealed class ScopedPriceMetric
{
    [JsonPropertyName("world")]
    public PriceMetric? World { get; init; }

    [JsonPropertyName("dc")]
    public PriceMetric? DataCenter { get; init; }

    [JsonPropertyName("region")]
    public PriceMetric? Region { get; init; }
}

public sealed class PriceMetric
{
    [JsonPropertyName("price")]
    public decimal Price { get; init; }

    [JsonPropertyName("worldId")]
    public uint? WorldId { get; init; }
}

public sealed class ScopedQuantityMetric
{
    [JsonPropertyName("world")]
    public QuantityMetric? World { get; init; }

    [JsonPropertyName("dc")]
    public QuantityMetric? DataCenter { get; init; }

    [JsonPropertyName("region")]
    public QuantityMetric? Region { get; init; }
}

public sealed class QuantityMetric
{
    [JsonPropertyName("quantity")]
    public decimal Quantity { get; init; }
}

public sealed class WorldUploadTime
{
    [JsonPropertyName("worldId")]
    public uint WorldId { get; init; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; init; }
}

public sealed class UniversalisWorld
{
    [JsonPropertyName("id")]
    public uint Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;
}

public sealed class UniversalisDataCenter
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("region")]
    public string Region { get; init; } = string.Empty;

    [JsonPropertyName("worlds")]
    public List<uint> Worlds { get; init; } = [];
}

public sealed class SaleHistoryResponse
{
    [JsonPropertyName("itemID")]
    public uint ItemId { get; init; }

    [JsonPropertyName("entries")]
    public List<SaleHistoryEntry> Entries { get; init; } = [];
}

public sealed class SaleHistoryEntry
{
    [JsonPropertyName("hq")]
    public bool HighQuality { get; init; }

    [JsonPropertyName("pricePerUnit")]
    public decimal PricePerUnit { get; init; }

    [JsonPropertyName("quantity")]
    public decimal Quantity { get; init; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; init; }
}

public sealed class CurrentMarketResponse
{
    [JsonPropertyName("itemID")]
    public uint ItemId { get; init; }

    [JsonPropertyName("listings")]
    public List<CurrentListing> Listings { get; init; } = [];
}

public sealed class CurrentListing
{
    [JsonPropertyName("hq")]
    public bool HighQuality { get; init; }

    [JsonPropertyName("pricePerUnit")]
    public decimal PricePerUnit { get; init; }

    [JsonPropertyName("quantity")]
    public decimal Quantity { get; init; }

    [JsonPropertyName("worldID")]
    public uint? WorldId { get; init; }

    [JsonPropertyName("worldName")]
    public string? WorldName { get; init; }

    [JsonPropertyName("lastReviewTime")]
    public long LastReviewTime { get; init; }
}
