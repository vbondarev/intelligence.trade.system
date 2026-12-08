using Intelligence.TradeSystem.Application.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Intelligence.TradeSystem.Infrastructure.ApplicationEvents;

internal static class ApplicationEventHandlerDispatcher
{
    public static Task<bool> DispatchAsync(
        IServiceProvider services, IApplicationEvent applicationEvent, CancellationToken cancellationToken) =>
        RouteAsync(services, applicationEvent, invoke: true, cancellationToken);

    public static Task<bool> HasHandlersAsync(IServiceProvider services, IApplicationEvent applicationEvent) =>
        RouteAsync(services, applicationEvent, invoke: false, CancellationToken.None);

    public static string SafeEventType(string eventType) => eventType switch
    {
        ApplicationEventTypes.PositionOpened or ApplicationEventTypes.PositionChanged or ApplicationEventTypes.PositionClosed or
        ApplicationEventTypes.ExchangeAccountSyncDegraded or ApplicationEventTypes.ExchangeAccountUpdated or
        ApplicationEventTypes.PortfolioUpdated or ApplicationEventTypes.PositionMonitoringRecorded or
        ApplicationEventTypes.PositionEvaluationUpdated => eventType,
        _ => "unknown",
    };

    private static Task<bool> RouteAsync(
        IServiceProvider services, IApplicationEvent applicationEvent, bool invoke, CancellationToken cancellationToken) =>
        applicationEvent switch
        {
            PositionOpenedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            PositionChangedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            PositionClosedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            ExchangeAccountSyncDegradedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            ExchangeAccountUpdatedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            PortfolioUpdatedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            PositionMonitoringRecordedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            PositionEvaluationUpdatedEventV1 value => HandleAsync(services, value, invoke, cancellationToken),
            _ => Task.FromResult(false),
        };

    private static async Task<bool> HandleAsync<TEvent>(
        IServiceProvider services, TEvent applicationEvent, bool invoke, CancellationToken cancellationToken)
        where TEvent : IApplicationEvent
    {
        var handlers = services.GetServices<IApplicationEventHandler<TEvent>>().ToArray();
        if (invoke)
        {
            foreach (var handler in handlers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await handler.HandleAsync(applicationEvent, cancellationToken).ConfigureAwait(false);
            }
        }

        return handlers.Length != 0;
    }
}
