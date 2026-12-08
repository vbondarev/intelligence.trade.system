using System.Globalization;
using System.Text.Json;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.Persistence.Mapping;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-Migrations")]
public sealed class TradeSystemDbContextPostgreSqlTests(PostgreSqlMigrationFixture fixture)
{
    private const string C06Migration = "20260907131212_AddUserIsolationIndexes";
    private const string D04Migration = "20260909092129_AddExchangeAccountSyncWatermark";
    private const string BeforeRecommendationStabilityMigration =
        "20260913192851_PersistRecommendationContinuationMetadata";
    private const string BeforeProviderIdentityMigration =
        "20260914220611_PersistRecommendationStabilityState";
    private const string ProviderIdentityMigration =
        "20260919233157_AddExchangeAccountProviderIdentity";
    private const string LatestAssessmentIndexMigration =
        "20260921170115_AddPositionAssessmentLatestIndex";
    private const string TimelineReadIndexesMigration =
        "20260921211621_AddPositionTimelineReadIndexes";
    private const string PositionListReadIndexesMigration =
        "20260924170832_AddPositionListReadIndexes";
    private const string UniqueProviderIdentityMigration =
        "20261006125555_EnforceUniqueExchangeAccountProviderIdentity";
    private const string DisplayNameMigration =
        "20261006190840_AddExchangeAccountDisplayName";
    private const string SettlementAssetMigration =
        "20261007175659_AddPositionSettlementAssetAndAccountUnrealizedPnl";
    private const string RealtimeObservationMigration =
        "20261014183402_AddRealtimeObservationPersistence";
    private const string RecoveryRequestEpochMigration =
        "20261019135427_AddRealtimeObservationRecoveryRequestEpoch";
    private const string RestOrderingIntervalsMigration =
        "20261019151001_AddExchangeRestOrderingIntervals";
    private const string WalletObservationCursorsMigration =
        "20261019194859_AddExchangeWalletObservationCursors";
    private const string DirectAppliedPositionMigration =
        "20261020165814_AddPositionObservationCursorDirectAppliedPosition";
    private const string LatestClosedPositionSlotMigration =
        "20261022000100_AddLatestClosedPositionSlotIndex";
    private const string DisplayEntryPriceMigration =
        "20261203182651_AddPositionDisplayEntryPrice";
    private const string PositionEvaluationSchedulesMigration =
        "20261205132044_AddPositionEvaluationSchedules";
    private const string PositionEvaluationSignalsMigration = "20261207150541_AddPositionEvaluationSignals";
    private const string PositionAssessmentComparisonsMigration = "20261207194628_AddPositionAssessmentComparisons";
    private const string PositionMonitoringMigration = "20261207221316_AddPositionMonitoring";
    private const string ApplicationEventOutboxResilienceMigration = "20261208022753_AddApplicationEventOutboxResilience";

