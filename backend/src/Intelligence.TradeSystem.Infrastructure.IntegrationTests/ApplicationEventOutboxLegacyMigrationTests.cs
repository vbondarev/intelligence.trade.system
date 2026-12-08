using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-Migrations")]
public sealed class ApplicationEventOutboxLegacyMigrationTests(PostgreSqlMigrationFixture fixture)
{
    [Fact]
    public async Task Upgrade_preserves_delivery_state_and_recovers_only_verifiable_lifecycle_keys()
    {
        var databaseName = "outbox_upgrade_" + Guid.NewGuid().ToString("N");
        await fixture.CreateDatabaseAsync(databaseName);
        try
        {
            var options = new DbContextOptionsBuilder<TradeSystemDbContext>()
                .UseNpgsql(fixture.BuildDatabaseConnectionString(databaseName)).Options;
            await using var db = new TradeSystemDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261207221316_AddPositionMonitoring");

            var owner = Guid.NewGuid();
            var account = Guid.NewGuid();
            var position = Guid.NewGuid();
            var initial = ApplicationEventOutboxPostgreSqlTests.Lifecycle(owner, account, position, 1);
            var trusted = initial with { OccurredAt = initial.OccurredAt.AddTicks(9) };
            var processed = ApplicationEventOutboxPostgreSqlTests.Lifecycle(owner, account, position, 2);
            var invalid = ApplicationEventOutboxPostgreSqlTests.Lifecycle(owner, account, position, 3);
            var unavailable = ApplicationEventOutboxPostgreSqlTests.Lifecycle(owner, account, position, 4);
            var forged = trusted with { EventId = Guid.NewGuid(), UserId = Guid.NewGuid() };
            await ApplicationEventOutboxPostgreSqlTests.SeedScopeAsync(db, owner, account, position);
            db.PositionChanges.AddRange(
                ApplicationEventOutboxPostgreSqlTests.Change(trusted),
                ApplicationEventOutboxPostgreSqlTests.Change(processed),
                ApplicationEventOutboxPostgreSqlTests.Change(invalid),
                ApplicationEventOutboxPostgreSqlTests.Change(unavailable));
            await db.SaveChangesAsync();

            var trustedPayload = ApplicationEventSerializer.Serialize(trusted).Payload;
            await InsertLegacyAsync(db, trusted, trustedPayload, 1, 2, null);
            await InsertLegacyAsync(db, processed, ApplicationEventSerializer.Serialize(processed).Payload,
                1, 1, processed.OccurredAt);
            await InsertLegacyAsync(db, invalid, "{\"positionId\":\"не UUID\",\"positionChangeSequence\":999999999999999}", 1, 0, null);
            await InsertLegacyAsync(db, unavailable, ApplicationEventSerializer.Serialize(unavailable).Payload,
                9, 0, null);
            await InsertLegacyAsync(db, forged, ApplicationEventSerializer.Serialize(forged).Payload, 1, 0, null);

            await migrator.MigrateAsync();
            var rows = await db.OutboxMessages.AsNoTracking().ToDictionaryAsync(row => row.EventId);
            Assert.Equal(new OutboxLifecycleKey(owner, position, 1), rows[trusted.EventId].LifecycleKey);
            Assert.Equal(2, rows[trusted.EventId].AttemptCount);
            Assert.Equal(processed.OccurredAt, rows[processed.EventId].ProcessedAt);
            Assert.Equal(new OutboxLifecycleKey(owner, position, 2), rows[processed.EventId].LifecycleKey);
            foreach (var anomaly in new[] { invalid.EventId, unavailable.EventId, forged.EventId })
            {
                Assert.True(rows[anomaly].LifecycleGap);
                Assert.Null(rows[anomaly].LifecycleKey);
            }

            await using var services = new ServiceCollection().BuildServiceProvider();
            var operations = new OutboxOperations(db, services);
            Assert.True(Assert.Single(await operations.ReadAsync(trusted.EventId, 0, CancellationToken.None)).HistoricalGap);
            Assert.True(Assert.Single(await operations.ReadAsync(invalid.EventId, 0, CancellationToken.None)).LifecycleGap);
        }
        finally
        {
            await fixture.DropDatabaseAsync(databaseName);
        }
    }

    private static Task<int> InsertLegacyAsync(TradeSystemDbContext db, PositionChangedEventV1 value,
        string payload, int schemaVersion, int attempts, DateTimeOffset? processed) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox_messages
                (event_id, event_type, schema_version, occurred_at, created_at, payload, attempt_count,
                 next_attempt_at, processed_at)
            VALUES
                ({value.EventId}, {value.EventType}, {schemaVersion}, {value.OccurredAt}, {value.OccurredAt},
                 CAST({payload} AS jsonb), {attempts}, {value.OccurredAt}, {processed})
            """);
}
