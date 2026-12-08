using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal enum PositionEvaluationCommitPhase
{
    Claim,
    Preflight,
    Evaluation,
    Finish,
}

internal enum PositionEvaluationCommitFailure
{
    Rejected,
    Unconfirmed,
}

internal sealed class PositionEvaluationCommitException(
    PositionEvaluationCommitPhase phase,
    PositionEvaluationCommitFailure failure,
    Exception innerException)
    : Exception("Position evaluation transaction commit failed.", innerException)
{
    internal PositionEvaluationCommitPhase Phase { get; } = phase;
    internal PositionEvaluationCommitFailure Failure { get; } = failure;
}

internal sealed class PositionEvaluationCommitScope(IDbContextTransaction transaction) : IAsyncDisposable
{
    private bool commitFailed;

    internal IDbContextTransaction Transaction => transaction;

    internal async Task CommitAsync(PositionEvaluationCommitPhase? phase, CancellationToken cancellationToken)
    {
        try
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (phase is not null)
        {
            commitFailed = true;
            var failure = exception is PostgresException postgres &&
                (postgres.SqlState.StartsWith("23", StringComparison.Ordinal) ||
                    postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
                ? PositionEvaluationCommitFailure.Rejected
                : PositionEvaluationCommitFailure.Unconfirmed;
            throw new PositionEvaluationCommitException(phase.Value, failure, exception);
        }
    }

    internal async Task RollbackAsync()
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) when (commitFailed)
        {
            // Ошибка очистки не должна подменять уже классифицированный исход commit.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception) when (commitFailed)
        {
            // В частности, сервер мог завершить транзакцию до разрыва соединения.
        }
    }
}
