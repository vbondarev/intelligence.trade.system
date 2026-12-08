using System.Globalization;
using System.Text.Json;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;

namespace Intelligence.TradeSystem.Api.Operations;

internal abstract record OutboxOperationsCommand
{
    public static OutboxOperationsCommand? Parse(string[] args)
    {
        if (args is ["list"])
            return new ReadCommand(null, 0);
        if (args is ["list", var offset] && ParseNonNegative(offset, out var offsetValue))
            return new ReadCommand(null, offsetValue);
        if (args is ["show", var eventId] && ParseGuid(eventId, out var showId))
            return new ReadCommand(showId, 0);
        if (args is ["requeue", var requested, var owner, var generation, var operation] &&
            ParseGuid(requested, out var requestedId) && ParseGuid(owner, out var ownerId) &&
            ParseNonNegative(generation, out var generationValue) && ParseGuid(operation, out var operationId))
            return new RecoveryCommand(requestedId, ownerId, generationValue, operationId);

        return null;
    }

public abstract Task<int> ExecuteAsync(OutboxOperations store, ILogger logger, CancellationToken cancellationToken);

    private static bool ParseGuid(string value, out Guid result) =>
        Guid.TryParse(value, out result) && result != Guid.Empty;

    private static bool ParseNonNegative(string value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private sealed record ReadCommand(Guid? EventId, int Offset) : OutboxOperationsCommand
    {
        public override async Task<int> ExecuteAsync(OutboxOperations store, ILogger logger, CancellationToken cancellationToken)
        {
            var rows = await store.ReadAsync(EventId, Offset, cancellationToken);
            if (logger.IsEnabled(LogLevel.Information))
                OutboxOperationsCommandLog.LogRows(logger, JsonSerializer.Serialize(rows));
            return EventId is not null && rows.Count == 0 ? 3 : 0;
        }
    }

    private sealed record RecoveryCommand(Guid EventId, Guid UserId, int Generation, Guid OperationId)
        : OutboxOperationsCommand
    {
        public override async Task<int> ExecuteAsync(OutboxOperations store, ILogger logger, CancellationToken cancellationToken)
        {
            var result = await store.RequeueAsync(EventId, UserId, Generation, OperationId, cancellationToken);
            OutboxOperationsCommandLog.LogRecovery(logger, result);
            return result is OutboxRecoveryResult.Requeued or OutboxRecoveryResult.AlreadyRequeued ? 0 : 3;
        }
    }
}

internal static partial class OutboxOperationsCommandLog
{
    [LoggerMessage(1220, LogLevel.Warning,
        "outbox-ops list [offset] | show <event-id> | requeue <event-id> <user-id> <generation> <operation-id>")]
    public static partial void LogUsage(ILogger logger);

    [LoggerMessage(1221, LogLevel.Information, "Состояние доставки outbox: {OutboxDiagnostic}")]
    public static partial void LogRows(ILogger logger, string outboxDiagnostic);

    [LoggerMessage(1222, LogLevel.Information, "Результат восстановления outbox: {OutboxRecoveryResult}")]
    public static partial void LogRecovery(ILogger logger, OutboxRecoveryResult outboxRecoveryResult);

    [LoggerMessage(1223, LogLevel.Error, "Операция outbox завершилась ошибкой ({ExceptionType}).")]
    public static partial void LogFailure(ILogger logger, string exceptionType);
}
