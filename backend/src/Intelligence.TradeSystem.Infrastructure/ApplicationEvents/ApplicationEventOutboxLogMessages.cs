using Microsoft.Extensions.Logging;

namespace Intelligence.TradeSystem.Infrastructure.ApplicationEvents;

internal static partial class ApplicationEventOutboxLogMessages
{
    [LoggerMessage(1200, LogLevel.Information, "Application event outbox dispatcher is disabled by configuration.")]
    public static partial void LogDisabled(ILogger logger);

    [LoggerMessage(1201, LogLevel.Information, "Application event outbox dispatcher is stopping.")]
    public static partial void LogStopping(ILogger logger);

    [LoggerMessage(1202, LogLevel.Error, "Application event outbox claim failed. ExceptionType={ExceptionType}")]
    public static partial void LogClaimFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(1204, LogLevel.Warning,
        "Не удалось доставить прикладное событие. EventId={EventId}, EventType={EventType}, FailureCategory={FailureCategory}, Outcome={Outcome}")]
    public static partial void LogDeliveryFailed(ILogger logger, Guid eventId, string eventType,
        string? failureCategory, string outcome);

    [LoggerMessage(1205, LogLevel.Debug, "Application event delivered. EventId={EventId}, EventType={EventType}")]
    public static partial void LogDelivered(ILogger logger, Guid eventId, string eventType);

    [LoggerMessage(1207, LogLevel.Warning,
        "Исход доставки прикладного события не подтверждён. EventId={EventId}, EventType={EventType}, ExceptionType={ExceptionType}")]
    public static partial void LogCommitUnknown(ILogger logger, Guid eventId, string eventType, string? exceptionType);

    [LoggerMessage(1208, LogLevel.Information, "Сохранённый исход доставки прикладного события. EventId={EventId}, Outcome={Outcome}")]
    public static partial void LogPersistedOutcome(ILogger logger, Guid eventId, string outcome);

    [LoggerMessage(1209, LogLevel.Warning,
        "Не удалось подтвердить аренду прикладного события. EventId={EventId}, EventType={EventType}, ExceptionType={ExceptionType}")]
    public static partial void LogLeaseUnverified(ILogger logger, Guid eventId, string eventType, string? exceptionType);

    [LoggerMessage(1210, LogLevel.Warning, "Не удалось измерить состояние outbox. ExceptionType={ExceptionType}")]
    public static partial void LogStateSampleFailed(ILogger logger, string? exceptionType);
}
