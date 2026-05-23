# AetherTrader

AetherTrader is a Dalamud economy-analysis plugin for Final Fantasy XIV. It combines Universalis market data with local game data to recommend flips, crafts, farm loops, route plans, and retainer sale actions.

The plugin is designed as a decision-support tool. It does not automate buying, selling, teleporting, combat, movement, gathering, or crafting.

## Features

- `/atrader` command with main and settings windows.
- Cross-world flip scanner with configurable home world, buy scope, scan size, ROI, profit, sale velocity, tax, and undercut buffer.
- History-aware flip scoring using recent home-world sale history, conservative sell estimates, sale velocity, price spread, and stability labels.
- Current-listing depth validation with buyable units, suggested quantity, home-floor checks, competition penalties, and data center/world display.
- Local market memory that records scan observations and labels items as locally stable, mixed, volatile, or new.
- Flip route planner that spends a liquid-gil budget across high-priority buys and groups the itinerary by data center/world.
- Optional sale-slot-aware route planning for cases where retainer capacity should constrain the shopping list.
- Best Now dashboard that compares flips, crafts, farms, and stale retainer actions in one unified recommendation list.
- Craft recommender using Lumina recipe data and Universalis prices.
- Crafter/gatherer level profile with craft filters for craftable-now, within-five-levels, or full market-data views.
- Stage-aware craft goals for low-level and leveling characters, including profit, leveling, and near-future goal labels.
- One-level intermediate craft-vs-buy costing for recipe ingredients.
- Dynamic monster-drop recommender using supplemental mob drop/spawn data, grouped into nearby spawn clusters.
- Learned farm yield support from manual observations or automatic session tracking of nearby enemy deaths and inventory gains.
- Always-record farm mode that uses the latest scanned farm loops and pauses in duty territories.
- Sales and cashflow ledger for planned flips, retainer listings, confirmed sale revenue, inferred purchases, and unattributed gil inflow/outflow.
- Retainer summary with sale-slot counts, names, gil, inventory count, and automatic open-retainer market listing sync.

## Architecture

- `AetherTrader/Services/UniversalisClient.cs` handles Universalis API calls, request pacing, retries, and short-lived caching.
- `AetherTrader/Services/FlipScanService.cs` screens marketable items, validates sale history and listing depth, and scores flip candidates.
- `AetherTrader/Services/FlipRoutePlannerService.cs` turns flip candidates into budget-aware purchase itineraries.
- `AetherTrader/Services/OpportunityDashboardService.cs` ranks flips, crafts, farms, and retainer actions into a single action list.
- `AetherTrader/Services/CraftRecommendationService.cs` prices craft outputs, direct materials, and one-level craftable intermediates.
- `AetherTrader/Services/FarmRecommendationService.cs` builds market-priced farm loops from mob drop and spawn data.
- `AetherTrader/Services/FarmTrackingService.cs` records local farm observations from enemy death transitions and bag deltas.
- `AetherTrader/Services/RetainerListingTrackerService.cs` syncs the currently loaded retainer market inventory into tracked sale rows.
- `AetherTrader/Services/ItemCatalog.cs` resolves item names and recipes from local game data.
- `AetherTrader/Models` contains API, scanner, planner, and recommendation models.
- `AetherTrader/Windows` contains the Dalamud ImGui windows.

## Building

Open `AetherTrader.sln` or build from the repository root:

```powershell
dotnet build AetherTrader.sln -c Debug
```

The development plugin DLL is emitted at:

```text
AetherTrader/bin/x64/Debug/AetherTrader.dll
```

## Notes and Limitations

Universalis data can be stale, manipulated, sparse, or temporarily rate-limited. AetherTrader therefore treats scan results as leads, not guarantees.

Retainer market inventory containers expose listed item stacks, but exact listing prices and full historical sale rows may require deeper client-structure or addon parsing. When exact prices are not available, AetherTrader links planned flips to retainer rows where possible and otherwise uses home-world market estimates.

Farm drop rates are estimated until enough local observations have been collected. Automatic farm tracking uses nearby visible enemy death transitions and inventory gains, so unrelated bag changes while tracking can pollute learned rates.

Craft recommendations are stage-aware and useful while leveling, but the recipe optimizer is still intentionally conservative. It currently supports direct material pricing and one-level intermediate craft-vs-buy decisions rather than a full recursive production-chain solver.
