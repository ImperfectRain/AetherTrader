using System.Collections.Generic;

namespace AetherTrader.Models;

public sealed record RecommendationScanResult<T>(IReadOnlyList<T> Candidates, int ScannedCount);
