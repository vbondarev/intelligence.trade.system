using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal sealed class PositionEvaluationSignalHandler(
    PositionEvaluationSignalStore store, IOptions<PositionEvaluationScheduleOptions> options)
    : IApplicationEventHandler<PositionOpenedEventV1>, IApplicationEventHandler<PositionChangedEventV1>,
        IApplicationEventHandler<PortfolioUpdatedEventV1>
{
    private bool Enabled => options.Value.Enabled && options.Value.EarlyTriggersEnabled;

    public Task HandleAsync(PositionOpenedEventV1 value, CancellationToken cancellationToken) =>
        Enabled && value.TrackingStateAfter == PositionTrackingState.Active
            ? store.RecordLifecycleAsync(value.UserId, value.ExchangeAccountId, value.PositionId,
                value.PositionChangeSequence, cancellationToken)
            : Task.CompletedTask;

    public Task HandleAsync(PositionChangedEventV1 value, CancellationToken cancellationToken) =>
        Enabled && PositionEvaluationTriggers.IsLifecycleTrigger(value)
            ? store.RecordLifecycleAsync(value.UserId, value.ExchangeAccountId, value.PositionId,
                value.PositionChangeSequence, cancellationToken)
            : Task.CompletedTask;

    public Task HandleAsync(PortfolioUpdatedEventV1 value, CancellationToken cancellationToken) =>
        Enabled ? store.MarkPortfolioDirtyAsync(value.UserId, value.ExchangeAccountId, cancellationToken) : Task.CompletedTask;
}
