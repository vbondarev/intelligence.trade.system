using Npgsql;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal class PositionEvaluationScheduleClock
{
    internal virtual async Task<DateTimeOffset> GetUtcNowAsync(
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT clock_timestamp()", transaction.Connection, transaction);
        var utc = (DateTime)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("PostgreSQL did not return a schedule timestamp."));
        return new DateTimeOffset(utc);
    }
}
