using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AetherTrader.Services;

public sealed unsafe class RetainerRegistryService : IDisposable
{
    private readonly IFramework framework;
    private readonly Configuration configuration;
    private DateTime nextRefresh = DateTime.MinValue;

    public RetainerRegistryService(IFramework framework, Configuration configuration)
    {
        this.framework = framework;
        this.configuration = configuration;
        framework.Update += OnFrameworkUpdate;
    }

    public RetainerSnapshot? ActiveRetainer { get; private set; }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (DateTime.UtcNow < nextRefresh)
        {
            return;
        }

        nextRefresh = DateTime.UtcNow.AddSeconds(2);
        Refresh();
    }

    public void Refresh()
    {
        var manager = RetainerManager.Instance();
        if (manager is null || !manager->IsReady)
        {
            ActiveRetainer = null;
            return;
        }

        var seen = new HashSet<ulong>();
        var count = manager->GetRetainerCount();
        for (uint index = 0; index < count; index++)
        {
            var retainer = manager->GetRetainerBySortedIndex(index);
            if (retainer is null || retainer->RetainerId == 0)
            {
                continue;
            }

            seen.Add(retainer->RetainerId);
            Upsert(retainer->RetainerId, retainer->NameString, retainer->MarketItemCount, retainer->Gil, retainer->ItemCount);
        }

        var active = manager->GetActiveRetainer();
        ActiveRetainer = active is not null && active->RetainerId != 0
            ? Upsert(active->RetainerId, active->NameString, active->MarketItemCount, active->Gil, active->ItemCount)
            : null;

        if (seen.Count > 0)
        {
            configuration.Retainers.RemoveAll(snapshot => snapshot.RetainerId != 0 && !seen.Contains(snapshot.RetainerId));
        }
    }

    private RetainerSnapshot Upsert(ulong retainerId, string name, int openSaleSlots, uint gil, int itemCount)
    {
        var existing = configuration.Retainers.FirstOrDefault(snapshot => snapshot.RetainerId == retainerId);
        if (existing is null)
        {
            existing = new RetainerSnapshot { RetainerId = retainerId };
            configuration.Retainers.Add(existing);
        }

        existing.Name = string.IsNullOrWhiteSpace(name) ? $"Retainer {retainerId:X}" : name;
        existing.OpenSaleSlots = Math.Max(0, openSaleSlots);
        existing.SaleSlotCapacity = 20;
        existing.Gil = gil;
        existing.ItemCount = Math.Max(0, itemCount);
        existing.LastSeen = DateTime.Now;
        return existing;
    }
}
