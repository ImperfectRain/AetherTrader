namespace AetherTrader.Models;

public sealed record FarmTrackingObservation(
    uint BNpcNameId,
    uint ItemId,
    int Kills,
    int Units);
