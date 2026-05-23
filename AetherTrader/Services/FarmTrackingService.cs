using System;
using System.Collections.Generic;
using System.Linq;
using AetherTrader.Models;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace AetherTrader.Services;

public sealed class FarmTrackingService : IDisposable
{
    private static readonly GameInventoryType[] Bags =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private readonly IFramework framework;
    private readonly IGameInventory inventory;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly IDataManager dataManager;
    private readonly Dictionary<ulong, SeenEnemy> seenEnemies = [];
    private readonly List<RecentKill> recentKills = [];
    private readonly Dictionary<uint, int> inventorySnapshot = [];
    private readonly Dictionary<uint, TrackedEnemy> enemiesByNameId = [];
    private readonly Dictionary<string, List<TrackedEnemy>> enemiesByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(uint BNpcNameId, uint ItemId), MutableObservation> observations = [];
    private HashSet<uint> trackedItems = [];

    public FarmTrackingService(IFramework framework, IGameInventory inventory, IObjectTable objectTable, IClientState clientState, IDataManager dataManager)
    {
        this.framework = framework;
        this.inventory = inventory;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.dataManager = dataManager;
        framework.Update += OnFrameworkUpdate;
        inventory.ItemAdded += OnInventoryChanged;
        inventory.ItemChanged += OnInventoryChanged;
    }

    public bool IsTracking => enemiesByNameId.Count > 0;

    public string ActiveFarmName { get; private set; } = string.Empty;

    public bool IsAlwaysRecording { get; private set; }

    public bool IsPausedByDuty => IsDutyTerritory();

    public void Start(FarmCandidate candidate)
    {
        Stop();
        IsAlwaysRecording = false;
        ActiveFarmName = candidate.Farm;
        Configure([candidate]);
    }

    public void StartAlways(IEnumerable<FarmCandidate> candidates)
    {
        Stop();
        IsAlwaysRecording = true;
        ActiveFarmName = "Always record";
        Configure(candidates);
    }

    private void Configure(IEnumerable<FarmCandidate> candidates)
    {
        trackedItems = [];
        foreach (var candidate in candidates)
        {
            trackedItems.UnionWith(candidate.Detail.Drops.Select(drop => drop.ItemId));
            foreach (var enemy in candidate.Detail.Enemies)
            {
                var tracked = new TrackedEnemy(
                    enemy.BNpcNameId,
                    NormalizeName(enemy.Name),
                    enemy.Drops.Select(drop => drop.ItemId).ToHashSet());
                enemiesByNameId[tracked.BNpcNameId] = tracked;
                if (!enemiesByName.TryGetValue(tracked.Name, out var named))
                {
                    named = [];
                    enemiesByName[tracked.Name] = named;
                }

                named.Add(tracked);
                foreach (var drop in enemy.Drops)
                {
                    observations.TryAdd((enemy.BNpcNameId, drop.ItemId), new MutableObservation());
                }
            }
        }

        CaptureInventorySnapshot();
    }

    public IReadOnlyList<FarmTrackingObservation> Stop()
    {
        var result = GetObservations();
        ActiveFarmName = string.Empty;
        IsAlwaysRecording = false;
        trackedItems = [];
        enemiesByNameId.Clear();
        enemiesByName.Clear();
        seenEnemies.Clear();
        recentKills.Clear();
        inventorySnapshot.Clear();
        observations.Clear();
        return result;
    }

    public FarmTrackingObservation? GetObservation(uint bNpcNameId, uint itemId)
    {
        return observations.TryGetValue((bNpcNameId, itemId), out var observation)
            ? new FarmTrackingObservation(bNpcNameId, itemId, observation.Kills, observation.Units)
            : null;
    }

    public IReadOnlyList<FarmTrackingObservation> GetObservations()
    {
        return observations
            .Select(entry => new FarmTrackingObservation(entry.Key.BNpcNameId, entry.Key.ItemId, entry.Value.Kills, entry.Value.Units))
            .ToArray();
    }

    public IReadOnlyList<FarmTrackingObservation> DrainObservations()
    {
        var drained = GetObservations()
            .Where(observation => observation.Kills > 0 || observation.Units > 0)
            .ToArray();
        foreach (var observation in observations.Values)
        {
            observation.Kills = 0;
            observation.Units = 0;
        }

        return drained;
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        inventory.ItemAdded -= OnInventoryChanged;
        inventory.ItemChanged -= OnInventoryChanged;
        Stop();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!IsTracking || IsDutyTerritory())
        {
            return;
        }

