using System.Collections.Generic;

namespace AetherTrader.Models;

public sealed record FlipScanResult(
    IReadOnlyList<FlipCandidate> Candidates,
    int ScannedItemCount,
    int ScreeningMatchCount,
    CatalogScanMode CatalogScanMode);
