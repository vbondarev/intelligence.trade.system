using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal static class PositionEvaluationScheduleTelemetry
{
    internal const string MeterName = "Intelligence.TradeSystem.Infrastructure.PositionEvaluationScheduling";
    private const string Prefix = "position.evaluation.scheduling.";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>(Prefix + "attempts", "{attempt}");
    private static readonly Histogram<double> Wait = Meter.CreateHistogram<double>(Prefix + "wait", "ms");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(Prefix + "duration", "ms");
    private static readonly Histogram<double> ProcessingDuration =
        Meter.CreateHistogram<double>(Prefix + "processing_duration", "ms");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>(Prefix + "failures", "{failure}");

    internal static void RecordAttempt(
        string claimKind, string outcome, double processingMs, string? kind, double? waitMs, double? durationMs)
    {
        var tags = new TagList { { "kind", claimKind }, { "outcome", outcome } };
        Attempts.Add(1, tags);
        ProcessingDuration.Record(processingMs, tags);

        if (kind is null || waitMs is not { } wait || durationMs is not { } duration)
            return;

        tags = new TagList { { "kind", kind }, { "outcome", outcome } };
        Wait.Record(wait, tags);
        Duration.Record(duration, tags);
    }

    internal static void RecordFailure(string phase, string reason)
    {
        var tags = new TagList { { "phase", phase }, { "reason", reason } };
        Failures.Add(1, tags);
    }
}
