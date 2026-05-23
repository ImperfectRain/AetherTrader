namespace AetherTrader.Models;

public sealed record ScanProgress(int CompletedBatches, int TotalBatches, string Message)
{
    public static ScanProgress NotStarted { get; } = new(0, 0, "Waiting");
}
