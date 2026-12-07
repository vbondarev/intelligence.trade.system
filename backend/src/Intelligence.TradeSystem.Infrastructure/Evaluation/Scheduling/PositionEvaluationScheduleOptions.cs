using Microsoft.Extensions.Options;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal sealed class PositionEvaluationScheduleOptions
{
    internal const string SectionName = "PositionEvaluationScheduling";

    public bool Enabled { get; set; }
    public bool EarlyTriggersEnabled { get; set; }
    public decimal AdverseMoveAtrMultiplier { get; set; } = 1m;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);
    public int DiscoveryBatchSize { get; set; } = 256;
    public int MaxChecksPerSweep { get; set; } = 8;
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);
}

internal sealed class PositionEvaluationScheduleOptionsValidator : IValidateOptions<PositionEvaluationScheduleOptions>
{
    public ValidateOptionsResult Validate(string? name, PositionEvaluationScheduleOptions options)
    {
        var errors = new List<string>();
        CheckInterval(options.Interval, nameof(options.Interval), errors);
        CheckInterval(options.PollInterval, nameof(options.PollInterval), errors);
        CheckInterval(options.AttemptTimeout, nameof(options.AttemptTimeout), errors);
        CheckInterval(options.LeaseDuration, nameof(options.LeaseDuration), errors);

        if (options.PollInterval > options.Interval)
            errors.Add("PositionEvaluationScheduling:PollInterval must not exceed Interval.");
        if (options.LeaseDuration <= options.AttemptTimeout)
            errors.Add("PositionEvaluationScheduling:LeaseDuration must exceed AttemptTimeout.");
        if (options.DiscoveryBatchSize is < 1 or > 4096)
            errors.Add("PositionEvaluationScheduling:DiscoveryBatchSize must be between 1 and 4096.");
        if (options.MaxChecksPerSweep is < 1 or > 128)
            errors.Add("PositionEvaluationScheduling:MaxChecksPerSweep must be between 1 and 128.");

        if (options.AdverseMoveAtrMultiplier is <= 0m or > 10m)
            errors.Add("PositionEvaluationScheduling:AdverseMoveAtrMultiplier must be greater than zero and at most 10.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void CheckInterval(TimeSpan value, string name, List<string> errors)
    {
        if (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromDays(1))
            errors.Add($"PositionEvaluationScheduling:{name} must be between one second and one day.");
    }
}
