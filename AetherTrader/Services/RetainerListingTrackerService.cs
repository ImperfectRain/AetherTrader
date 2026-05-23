using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;

namespace AetherTrader.Services;

public sealed class RetainerListingTrackerService : IDisposable
{
    private readonly IFramework framework;
    private readonly IGameInventory inventory;
    private readonly UniversalisClient universalisClient;
    private readonly ItemCatalog itemCatalog;
    private readonly Configuration configuration;
    private readonly RetainerRegistryService retainerRegistry;
    private DateTime nextCheck = DateTime.MinValue;
    private string lastSignature = string.Empty;
    private Task? scanTask;

    public RetainerListingTrackerService(
        IFramework framework,
        IGameInventory inventory,
        UniversalisClient universalisClient,
        ItemCatalog itemCatalog,
        Configuration configuration,
        RetainerRegistryService retainerRegistry)
    {
        this.framework = framework;
        this.inventory = inventory;
        this.universalisClient = universalisClient;
        this.itemCatalog = itemCatalog;
        this.configuration = configuration;
        this.retainerRegistry = retainerRegistry;
        framework.Update += OnFrameworkUpdate;
        inventory.ItemAdded += OnInventoryChanged;
        inventory.ItemChanged += OnInventoryChanged;
        inventory.ItemRemoved += OnInventoryChanged;
    }

