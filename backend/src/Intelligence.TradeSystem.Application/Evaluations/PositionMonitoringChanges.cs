using System.Text.Json;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.Application.Evaluations;

public sealed record PositionMonitoringValue(
    string State, decimal? Value = null, DateTimeOffset? ObservedAt = null, int? PeriodMinutes = null);

public sealed record PositionMonitoringChange(
    string Kind, PositionMonitoringValue Before, PositionMonitoringValue After);

public sealed record PositionMonitoringChangesDocument(
    int SchemaVersion, IReadOnlyList<PositionMonitoringChange> Changes)
{
    public const int CurrentSchemaVersion = 1;
}

internal static class PositionMonitoringChanges
{
    public static IReadOnlyList<PositionMonitoringChange> Build(
        IReadOnlyList<AssessmentFieldComparison> fields,
        PositionMonitoringMarketEvidence? previous,
        PositionMonitoringMarketEvidence? current)
    {
        var changes = new List<PositionMonitoringChange>();
        foreach (var field in fields.OrderBy(field => field.Field))
        {
            if (field is { Status: AssessmentComparisonStatus.Changed, Before: { } before, After: { } after })
            {
                changes.Add(new(
                    JsonNamingPolicy.CamelCase.ConvertName(field.Field.ToString()),
                    new(JsonNamingPolicy.CamelCase.ConvertName(before)),
                    new(JsonNamingPolicy.CamelCase.ConvertName(after))));
            }
        }

        if (previous is null || current is null ||
            previous.ExchangeId != current.ExchangeId || previous.Category != current.Category ||
            previous.RuleVersion != current.RuleVersion ||
            !string.Equals(previous.Symbol, current.Symbol, StringComparison.Ordinal))
        {
            return changes;
        }

        if (previous.OpenInterest is { } previousInterest && current.OpenInterest is { } currentInterest &&
            currentInterest.ObservedAt > previousInterest.ObservedAt && currentInterest.State != previousInterest.State)
        {
            changes.Add(new("openInterest",
                new(previousInterest.State, previousInterest.Value, previousInterest.ObservedAt),
                new(currentInterest.State, currentInterest.Value, currentInterest.ObservedAt)));
        }

        if (previous.Funding is { } previousFunding && current.Funding is { } currentFunding &&
            currentFunding.ObservedAt > previousFunding.ObservedAt && currentFunding.State != previousFunding.State &&
            currentFunding.PeriodMinutes == previousFunding.PeriodMinutes && HasContinuousFunding(previousFunding, currentFunding))
        {
            changes.Add(new("funding",
                new(previousFunding.State, previousFunding.Value, previousFunding.ObservedAt, previousFunding.PeriodMinutes),
                new(currentFunding.State, currentFunding.Value, currentFunding.ObservedAt, currentFunding.PeriodMinutes)));
        }

        return changes;
    }

    private static bool HasContinuousFunding(
        PositionMonitoringFundingEvidence previous, PositionMonitoringFundingEvidence current)
    {
        var anchor = current.History.FirstOrDefault(point => point.ObservedAt == previous.ObservedAt);
        if (anchor is null || anchor.Value != previous.Value)
            return false;

        var period = TimeSpan.FromMinutes(current.PeriodMinutes);
        var time = previous.ObservedAt;
        foreach (var point in current.History.Where(point => point.ObservedAt > previous.ObservedAt))
        {
            if (point.ObservedAt - time != period)
                return false;

            time = point.ObservedAt;
        }

        return time == current.ObservedAt;
    }
}
