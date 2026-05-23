using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;

namespace AetherTrader.Services;

public sealed class GilFlowTrackerService : IDisposable
{
    private static readonly GameInventoryType[] Bags =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private readonly IGameInventory inventory;
    private readonly ItemCatalog itemCatalog;
    private readonly List<GilLedgerEntry> pendingEntries = [];
    private readonly Dictionary<uint, int> itemSnapshot = [];
    private long gilSnapshot;

    public GilFlowTrackerService(IGameInventory inventory, ItemCatalog itemCatalog)
    {
        this.inventory = inventory;
        this.itemCatalog = itemCatalog;
        CaptureSnapshot();
        inventory.ItemAdded += OnInventoryChanged;
        inventory.ItemChanged += OnInventoryChanged;
        inventory.ItemRemoved += OnInventoryChanged;
    }

    public long CurrentGil => ReadGil();

    public IReadOnlyList<GilLedgerEntry> DrainEntries()
    {
        var drained = pendingEntries.ToArray();
        pendingEntries.Clear();
        return drained;
    }

    public void Dispose()
    {
        inventory.ItemAdded -= OnInventoryChanged;
        inventory.ItemChanged -= OnInventoryChanged;
        inventory.ItemRemoved -= OnInventoryChanged;
    }

    private void OnInventoryChanged(GameInventoryEvent _, InventoryEventArgs __)
    {
        var currentGil = ReadGil();
        var currentItems = ReadBagQuantities();
        var gilDelta = currentGil - gilSnapshot;
        if (gilDelta != 0)
        {
            AddGilEntry(gilDelta, currentItems);
        }

        gilSnapshot = currentGil;
        itemSnapshot.Clear();
        foreach (var item in currentItems)
        {
            itemSnapshot[item.Key] = item.Value;
        }
    }

    private void AddGilEntry(long gilDelta, IReadOnlyDictionary<uint, int> currentItems)
    {
        if (gilDelta < 0)
        {
            var gainedItems = currentItems
                .Select(item =>
                {
                    itemSnapshot.TryGetValue(item.Key, out var before);
                    return new { ItemId = item.Key, Quantity = item.Value - before };
                })
                .Where(item => item.Quantity > 0)
                .ToArray();
            if (gainedItems.Length > 0)
            {
                foreach (var item in gainedItems)
                {
                    pendingEntries.Add(new GilLedgerEntry
                    {
                        Kind = "Purchase",
                        ItemId = item.ItemId,
                        ItemName = itemCatalog.GetName(item.ItemId),
                        Quantity = item.Quantity,
                        GilDelta = gilDelta / gainedItems.Length,
                        Notes = "Inferred from item gain paired with gil decrease.",
                    });
                }

                return;
            }
        }

        pendingEntries.Add(new GilLedgerEntry
        {
            Kind = gilDelta > 0 ? "Gil Inflow" : "Gil Outflow",
            GilDelta = gilDelta,
            Notes = gilDelta > 0
                ? "Unattributed gil increase. May include retainer sales, quest rewards, trades, or other income."
                : "Unattributed gil decrease. May include teleports, vendor buys, market fees, repairs, trades, or other spending.",
        });
    }

    private void CaptureSnapshot()
    {
        gilSnapshot = ReadGil();
        itemSnapshot.Clear();
        foreach (var item in ReadBagQuantities())
        {
            itemSnapshot[item.Key] = item.Value;
        }
    }

    private Dictionary<uint, int> ReadBagQuantities()
    {
        var quantities = new Dictionary<uint, int>();
        foreach (var bag in Bags)
        {
            foreach (var item in inventory.GetInventoryItems(bag))
            {
                if (item.IsEmpty || item.BaseItemId == 0)
                {
                    continue;
                }

                quantities.TryGetValue(item.BaseItemId, out var current);
                quantities[item.BaseItemId] = current + item.Quantity;
            }
        }

        return quantities;
    }

    private long ReadGil()
    {
        foreach (var item in inventory.GetInventoryItems(GameInventoryType.Currency))
        {
            if (!item.IsEmpty && item.BaseItemId == 1)
            {
                return item.Quantity;
            }
        }

        return 0;
    }
}