    [Fact]
    public async Task Monitoring_migration_preserves_existing_comparison_without_publishing_history()
    {
        await using var database = await CreateMigrationDatabaseAsync();
        var owner = UserId.New();
        var accountId = ExchangeAccountId.New();
        var positionId = PositionId.New();
        var previousId = PositionAssessmentId.New();
        var assessmentId = PositionAssessmentId.New();
        var observedAt = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

        var comparison = new PositionAssessmentComparison(
            AssessmentComparisonRules.From(PositionAssessmentRules.Default), null, null,
            [new(AssessmentComparisonField.Trend, AssessmentComparisonStatus.Changed, "Bullish", "Bearish", null)]);
        var json = JsonSerializer.Serialize(comparison, PositionAssessmentJson.Options);

        await using (var before = database.CreateContext())
        {
            await before.Database.MigrateAsync(PositionAssessmentComparisonsMigration);
            before.ExchangeAccounts.Add(new()
            {
                Id = accountId.Value, UserId = owner.Value, ExchangeId = ExchangeId.Bybit,
                ProviderAccountId = "h03-upgrade", DisplayName = "Архив", ConnectionStatus = ExchangeAccountConnectionStatus.Connected,
                Version = 1,
            });
            before.Positions.Add(new()
            {
                Id = positionId.Value, ExchangeAccountId = accountId.Value, InstrumentId = "BTCUSDT",
                PositionSide = PositionSide.Long, MarketCategory = MarketCategory.Linear, SettlementAsset = "USDT",
                Size = 1m, FirstDetectedAt = observedAt, LastObservedAt = observedAt,
                TrackingState = PositionTrackingState.Active, Version = 1,
            });
            before.PositionAssessments.AddRange(Assessment(previousId, observedAt), Assessment(assessmentId, observedAt.AddMinutes(1)));
            await before.SaveChangesAsync();
            await before.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO position_assessment_comparisons
                    (assessment_id, position_id, previous_assessment_id, schema_version, result_json)
                VALUES ({assessmentId.Value}, {positionId.Value}, {previousId.Value}, 1, CAST({json} AS jsonb))
                """);
        }

        await using var after = database.CreateContext();
        await after.Database.MigrateAsync();
        Assert.Empty(await after.Database.GetPendingMigrationsAsync());
        var stored = Assert.Single(await after.Set<PositionAssessmentComparisonEntity>().AsNoTracking().ToArrayAsync());
        Assert.Equal(1, stored.SchemaVersion);
        Assert.Equal(assessmentId.Value, stored.AssessmentId);
        Assert.Equal(previousId.Value, stored.PreviousAssessmentId);
        Assert.Null(stored.MonitoringEvidenceJson);
        Assert.Null(stored.MonitoringChangesJson);
        Assert.Null(stored.MonitoringOccurredAt);
        using var original = JsonDocument.Parse(json);
        using var upgraded = JsonDocument.Parse(stored.ResultJson);
        Assert.True(JsonElement.DeepEquals(original.RootElement, upgraded.RootElement));
        var repository = new PositionAssessmentComparisonStore(after, new PositionAssessmentRepository(after));
        var restored = await repository.GetAsync(owner, positionId, assessmentId);
        Assert.NotNull(restored);
        Assert.Equal(previousId, restored.PreviousAssessmentId);
        Assert.Equal(comparison.Fields.AsEnumerable(), restored.Comparison.Fields);
        Assert.Null(restored.MonitoringChanges);
        Assert.Empty(await after.OutboxMessages.ToArrayAsync());

        PositionAssessmentEntity Assessment(PositionAssessmentId id, DateTimeOffset createdAt) => new()
        {
            Id = id.Value, PositionId = positionId.Value, ExchangeAccountId = accountId.Value, InstrumentId = "BTCUSDT",
            PositionObservedAt = observedAt, PortfolioCalculatedAt = observedAt, MarketCapturedAt = observedAt,
            RuleVersion = "assessment-v1", BasePolicyConfigurationVersion = "base-v1", BasePolicyConfigurationHash = "base-hash",
            PolicyConfigurationVersion = "policy-v1", PolicyConfigurationHash = "policy-hash",
            CreatedAt = createdAt, ValidUntil = createdAt.AddMinutes(5),
        };
    }

    private async Task<MigrationDatabaseScope> CreateMigrationDatabaseAsync()
    {
        var databaseName = $"tradesystem_migration_{Guid.NewGuid():N}";
        await fixture.CreateDatabaseAsync(databaseName);
        return new MigrationDatabaseScope(fixture, databaseName);
    }

    private sealed class MigrationDatabaseScope(
        PostgreSqlMigrationFixture fixture,
        string databaseName) : IAsyncDisposable
    {
        public string ConnectionString => fixture.BuildDatabaseConnectionString(databaseName);

        public TradeSystemDbContext CreateContext() =>
            new(new DbContextOptionsBuilder<TradeSystemDbContext>()
                .UseNpgsql(
                    ConnectionString,
                    npgsqlOptions => npgsqlOptions.MigrationsAssembly(
                        typeof(TradeSystemDbContext).Assembly.GetName().Name))
                .Options);

        public async ValueTask DisposeAsync() => await fixture.DropDatabaseAsync(databaseName);
    }

    [Fact]
    public async Task Migrations_apply_to_an_empty_database_without_pending_migrations()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        Assert.Empty(await dbContext.Database.GetAppliedMigrationsAsync());
        await dbContext.Database.MigrateAsync();
        var appliedMigrations = await dbContext.Database.GetAppliedMigrationsAsync();
        Assert.NotEmpty(appliedMigrations);
        Assert.Contains(TimelineReadIndexesMigration, appliedMigrations);
        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
        await AssertTimelineReadIndexesAsync(dbContext);
        AssertTimelineReadIndexSnapshotIsCoherent(dbContext);
        await AssertPositionListIndexesAsync(dbContext);
        Assert.Contains(PositionEvaluationSignalsMigration, appliedMigrations);
        Assert.Contains(PositionAssessmentComparisonsMigration, appliedMigrations);
        Assert.Contains(PositionMonitoringMigration, appliedMigrations);
        Assert.Contains(ApplicationEventOutboxResilienceMigration, appliedMigrations);
        Assert.True(await IndexExistsAsync(dbContext, "ix_assessment_comparisons_monitoring"));
        Assert.True(await IndexExistsAsync(dbContext, "ix_position_evaluation_signals_requested"));
        Assert.True(await IndexExistsAsync(dbContext, "ix_position_evaluation_portfolio_work_due"));
        Assert.True(await IndexExistsAsync(dbContext, "ix_recommendations_evaluation_due"));
        Assert.Equal(
            "timestamp with time zone",
            await dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT data_type AS "Value"
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'recommendations'
                  AND column_name = 'next_evaluation_at'
                """)
                .SingleAsync());
        Assert.Equal(
            "jsonb",
            await dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT data_type AS "Value"
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'recommendations'
                  AND column_name = 'continuation_context_json'
                """)
                .SingleAsync());
        Assert.Equal(
            "YES",
            await dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT is_nullable AS "Value"
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'recommendations'
                  AND column_name = 'next_evaluation_at'
                """)
                .SingleAsync());
        Assert.Equal(
            "YES",
            await dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT is_nullable AS "Value"
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'recommendations'
                  AND column_name = 'continuation_context_json'
                """)
                .SingleAsync());
        Assert.True(
            await dbContext.Database
                .SqlQueryRaw<bool>(
                    """
                    SELECT EXISTS (
                        SELECT 1
                        FROM information_schema.tables
                        WHERE table_schema = 'public'
                          AND table_name = 'recommendation_stability_states')
                    AS "Value"
                    """)
                .SingleAsync());
        Assert.True(
            await dbContext.Database
                .SqlQueryRaw<bool>(
                    """
                    SELECT EXISTS (
                        SELECT 1
                        FROM pg_indexes
                        WHERE schemaname = 'public'
                          AND indexname = 'ux_recommendations_current_position')
                    AS "Value"
                    """)
                .SingleAsync());
        Assert.True(
            await dbContext.Database
                .SqlQueryRaw<bool>(
                    """
                    SELECT condeferrable AS "Value"
                    FROM pg_constraint
                    WHERE conname = 'fk_recommendations_successor'
                    """)
                .SingleAsync());

        await dbContext.Database.MigrateAsync("0");
        Assert.Empty(await dbContext.Database.GetAppliedMigrationsAsync());

        await dbContext.Database.MigrateAsync();
        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Position_list_migration_applies_cleanly_from_immediately_previous_migration()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(TimelineReadIndexesMigration);
        Assert.Equal(
            [
                PositionListReadIndexesMigration,
                UniqueProviderIdentityMigration,
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.False(await IndexExistsAsync(dbContext, "ix_positions_list_order"));
        Assert.False(await IndexExistsAsync(dbContext, "ix_positions_list_account_order"));
        Assert.False(await IndexExistsAsync(dbContext, "ix_positions_list_closed_order"));
        Assert.False(await IndexExistsAsync(dbContext, "ix_positions_instrument_lower"));

        await dbContext.Database.MigrateAsync(PositionListReadIndexesMigration);

        Assert.Equal(
            [
                UniqueProviderIdentityMigration,
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        await AssertPositionListIndexesAsync(dbContext);
    }

    [Fact]
    public async Task Unique_provider_identity_migration_applies_cleanly_from_immediately_previous_migration()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(PositionListReadIndexesMigration);
        Assert.Equal(
            [
                UniqueProviderIdentityMigration,
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.False(await IndexExistsAsync(
            dbContext,
            "ux_exchange_accounts_user_exchange_provider_account_id"));

        await dbContext.Database.MigrateAsync(UniqueProviderIdentityMigration);

        Assert.Equal(
            [
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        var definition = await ReadIndexDefinitionAsync(
            dbContext,
            "ux_exchange_accounts_user_exchange_provider_account_id");
        Assert.StartsWith("CREATE UNIQUE INDEX", definition, StringComparison.Ordinal);
        Assert.Contains("(user_id, exchange_id, provider_account_id)", definition, StringComparison.Ordinal);
        Assert.DoesNotContain(" WHERE ", definition, StringComparison.Ordinal);

        await dbContext.Database.MigrateAsync(PositionListReadIndexesMigration);
        Assert.False(await IndexExistsAsync(
            dbContext,
            "ux_exchange_accounts_user_exchange_provider_account_id"));
    }

    [Fact]
    public async Task Display_name_migration_backfills_existing_rows_with_deterministic_fallback()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(UniqueProviderIdentityMigration);
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO exchange_accounts (
                exchange_account_id, user_id, exchange_id, provider_account_id,
                connection_status, capabilities, version)
            VALUES
                ('6f7c132a-1111-4111-8111-111111111111', '22222222-2222-2222-2222-222222222222',
                 'Bybit', 'provider-active', 'Connected', 3, 4),
                ('0a1b2c3d-2222-4222-8222-222222222222', '22222222-2222-2222-2222-222222222222',
                 'Bybit', 'provider-disabled', 'Disabled', 3, 2);
            """);

        await dbContext.Database.MigrateAsync(DisplayNameMigration);

        Assert.Equal(
            [SettlementAssetMigration, RealtimeObservationMigration, RecoveryRequestEpochMigration, RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        var rows = await dbContext.Database.SqlQueryRaw<DisplayNameRow>(
                """
                SELECT exchange_account_id AS "Id", display_name AS "DisplayName", version AS "Version"
                FROM exchange_accounts
                ORDER BY exchange_account_id
                """)
            .ToArrayAsync();
        Assert.Equal(
            [
                new DisplayNameRow(Guid.Parse("0a1b2c3d-2222-4222-8222-222222222222"), "Bybit 0a1b2c3d", 2),
                new DisplayNameRow(Guid.Parse("6f7c132a-1111-4111-8111-111111111111"), "Bybit 6f7c132a", 4),
            ],
            rows);
        var column = await dbContext.Database.SqlQueryRaw<DisplayNameColumn>(
                """
                SELECT is_nullable AS "IsNullable",
                       column_default AS "ColumnDefault",
                       character_maximum_length AS "MaxLength"
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'exchange_accounts'
                  AND column_name = 'display_name'
                """)
            .SingleAsync();
        Assert.Equal(new DisplayNameColumn("NO", null, 100), column);

        await dbContext.Database.MigrateAsync(UniqueProviderIdentityMigration);
        Assert.Equal(
            0,
            await dbContext.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*)::integer AS "Value"
                    FROM information_schema.columns
                    WHERE table_schema = 'public'
                      AND table_name = 'exchange_accounts'
                      AND column_name = 'display_name'
                    """)
                .SingleAsync());
    }

    [Fact]
    public async Task Settlement_asset_migration_backfills_usdt_usdc_positions_and_portfolio_snapshots()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(DisplayNameMigration);
        await SeedLegacyAccountAsync(dbContext);
        await SeedLegacyPositionAsync(dbContext, "11111111-0000-4000-8000-000000000001", "BTCUSDT", "Linear");
        await SeedLegacyPositionAsync(dbContext, "11111111-0000-4000-8000-000000000002", "ethusdc", "Linear");
        await SeedLegacyPositionAsync(dbContext, "11111111-0000-4000-8000-000000000003", "SOLUSDT", "Linear");
        await SeedLegacyPortfolioAsync(
            dbContext,
            "11111111-0000-4000-8000-000000000001",
            "11111111-0000-4000-8000-000000000002");

        await dbContext.Database.MigrateAsync(SettlementAssetMigration);

        Assert.Equal(
            [RealtimeObservationMigration, RecoveryRequestEpochMigration, RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        var positions = await dbContext.Database.SqlQueryRaw<SettlementAssetRow>(
                """
                SELECT position_id AS "Id", settlement_asset AS "SettlementAsset"
                FROM positions
                ORDER BY position_id
                """)
            .ToArrayAsync();
        Assert.Equal(
            [
                new SettlementAssetRow(Guid.Parse("11111111-0000-4000-8000-000000000001"), "USDT"),
                new SettlementAssetRow(Guid.Parse("11111111-0000-4000-8000-000000000002"), "USDC"),
                new SettlementAssetRow(Guid.Parse("11111111-0000-4000-8000-000000000003"), "USDT"),
            ],
            positions);
        var snapshotPositions = await dbContext.Database.SqlQueryRaw<SettlementAssetRow>(
                """
                SELECT position_id AS "Id", settlement_asset AS "SettlementAsset"
                FROM portfolio_position_states
                ORDER BY sequence
                """)
            .ToArrayAsync();
        Assert.Equal(
            [
                new SettlementAssetRow(Guid.Parse("11111111-0000-4000-8000-000000000001"), "USDT"),
                new SettlementAssetRow(Guid.Parse("11111111-0000-4000-8000-000000000002"), "USDC"),
            ],
            snapshotPositions);
        Assert.Equal(
            1,
            await dbContext.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*)::integer AS "Value"
                    FROM portfolio_states
                    WHERE account_unrealized_pnl IS NULL
                    """)
                .SingleAsync());
        foreach (var table in new[] { "positions", "portfolio_position_states" })
        {
            Assert.Equal(
                "NO",
                await dbContext.Database.SqlQueryRaw<string>(
                        """
                        SELECT is_nullable AS "Value"
                        FROM information_schema.columns
                        WHERE table_schema = 'public'
                          AND table_name = {0}
                          AND column_name = 'settlement_asset'
                        """,
                        table)
                    .SingleAsync());
        }

        await dbContext.Database.MigrateAsync(DisplayNameMigration);
        Assert.False(await ColumnExistsAsync(dbContext, "positions", "settlement_asset"));
        Assert.False(await ColumnExistsAsync(dbContext, "portfolio_position_states", "settlement_asset"));
        Assert.False(await ColumnExistsAsync(dbContext, "portfolio_states", "account_unrealized_pnl"));
    }

    [Theory]
    [InlineData("BTCPERP", "Linear")]
    [InlineData("BTCUSD", "Inverse")]
    public async Task Settlement_asset_migration_rejects_positions_outside_known_linear_scopes_without_mutation(
        string instrumentId,
        string marketCategory)
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(DisplayNameMigration);
        await SeedLegacyAccountAsync(dbContext);
        await SeedLegacyPositionAsync(dbContext, "11111111-0000-4000-8000-000000000001", "BTCUSDT", "Linear");
        await SeedLegacyPositionAsync(dbContext, "11111111-0000-4000-8000-000000000002", instrumentId, marketCategory);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => dbContext.Database.MigrateAsync(SettlementAssetMigration));

        Assert.Contains("Невозможно заполнить positions.settlement_asset", exception.Message, StringComparison.Ordinal);
        Assert.Equal(
            [SettlementAssetMigration, RealtimeObservationMigration, RecoveryRequestEpochMigration, RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.False(await ColumnExistsAsync(dbContext, "positions", "settlement_asset"));
        Assert.Equal(
            2,
            await dbContext.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*)::integer AS "Value"
                    FROM positions
                    """)
                .SingleAsync());
    }

    [Fact]
    public async Task Realtime_observation_migration_upgrades_and_downgrades_from_immediately_previous_migration()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();
        string[] tables = ["exchange_realtime_observations", "position_observation_cursors", "market_mark_prices"];

        await dbContext.Database.MigrateAsync(SettlementAssetMigration);
        await SeedLegacyAccountAsync(dbContext);
        foreach (var table in tables)
        {
            Assert.False(await TableExistsAsync(dbContext, table));
        }

        await dbContext.Database.MigrateAsync(RealtimeObservationMigration);

        Assert.Equal(
            [RecoveryRequestEpochMigration, RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        foreach (var table in tables)
        {
            Assert.True(await TableExistsAsync(dbContext, table));
        }
        Assert.False(await ColumnExistsAsync(dbContext, "exchange_realtime_observations", "recovery_request_epoch"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_rest_ordering_intervals"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_wallet_observation_cursors"));

        Assert.Equal(
            ["exchange_account_id"],
            await ReadPrimaryKeyColumnsAsync(dbContext, "exchange_realtime_observations"));
        Assert.Equal(
            ["exchange_account_id", "market_category", "instrument_id", "position_idx"],
            await ReadPrimaryKeyColumnsAsync(dbContext, "position_observation_cursors"));
        Assert.Equal(
            ["exchange_id", "market_category", "instrument_id"],
            await ReadPrimaryKeyColumnsAsync(dbContext, "market_mark_prices"));
        Assert.Equal(
            "c",
            await ReadForeignKeyDeleteActionAsync(dbContext, "fk_exchange_realtime_observations_exchange_accounts"));
        Assert.Equal(
            "c",
            await ReadForeignKeyDeleteActionAsync(dbContext, "fk_position_observation_cursors_exchange_accounts"));
        Assert.False(await ColumnExistsAsync(dbContext, "market_mark_prices", "exchange_account_id"));
        Assert.False(await ColumnExistsAsync(dbContext, "market_mark_prices", "user_id"));

        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO exchange_realtime_observations (
                exchange_account_id, generation, transport_status, recovery_required)
            VALUES ('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', 1, 'Initializing', TRUE);
            """);
        await Assert.ThrowsAsync<PostgresException>(() => dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO position_observation_cursors (
                exchange_account_id, market_category, instrument_id, position_idx, last_accepted_fingerprint)
            VALUES ('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', 'Linear', 'BTCUSDT', 0, 'fp-1');
            """));
        await Assert.ThrowsAsync<PostgresException>(() => dbContext.Database.ExecuteSqlRawAsync(
            """
            UPDATE exchange_realtime_observations
            SET failure_code = 'retMsg: invalid api key secret'
            WHERE exchange_account_id = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
            """));

        await dbContext.Database.MigrateAsync(RecoveryRequestEpochMigration);

        Assert.Equal(
            [RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.True(await ColumnExistsAsync(dbContext, "exchange_realtime_observations", "recovery_request_epoch"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_rest_ordering_intervals"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_wallet_observation_cursors"));
        Assert.Equal(
            0L,
            await dbContext.Database.SqlQueryRaw<long>(
                    """
                    SELECT recovery_request_epoch AS "Value"
                    FROM exchange_realtime_observations
                    WHERE exchange_account_id = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
                    """)
                .SingleAsync());

        await dbContext.Database.MigrateAsync(RestOrderingIntervalsMigration);

        Assert.Equal(
            [WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.True(await TableExistsAsync(dbContext, "exchange_rest_ordering_intervals"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_wallet_observation_cursors"));
        Assert.Equal(
            ["id"],
            await ReadPrimaryKeyColumnsAsync(dbContext, "exchange_rest_ordering_intervals"));
        Assert.Equal(
            "c",
            await ReadForeignKeyDeleteActionAsync(dbContext, "fk_exchange_rest_ordering_intervals_exchange_accounts"));

        await dbContext.Database.MigrateAsync(LatestClosedPositionSlotMigration);

        Assert.Equal(
            [DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.False(dbContext.Database.HasPendingModelChanges());
        Assert.True(await TableExistsAsync(dbContext, "exchange_wallet_observation_cursors"));
        Assert.True(await IndexExistsAsync(dbContext, "ix_positions_latest_closed_slot"));
        Assert.Equal(
            ["exchange_account_id"],
            await ReadPrimaryKeyColumnsAsync(dbContext, "exchange_wallet_observation_cursors"));
        Assert.Equal(
            "c",
            await ReadForeignKeyDeleteActionAsync(
                dbContext,
                "fk_exchange_wallet_observation_cursors_exchange_accounts"));

        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO exchange_wallet_observation_cursors (
                exchange_account_id, last_message_created_at)
            VALUES (
                'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
                '2026-10-19 12:00:00.123456+00');
            """);
        Assert.Equal(
            new DateTimeOffset(2026, 10, 19, 12, 0, 0, 123, 456, TimeSpan.Zero),
            await dbContext.Database.SqlQueryRaw<DateTimeOffset>(
                    """
                    SELECT last_message_created_at AS "Value"
                    FROM exchange_wallet_observation_cursors
                    WHERE exchange_account_id = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
                    """)
                .SingleAsync());

        await dbContext.Database.MigrateAsync(SettlementAssetMigration);

        Assert.Equal(
            [RealtimeObservationMigration, RecoveryRequestEpochMigration, RestOrderingIntervalsMigration, WalletObservationCursorsMigration, DirectAppliedPositionMigration, LatestClosedPositionSlotMigration, DisplayEntryPriceMigration, PositionEvaluationSchedulesMigration, PositionEvaluationSignalsMigration, PositionAssessmentComparisonsMigration, PositionMonitoringMigration, ApplicationEventOutboxResilienceMigration],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        foreach (var table in tables)
        {
            Assert.False(await TableExistsAsync(dbContext, table));
        }
        Assert.False(await TableExistsAsync(dbContext, "exchange_rest_ordering_intervals"));
        Assert.False(await TableExistsAsync(dbContext, "exchange_wallet_observation_cursors"));

        Assert.Equal(
            1,
            await dbContext.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*)::integer AS "Value"
                    FROM exchange_accounts
                    """)
                .SingleAsync());
    }

    private static Task<bool> TableExistsAsync(TradeSystemDbContext dbContext, string tableName) =>
        dbContext.Database.SqlQueryRaw<bool>(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM information_schema.tables
                    WHERE table_schema = 'public'
                      AND table_name = {0})
                AS "Value"
                """,
                tableName)
            .SingleAsync();

    private static async Task<string[]> ReadPrimaryKeyColumnsAsync(
        TradeSystemDbContext dbContext,
        string tableName) =>
        await dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT attr.attname::text AS "Value"
                FROM pg_index AS idx
                CROSS JOIN LATERAL unnest(idx.indkey) WITH ORDINALITY AS pk_column(attnum, ordinality)
                INNER JOIN pg_attribute AS attr
                    ON attr.attrelid = idx.indrelid
                   AND attr.attnum = pk_column.attnum
                WHERE idx.indrelid = {0}::regclass
                  AND idx.indisprimary
                ORDER BY pk_column.ordinality
                """,
                tableName)
            .ToArrayAsync();

    private static Task<string> ReadForeignKeyDeleteActionAsync(
        TradeSystemDbContext dbContext,
        string constraintName) =>
        dbContext.Database.SqlQueryRaw<string>(
                """
                SELECT confdeltype::text AS "Value"
                FROM pg_constraint
                WHERE conname = {0}
                """,
                constraintName)
            .SingleAsync();

    private static async Task SeedLegacyAccountAsync(TradeSystemDbContext dbContext) =>
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO exchange_accounts (
                exchange_account_id, user_id, exchange_id, provider_account_id,
                display_name, connection_status, capabilities, version)
            VALUES (
                'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', '22222222-2222-2222-2222-222222222222',
                'Bybit', 'provider-settlement', 'Основной', 'Connected', 3, 1);
            """);

    private static async Task SeedLegacyPositionAsync(
        TradeSystemDbContext dbContext,
        string positionId,
        string instrumentId,
        string marketCategory) =>
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO positions (
                position_id, exchange_account_id, instrument_id, position_side,
                position_idx, market_category, size, first_detected_at,
                last_observed_at, tracking_state, version)
            VALUES (
                {0}::uuid, 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', {1}, 'Long', 0, {2}, 1,
                '2026-10-01T10:00:00Z', '2026-10-01T10:00:00Z', 'Active', 1);
            """,
            positionId,
            instrumentId,
            marketCategory);

    private static async Task SeedLegacyPortfolioAsync(
        TradeSystemDbContext dbContext,
        string firstPositionId,
        string secondPositionId) =>
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO portfolio_states (
                portfolio_state_id, exchange_account_id, calculated_at, stale_after,
                total_equity, available_capital, total_unrealized_pnl, is_complete, is_fresh)
            VALUES (
                1, 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', '2026-10-01T10:01:00Z',
                interval '5 minutes', 1000, 800, 15, true, true);

            INSERT INTO portfolio_position_states (
                portfolio_state_id, sequence, position_id, exchange_account_id, instrument_id,
                market_category, position_side, position_idx, tracking_state, size, last_observed_at)
            SELECT 1, ordinality, position.position_id, position.exchange_account_id,
                   position.instrument_id, position.market_category, position.position_side,
                   position.position_idx, position.tracking_state, position.size, position.last_observed_at
            FROM unnest(ARRAY[{0}::uuid, {1}::uuid]) WITH ORDINALITY AS selected(position_id, ordinality)
            INNER JOIN positions AS position ON position.position_id = selected.position_id;
            """,
            firstPositionId,
            secondPositionId);

    private static Task<bool> ColumnExistsAsync(
        TradeSystemDbContext dbContext,
        string tableName,
        string columnName) =>
        dbContext.Database.SqlQueryRaw<bool>(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM information_schema.columns
                    WHERE table_schema = 'public'
                      AND table_name = {0}
                      AND column_name = {1})
                AS "Value"
                """,
                tableName,
                columnName)
            .SingleAsync();

    private sealed record SettlementAssetRow(Guid Id, string SettlementAsset);

    private sealed record DisplayNameRow(Guid Id, string DisplayName, long Version);

    private sealed record DisplayNameColumn(string IsNullable, string? ColumnDefault, int? MaxLength);

    [Fact]
    public async Task Stability_migration_rejects_legacy_duplicate_current_rows_without_mutation()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();
        await dbContext.Database.MigrateAsync(BeforeRecommendationStabilityMigration);
        await SeedLegacyRecommendationsAsync(dbContext, duplicateCurrentRows: true);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => dbContext.Database.MigrateAsync());

        Assert.Contains("duplicate Active/Acknowledged recommendations", exception.Message);
        Assert.Equal(
            2,
            await dbContext.Database.SqlQueryRaw<int>(
                """
                SELECT COUNT(*)::integer AS "Value"
                FROM recommendations
                WHERE position_id = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
                """)
                .SingleAsync());
        Assert.False(
            await dbContext.Database.SqlQueryRaw<bool>(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM information_schema.tables
                    WHERE table_schema = 'public'
                      AND table_name = 'recommendation_stability_states')
                AS "Value"
                """)
                .SingleAsync());
    }

    [Fact]
    public async Task Stability_migration_accepts_legacy_data_with_one_current_row()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();
        await dbContext.Database.MigrateAsync(BeforeRecommendationStabilityMigration);
        await SeedLegacyRecommendationsAsync(dbContext, duplicateCurrentRows: false);

        await dbContext.Database.MigrateAsync(BeforeProviderIdentityMigration);

        Assert.Equal(
            [
                ProviderIdentityMigration,
                LatestAssessmentIndexMigration,
                TimelineReadIndexesMigration,
                PositionListReadIndexesMigration,
                UniqueProviderIdentityMigration,
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.True(
            await dbContext.Database.SqlQueryRaw<bool>(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM pg_indexes
                    WHERE schemaname = 'public'
                      AND indexname = 'ux_recommendations_current_position')
                AS "Value"
                """)
                .SingleAsync());
    }

    [Fact]
    public async Task Timeline_read_indexes_migration_upgrades_from_immediately_preceding_schema()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();
        await using var dbContext = migrationDatabase.CreateContext();

        await dbContext.Database.MigrateAsync(LatestAssessmentIndexMigration);

        Assert.Equal(
            [
                TimelineReadIndexesMigration,
                PositionListReadIndexesMigration,
                UniqueProviderIdentityMigration,
                DisplayNameMigration,
                SettlementAssetMigration,
                RealtimeObservationMigration,
                RecoveryRequestEpochMigration,
                RestOrderingIntervalsMigration,
                WalletObservationCursorsMigration,
                DirectAppliedPositionMigration,
                LatestClosedPositionSlotMigration,
                DisplayEntryPriceMigration,
                PositionEvaluationSchedulesMigration,
                PositionEvaluationSignalsMigration,
                PositionAssessmentComparisonsMigration,
                PositionMonitoringMigration,
                ApplicationEventOutboxResilienceMigration,
            ],
            (await dbContext.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.False(await IndexExistsAsync(
            dbContext,
            "ix_position_changes_position_occurred_at_sequence"));
        Assert.False(await IndexExistsAsync(
            dbContext,
            "ix_recommendations_position_created_at_id"));

        await dbContext.Database.MigrateAsync();

        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
        await AssertTimelineReadIndexesAsync(dbContext);
        AssertTimelineReadIndexSnapshotIsCoherent(dbContext);
        await AssertPositionListIndexesAsync(dbContext);
    }

    private static async Task AssertTimelineReadIndexesAsync(TradeSystemDbContext dbContext)
    {
        var positionChangesIndex = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_position_changes_position_occurred_at_sequence");
        var recommendationsIndex = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_recommendations_position_created_at_id");

        Assert.Contains(
            "position_id, occurred_at DESC, sequence DESC",
            positionChangesIndex,
            StringComparison.Ordinal);
        Assert.Contains(
            "position_id, created_at DESC, recommendation_id DESC",
            recommendationsIndex,
            StringComparison.Ordinal);
    }

    private static async Task AssertPositionListIndexesAsync(
        TradeSystemDbContext dbContext)
    {
        var accountOrder = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_positions_list_account_order");
        var globalOrder = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_positions_list_order");
        var closedOrder = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_positions_list_closed_order");
        var symbol = await ReadIndexDefinitionAsync(
            dbContext,
            "ix_positions_instrument_lower");

        Assert.Contains(
            "exchange_account_id, first_detected_at DESC, position_id DESC",
            accountOrder,
            StringComparison.Ordinal);
        Assert.Contains(
            "first_detected_at DESC, position_id DESC, exchange_account_id",
            globalOrder,
            StringComparison.Ordinal);
        Assert.Contains(
            "exchange_account_id, first_detected_at DESC, position_id DESC",
            closedOrder,
            StringComparison.Ordinal);
        Assert.Contains("tracking_state", closedOrder, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Closed", closedOrder, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lower", symbol, StringComparison.OrdinalIgnoreCase);

        var designTimeModel = dbContext.GetService<IDesignTimeModel>().Model;
        var snapshot = dbContext.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);
        AssertPositionListIndex(
            designTimeModel,
            [nameof(PositionEntity.ExchangeAccountId), nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id)],
            [false, true, true],
            "ix_positions_list_account_order");
        AssertPositionListIndex(
            designTimeModel,
            [nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id), nameof(PositionEntity.ExchangeAccountId)],
            [true, true, false],
            "ix_positions_list_order");
        AssertPositionListIndex(
            designTimeModel,
            [nameof(PositionEntity.ExchangeAccountId), nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id)],
            [false, true, true],
            "ix_positions_list_closed_order");
        AssertPositionListIndex(
            snapshot!.Model,
            [nameof(PositionEntity.ExchangeAccountId), nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id)],
            null,
            "ix_positions_list_account_order");
        AssertPositionListIndex(
            snapshot.Model,
            [nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id), nameof(PositionEntity.ExchangeAccountId)],
            null,
            "ix_positions_list_order");
        AssertPositionListIndex(
            snapshot.Model,
            [nameof(PositionEntity.ExchangeAccountId), nameof(PositionEntity.FirstDetectedAt), nameof(PositionEntity.Id)],
            null,
            "ix_positions_list_closed_order");
    }

    private static async Task<bool> IndexExistsAsync(
        TradeSystemDbContext dbContext,
        string indexName) =>
        await dbContext.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1
                FROM pg_indexes
                WHERE schemaname = 'public'
                  AND indexname = {indexName}) AS "Value"
            """)
            .SingleAsync();

    private static async Task<string> ReadIndexDefinitionAsync(
        TradeSystemDbContext dbContext,
        string indexName) =>
        await dbContext.Database.SqlQuery<string>(
            $"""
            SELECT indexdef AS "Value"
            FROM pg_indexes
            WHERE schemaname = 'public'
              AND indexname = {indexName}
            """)
            .SingleAsync();

    private static void AssertTimelineReadIndexSnapshotIsCoherent(
        TradeSystemDbContext dbContext)
    {
        var snapshot = dbContext.GetService<IMigrationsAssembly>().ModelSnapshot;
        var designTimeModel = dbContext.GetService<IDesignTimeModel>().Model;
        Assert.NotNull(snapshot);

        AssertTimelineIndex(
            designTimeModel,
            typeof(PositionChangeEntity),
            "ix_position_changes_position_occurred_at_sequence",
            ["PositionId", "OccurredAt", "Sequence"],
            assertDescending: true);
        AssertTimelineIndex(
            designTimeModel,
            typeof(RecommendationEntity),
            "ix_recommendations_position_created_at_id",
            ["PositionId", "CreatedAt", "Id"],
            assertDescending: true);
        AssertTimelineIndex(
            snapshot.Model,
            typeof(PositionChangeEntity),
            "ix_position_changes_position_occurred_at_sequence",
            ["PositionId", "OccurredAt", "Sequence"]);
        AssertTimelineIndex(
            snapshot.Model,
            typeof(RecommendationEntity),
            "ix_recommendations_position_created_at_id",
            ["PositionId", "CreatedAt", "Id"]);
    }

    private static void AssertTimelineIndex(
        IModel model,
        Type entityType,
        string indexName,
        IReadOnlyList<string> propertyNames,
        bool assertDescending = false)
    {
        var entity = model.FindEntityType(entityType);
        Assert.NotNull(entity);
        var index = Assert.Single(
            entity!.GetIndexes(),
            candidate => candidate.GetDatabaseName() == indexName);

        Assert.Equal(propertyNames, index.Properties.Select(property => property.Name));
        if (assertDescending)
            Assert.Equal([false, true, true], index.IsDescending);
    }

    private static void AssertPositionListIndex(
        IModel model,
        IReadOnlyList<string> propertyNames,
        IReadOnlyList<bool>? assertDescending,
        string indexName)
    {
        var entity = model.FindEntityType(typeof(PositionEntity));
        Assert.NotNull(entity);
        var index = Assert.Single(
            entity!.GetIndexes(),
            candidate => candidate.GetDatabaseName() == indexName);
        Assert.Equal(propertyNames, index.Properties.Select(property => property.Name));
        if (assertDescending is not null)
        {
            Assert.Equal(assertDescending, index.IsDescending);
        }
    }

    private static async Task SeedLegacyRecommendationsAsync(
        TradeSystemDbContext dbContext,
        bool duplicateCurrentRows)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO exchange_accounts (
                exchange_account_id, user_id, exchange_id, connection_status,
                capabilities, last_synced_at, last_error, version)
            VALUES (
                'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
                'cccccccc-cccc-cccc-cccc-cccccccccccc',
                'Bybit', 'Connected', 3, NULL, NULL, 1);

            INSERT INTO positions (
                position_id, exchange_account_id, instrument_id, position_side,
                position_idx, market_category, size, first_detected_at,
                last_observed_at, tracking_state, version)
            VALUES (
                'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
                'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
                'BTCUSDT', 'Long', 0, 'Linear', 1,
                '2026-09-15T10:00:00Z', '2026-09-15T10:00:00Z',
                'Active', 1);

            INSERT INTO position_assessments (
                position_assessment_id, position_id, exchange_account_id,
                instrument_id, position_observed_at, portfolio_calculated_at,
                market_captured_at, rule_version,
                base_policy_configuration_version, base_policy_configuration_hash,
                policy_configuration_version, policy_configuration_hash,
                result_json, created_at, valid_until, portfolio_risk_decision)
            VALUES (
                'dddddddd-dddd-dddd-dddd-dddddddddddd',
                'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
                'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
                'BTCUSDT', '2026-09-15T10:00:00Z', '2026-09-15T10:00:00Z',
                '2026-09-15T10:00:00Z', 'assessment-v1',
                'policy-v1', 'legacy-hash',
                'policy-v1', 'legacy-hash',
                NULL, '2026-09-15T10:01:00Z', '2026-09-15T11:00:00Z',
                'Blocked');

            INSERT INTO recommendations (
                recommendation_id, position_assessment_id, position_id,
                recommended_action, add_decision, policy_version,
                created_at, valid_until, status, version)
            VALUES
                ('eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee',
                 'dddddddd-dddd-dddd-dddd-dddddddddddd',
                 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
                 'Watch', 'DoNotAdd', 'policy-v1',
                 '2026-09-15T10:02:00Z', '2026-09-15T11:00:00Z',
                 'Active', 1)
                {(duplicateCurrentRows ? ",\n                ('ffffffff-ffff-ffff-ffff-ffffffffffff',\n                 'dddddddd-dddd-dddd-dddd-dddddddddddd',\n                 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',\n                 'Watch', 'DoNotAdd', 'policy-v1',\n                 '2026-09-15T10:03:00Z', '2026-09-15T11:00:00Z',\n                 'Acknowledged', 1)" : string.Empty)};
            """;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task AddConcurrencyVersion_migration_backfills_pre_existing_rows_to_version_one()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync("20260904132342_InitialDomainPersistence");

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var insertCommand = connection.CreateCommand();
            insertCommand.CommandText = """
                INSERT INTO exchange_accounts (
                    exchange_account_id, user_id, exchange_id, connection_status, capabilities,
                    last_synced_at, last_error)
                VALUES (
                    '11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222',
                    'Bybit', 'Connected', 3, NULL, NULL)
                """;
            await insertCommand.ExecuteNonQueryAsync();
        }

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync(BeforeProviderIdentityMigration);

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var selectCommand = connection.CreateCommand();
            selectCommand.CommandText = """
                SELECT version FROM exchange_accounts
                WHERE exchange_account_id = '11111111-1111-1111-1111-111111111111'
                """;
            var version = (long)(await selectCommand.ExecuteScalarAsync())!;

            Assert.Equal(1L, version);
        }
    }

    [Fact]
    public async Task Credential_migration_preserves_existing_account_data()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync(C06Migration);

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var insertCommand = connection.CreateCommand();
            insertCommand.CommandText = """
                INSERT INTO exchange_accounts (
                    exchange_account_id, user_id, exchange_id, connection_status, capabilities,
                    last_synced_at, last_error, version)
                VALUES (
                    '33333333-3333-3333-3333-333333333333',
                    '44444444-4444-4444-4444-444444444444',
                    'Bybit', 'Connected', 3, NULL, NULL, 1)
                """;
            await insertCommand.ExecuteNonQueryAsync();
        }

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync(BeforeProviderIdentityMigration);

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var selectCommand = connection.CreateCommand();
            selectCommand.CommandText = """
                SELECT user_id, last_applied_balance_observation_at,
                    last_applied_positions_observation_at
                FROM exchange_accounts
                WHERE exchange_account_id = '33333333-3333-3333-3333-333333333333'
                """;
            await using (var reader = await selectCommand.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(
                    Guid.Parse("44444444-4444-4444-4444-444444444444"),
                    reader.GetGuid(0));
                Assert.True(reader.IsDBNull(1));
                Assert.True(reader.IsDBNull(2));
            }

            await using var deleteCommand = connection.CreateCommand();
            deleteCommand.CommandText = """
                DELETE FROM exchange_accounts
                WHERE exchange_account_id = '33333333-3333-3333-3333-333333333333'
                """;
            await deleteCommand.ExecuteNonQueryAsync();
            await dbContext.Database.MigrateAsync();

            Assert.True(await dbContext.Database
                .SqlQueryRaw<bool>(
                    """
                    SELECT EXISTS (
                        SELECT 1
                        FROM information_schema.tables
                        WHERE table_schema = 'public'
                          AND table_name = 'exchange_account_credentials')
                    AS "Value"
                    """)
                .SingleAsync());
            var ciphertextConstraint = await dbContext.Database
                .SqlQueryRaw<string>(
                    """
                    SELECT pg_get_constraintdef(oid) AS "Value"
                    FROM pg_constraint
                    WHERE conname = 'ck_exchange_account_credentials_ciphertext_max_length'
                    """)
                .SingleAsync();
            Assert.Contains(
                CredentialProtectionLimits.MaximumPayloadBytes.ToString(CultureInfo.InvariantCulture),
                ciphertextConstraint);
        }
    }

    [Fact]
    public async Task Independent_watermarks_preserve_the_legacy_observation_lower_bound()
    {
        await using var migrationDatabase = await CreateMigrationDatabaseAsync();

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync(D04Migration);

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var insertCommand = connection.CreateCommand();
            insertCommand.CommandText = """
                INSERT INTO exchange_accounts (
                    exchange_account_id, user_id, exchange_id, connection_status, capabilities,
                    last_synced_at, last_error, last_applied_observation_at, version)
                VALUES (
                    '55555555-5555-5555-5555-555555555555',
                    '66666666-6666-6666-6666-666666666666',
                    'Bybit', 'Connected', 3, NULL, NULL,
                    '2026-09-09T10:00:00+00:00', 1)
                """;
            await insertCommand.ExecuteNonQueryAsync();
        }

        await using (var dbContext = migrationDatabase.CreateContext())
        {
            await dbContext.Database.MigrateAsync(BeforeProviderIdentityMigration);

            var expected = new DateTimeOffset(
                2026,
                9,
                9,
                10,
                0,
                0,
                TimeSpan.Zero);

            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            await using var selectCommand = connection.CreateCommand();
            selectCommand.CommandText = """
                SELECT last_applied_balance_observation_at,
                    last_applied_positions_observation_at
                FROM exchange_accounts
                WHERE exchange_account_id = '55555555-5555-5555-5555-555555555555'
                """;
            await using (var reader = await selectCommand.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(expected, reader.GetFieldValue<DateTimeOffset>(0));
                Assert.Equal(expected, reader.GetFieldValue<DateTimeOffset>(1));
            }

            await using var deleteCommand = connection.CreateCommand();
            deleteCommand.CommandText = """
                DELETE FROM exchange_accounts
                WHERE exchange_account_id = '55555555-5555-5555-5555-555555555555'
                """;
            await deleteCommand.ExecuteNonQueryAsync();
            await dbContext.Database.MigrateAsync();
        }
    }
}