        var visibleIds = new HashSet<ulong>();
        foreach (var gameObject in objectTable)
        {
            if (gameObject is not IBattleNpc battleNpc || !battleNpc.IsValid())
            {
                continue;
            }

            var name = NormalizeName(battleNpc.Name.ToString());
            if (!enemiesByName.TryGetValue(name, out var enemies))
            {
                continue;
            }

            visibleIds.Add(battleNpc.GameObjectId);
            if (!seenEnemies.TryGetValue(battleNpc.GameObjectId, out var seen))
            {
                seenEnemies[battleNpc.GameObjectId] = new SeenEnemy(enemies[0].BNpcNameId, battleNpc.IsDead);
                continue;
            }

            if (!seen.WasDead && battleNpc.IsDead)
            {
                RecordKill(seen.BNpcNameId);
            }

            seenEnemies[battleNpc.GameObjectId] = seen with { WasDead = battleNpc.IsDead };
        }

        foreach (var vanished in seenEnemies.Keys.Where(id => !visibleIds.Contains(id)).ToArray())
        {
            seenEnemies.Remove(vanished);
        }

        recentKills.RemoveAll(kill => DateTime.UtcNow - kill.At > TimeSpan.FromSeconds(12));
    }

    private void RecordKill(uint bNpcNameId)
    {
        if (!enemiesByNameId.TryGetValue(bNpcNameId, out var enemy))
        {
            return;
        }

        foreach (var itemId in enemy.ItemIds)
        {
            if (observations.TryGetValue((bNpcNameId, itemId), out var observation))
            {
                observation.Kills++;
            }
        }

        recentKills.Add(new RecentKill(bNpcNameId, DateTime.UtcNow));
    }

    private void OnInventoryChanged(GameInventoryEvent _, InventoryEventArgs __)
    {
        if (!IsTracking || IsDutyTerritory())
        {
            return;
        }

        var current = ReadTrackedBagQuantities();
        foreach (var itemId in trackedItems)
        {
            inventorySnapshot.TryGetValue(itemId, out var before);
            current.TryGetValue(itemId, out var after);
            var gained = after - before;
            if (gained > 0)
            {
                RecordDrop(itemId, gained);
            }
        }

        inventorySnapshot.Clear();
        foreach (var item in current)
        {
            inventorySnapshot[item.Key] = item.Value;
        }
    }

    private void RecordDrop(uint itemId, int units)
    {
        var recent = recentKills
            .LastOrDefault(kill =>
                enemiesByNameId.TryGetValue(kill.BNpcNameId, out var enemy) &&
                enemy.ItemIds.Contains(itemId));
        if (recent is null || !observations.TryGetValue((recent.BNpcNameId, itemId), out var observation))
        {
            return;
        }

        observation.Units += units;
    }

    private void CaptureInventorySnapshot()
    {
        inventorySnapshot.Clear();
        foreach (var item in ReadTrackedBagQuantities())
        {
            inventorySnapshot[item.Key] = item.Value;
        }
    }

    private Dictionary<uint, int> ReadTrackedBagQuantities()
    {
        var quantities = trackedItems.ToDictionary(itemId => itemId, _ => 0);
        foreach (var bag in Bags)
        {
            foreach (var item in inventory.GetInventoryItems(bag))
            {
                if (!item.IsEmpty && quantities.ContainsKey(item.BaseItemId))
                {
                    quantities[item.BaseItemId] += item.Quantity;
                }
            }
        }

        return quantities;
    }

    private static string NormalizeName(string name) => name.Trim();

    private bool IsDutyTerritory()
    {
        if (clientState.TerritoryType == 0)
        {
            return false;
        }

        var sheet = dataManager.GetExcelSheet<TerritoryType>();
        return sheet.TryGetRow(clientState.TerritoryType, out var territory) &&
               territory.ContentFinderCondition.RowId > 0;
    }

    private sealed record SeenEnemy(uint BNpcNameId, bool WasDead);

    private sealed record RecentKill(uint BNpcNameId, DateTime At);

    private sealed record TrackedEnemy(uint BNpcNameId, string Name, HashSet<uint> ItemIds);

    private sealed class MutableObservation
    {
        public int Kills { get; set; }
        public int Units { get; set; }
    }
}