    public bool IsScanning => scanTask is { IsCompleted: false };

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        inventory.ItemAdded -= OnInventoryChanged;
        inventory.ItemChanged -= OnInventoryChanged;
        inventory.ItemRemoved -= OnInventoryChanged;
    }

    public void RequestRescan()
    {
        lastSignature = string.Empty;
        TryStartScan();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (DateTime.UtcNow < nextCheck)
        {
            return;
        }

        nextCheck = DateTime.UtcNow.AddSeconds(2);
        TryStartScan();
    }

    private void OnInventoryChanged(GameInventoryEvent _, InventoryEventArgs __)
    {
        nextCheck = DateTime.MinValue;
        lastSignature = string.Empty;
    }

    private void TryStartScan()
    {
        if (scanTask is { IsCompleted: false } || string.IsNullOrWhiteSpace(configuration.HomeWorld))
        {
            return;
        }

        var listings = ReadLoadedListings();
        if (listings.Count == 0)
        {
            return;
        }

        var activeRetainer = retainerRegistry.ActiveRetainer;
        if (activeRetainer is null)
        {
            return;
        }

        var signature = $"{activeRetainer.RetainerId}:{BuildSignature(listings)}";
        if (signature == lastSignature)
        {
            return;
        }

        lastSignature = signature;
        scanTask = ImportListingsAsync(activeRetainer, listings);
    }

    private async Task ImportListingsAsync(RetainerSnapshot activeRetainer, IReadOnlyList<LoadedRetainerListing> listings)
    {
        try
        {
            var itemIds = listings.Select(item => item.ItemId).Distinct().ToArray();
            var aggregates = new Dictionary<uint, AggregatedMarketItem>();
            foreach (var batch in itemIds.Chunk(100))
            {
                var response = await universalisClient.GetAggregatedAsync(configuration.HomeWorld, batch, CancellationToken.None);
                foreach (var aggregate in response.Results)
                {
                    aggregates[aggregate.ItemId] = aggregate;
                }
            }

            var grouped = listings
                .GroupBy(item =>
                {
                    var unitPrice = Math.Round(EstimateUnitPrice(item.ItemId, aggregates), 0);
                    return new RetainerListingGroupKey(item.ItemId, item.Quantity, unitPrice);
                })
                .Select(group => new RetainerListingGroup(
                    group.Key.ItemId,
                    group.Key.StackSize,
                    group.Key.UnitPrice,
                    group.Count(),
                    group.Sum(item => item.Quantity)))
                .ToArray();

            var changedGroups = 0;
            var currentKeys = grouped
                .Select(group => new RetainerListingGroupKey(group.ItemId, group.StackSize, group.UnitPrice))
                .ToHashSet();
            configuration.TrackedSales.RemoveAll(existing =>
                !existing.Sold &&
                existing.Source == "Retainer Scan" &&
                existing.RetainerId == activeRetainer.RetainerId &&
                !currentKeys.Contains(new RetainerListingGroupKey(existing.ItemId, existing.ListingStackSize, Math.Round(existing.EstimatedUnitPrice, 0))));

            foreach (var group in grouped)
            {
                var entry = FindPlannedEntryForLoadedListing(activeRetainer, group)
                            ?? configuration.TrackedSales.FirstOrDefault(existing =>
                    !existing.Sold &&
                    existing.Source == "Retainer Scan" &&
                    existing.RetainerId == activeRetainer.RetainerId &&
                    existing.ItemId == group.ItemId &&
                    existing.ListingStackSize == group.StackSize &&
                    Math.Round(existing.EstimatedUnitPrice, 0) == group.UnitPrice);
                if (entry is null)
                {
                    entry = new TrackedSaleEntry
                    {
                        ItemId = group.ItemId,
                        Quality = "NQ",
                        RetainerId = activeRetainer.RetainerId,
                        RetainerName = activeRetainer.Name,
                        Source = "Retainer Scan",
                    };
                    configuration.TrackedSales.Add(entry);
                }

                entry.ItemName = itemCatalog.GetName(group.ItemId);
                entry.RetainerId = activeRetainer.RetainerId;
                entry.RetainerName = activeRetainer.Name;
                entry.Quantity = Math.Max(entry.Quantity, group.Quantity);
                entry.ListingStackSize = group.StackSize;
                entry.ListingCount = group.ListingCount;
                if (entry.EstimatedUnitPrice <= 0 || entry.Source == "Retainer Scan")
                {
                    entry.EstimatedUnitPrice = group.UnitPrice;
                }

                if (entry.ExpectedRevenue <= 0 || entry.Source == "Retainer Scan")
                {
                    entry.ExpectedRevenue = group.UnitPrice * group.Quantity * (1m - ((decimal)configuration.TaxRatePercent / 100m));
                }

                if (entry.Source != "Retainer Scan" && !entry.Source.Contains("Retainer Linked", StringComparison.OrdinalIgnoreCase))
                {
                    entry.Source = $"{entry.Source} + Retainer Linked";
                }

                changedGroups++;
            }

            configuration.LastScannedRetainerSaleSlotsUsed = listings.Count;
            activeRetainer.OpenSaleSlots = listings.Count;
            activeRetainer.LastSeen = DateTime.Now;
            configuration.LastRetainerScanStatus =
                $"Auto retainer scan saw {listings.Count:N0} loaded sale slots on {activeRetainer.Name} and synced {changedGroups:N0} grouped rows.";
            configuration.Save();
        }
        catch (Exception exception)
        {
            configuration.LastRetainerScanStatus = $"Auto retainer scan failed: {exception.Message}";
            configuration.Save();
            Plugin.Log.Warning(exception, "AetherTrader automatic retainer listing scan failed.");
        }
    }

    private TrackedSaleEntry? FindPlannedEntryForLoadedListing(RetainerSnapshot activeRetainer, RetainerListingGroup group)
    {
        return configuration.TrackedSales
            .Where(existing =>
                !existing.Sold &&
                existing.Source != "Retainer Scan" &&
                existing.ItemId == group.ItemId &&
                (existing.RetainerId == 0 || existing.RetainerId == activeRetainer.RetainerId) &&
                (existing.ListingStackSize <= 0 || existing.ListingStackSize == group.StackSize))
            .OrderBy(existing => existing.RetainerId == activeRetainer.RetainerId ? 0 : 1)
            .ThenBy(existing => Math.Abs(existing.Quantity - group.Quantity))
            .FirstOrDefault();
    }

    private List<LoadedRetainerListing> ReadLoadedListings()
    {
        var listings = new List<LoadedRetainerListing>();
        foreach (var item in inventory.GetInventoryItems(GameInventoryType.RetainerMarket))
        {
            if (!item.IsEmpty && item.BaseItemId > 0 && item.Quantity > 0)
            {
                listings.Add(new LoadedRetainerListing(item.BaseItemId, item.Quantity));
            }
        }

        return listings;
    }

    private static string BuildSignature(IEnumerable<LoadedRetainerListing> listings)
    {
        return string.Join('|', listings
            .OrderBy(item => item.ItemId)
            .ThenBy(item => item.Quantity)
            .GroupBy(item => new { item.ItemId, item.Quantity })
            .Select(group => $"{group.Key.ItemId}:{group.Key.Quantity}:{group.Count()}"));
    }

    private static decimal EstimateUnitPrice(uint itemId, IReadOnlyDictionary<uint, AggregatedMarketItem> aggregates)
    {
        if (!aggregates.TryGetValue(itemId, out var aggregate))
        {
            return 0m;
        }

        var quality = aggregate.NormalQuality;
        return quality?.AverageSalePrice?.World?.Price
               ?? quality?.MedianListing?.World?.Price
               ?? quality?.MinListing?.World?.Price
               ?? 0m;
    }

    private sealed record LoadedRetainerListing(uint ItemId, int Quantity);

    private sealed record RetainerListingGroupKey(uint ItemId, int StackSize, decimal UnitPrice);

    private sealed record RetainerListingGroup(uint ItemId, int StackSize, decimal UnitPrice, int ListingCount, int Quantity);
}
