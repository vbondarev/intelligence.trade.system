using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

public sealed class TradeSystemDbContext(DbContextOptions<TradeSystemDbContext> options)
    : DbContext(options)
{
    public DbSet<ExchangeAccountEntity> ExchangeAccounts => Set<ExchangeAccountEntity>();
    public DbSet<ExchangeAccountCredentialEntity> ExchangeAccountCredentials =>
        Set<ExchangeAccountCredentialEntity>();
    public DbSet<PositionEntity> Positions => Set<PositionEntity>();
    public DbSet<PositionEvaluationScheduleEntity> PositionEvaluationSchedules => Set<PositionEvaluationScheduleEntity>();
    internal DbSet<PositionEvaluationSignalEntity> PositionEvaluationSignals => Set<PositionEvaluationSignalEntity>();
    internal DbSet<PositionEvaluationPortfolioWorkEntity> PositionEvaluationPortfolioWork => Set<PositionEvaluationPortfolioWorkEntity>();
    public DbSet<PositionChangeEntity> PositionChanges => Set<PositionChangeEntity>();
    public DbSet<PortfolioStateEntity> PortfolioStates => Set<PortfolioStateEntity>();
    public DbSet<PortfolioPositionStateEntity> PortfolioPositionStates => Set<PortfolioPositionStateEntity>();
    public DbSet<PositionAssessmentEntity> PositionAssessments => Set<PositionAssessmentEntity>();
    public DbSet<PositionAssessmentReasonEntity> PositionAssessmentReasons => Set<PositionAssessmentReasonEntity>();
    public DbSet<RecommendationEntity> Recommendations => Set<RecommendationEntity>();
    public DbSet<RecommendationReasonEntity> RecommendationReasons => Set<RecommendationReasonEntity>();
    public DbSet<RecommendationStabilityStateEntity> RecommendationStabilityStates =>
        Set<RecommendationStabilityStateEntity>();
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();
    public DbSet<OutboxRecoveryEntity> OutboxRecoveries => Set<OutboxRecoveryEntity>();
    public DbSet<ExchangeRealtimeObservationEntity> ExchangeRealtimeObservations =>
        Set<ExchangeRealtimeObservationEntity>();
    public DbSet<PositionObservationCursorEntity> PositionObservationCursors =>
        Set<PositionObservationCursorEntity>();
    public DbSet<MarketMarkPriceEntity> MarketMarkPrices => Set<MarketMarkPriceEntity>();
    public DbSet<ExchangeRestOrderingIntervalEntity> ExchangeRestOrderingIntervals =>
        Set<ExchangeRestOrderingIntervalEntity>();
    public DbSet<ExchangeWalletObservationCursorEntity> ExchangeWalletObservationCursors =>
        Set<ExchangeWalletObservationCursorEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("position_assessment_write_order");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TradeSystemDbContext).Assembly);
    }
}
