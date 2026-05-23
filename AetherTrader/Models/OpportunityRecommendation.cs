using System.Collections.Generic;

namespace AetherTrader.Models;

public enum OpportunityKind
{
    Flip,
    Craft,
    Farm,
    Retainer,
    Watch,
}

public sealed record OpportunityRecommendation(
    OpportunityKind Kind,
    string Title,
    string Action,
    decimal ExpectedProfit,
    decimal ExpectedGilPerHour,
    decimal CapitalRequired,
    int SaleSlotsRequired,
    decimal Confidence,
    decimal Score,
    string Rationale);

public sealed record OpportunityDashboard(
    IReadOnlyList<OpportunityRecommendation> Recommendations,
    decimal PlannedSpend,
    decimal PlannedProfit,
    int PlannedSaleSlots,
    int OpenSaleSlots,
    decimal LockedCapital,
    decimal ExpectedOpenRevenue,
    decimal RecentRealizedProfit,
    string Summary);
