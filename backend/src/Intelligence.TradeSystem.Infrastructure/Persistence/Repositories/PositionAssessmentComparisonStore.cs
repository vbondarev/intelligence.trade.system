using System.Text.Json;
using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.Infrastructure.Persistence.Mapping;
using Microsoft.EntityFrameworkCore;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;

internal sealed class PositionAssessmentComparisonStore(
    TradeSystemDbContext dbContext,
    IPositionAssessmentRepository assessments) : IPositionAssessmentComparisonStore
{
    private const int SchemaVersion = 1;

    public async Task<StoredPositionAssessmentComparison?> GetAsync(
        UserId userId, PositionId positionId, PositionAssessmentId assessmentId,
        CancellationToken cancellationToken = default)
    {
        var entity = await FindAsync(userId, positionId, assessmentId, cancellationToken);
        return entity is null ? null : Restore(entity);
    }

    public async Task<PositionAssessmentComparisonBaseline?> GetBaselineAsync(
        UserId userId, PositionId positionId, CancellationToken cancellationToken)
    {
        var owned = OwnedAssessments(userId, positionId);
        var chronological = await owned
            .OrderByDescending(assessment => assessment.CreatedAt)
            .ThenByDescending(assessment => assessment.Id)
            .Select(assessment => new { assessment.Id, assessment.CreatedAt, assessment.WriteOrder })
            .FirstOrDefaultAsync(cancellationToken);
        if (chronological is null)
            return null;

        var committed = await owned
            .Where(assessment => assessment.WriteOrder != null)
            .OrderByDescending(assessment => assessment.WriteOrder)
            .Select(assessment => new { assessment.Id, assessment.CreatedAt, assessment.WriteOrder })
            .FirstOrDefaultAsync(cancellationToken);
        var basis = committed ?? chronological;
        var id = PositionAssessmentId.FromGuid(basis.Id);
        var assessment = await assessments.GetByIdAsync(userId, id, cancellationToken)
            ?? throw new ConcurrencyConflictException("The comparison baseline is no longer available.");
        var comparison = await GetAsync(userId, positionId, id, cancellationToken);
        var recommendation = comparison is null
            ? await GetHistoricalRecommendationAsync(owned, positionId, basis.Id, basis.CreatedAt, cancellationToken)
            : comparison.Comparison.PublishedRecommendation;
        return new(assessment, chronological.CreatedAt, comparison?.Comparison.Rules, recommendation,
            comparison?.Comparison.MarketEvidence, comparison?.MonitoringEvidence);
    }

    public async Task SaveAsync(
        UserId userId, PositionId positionId, PositionAssessmentId assessmentId,
        StoredPositionAssessmentComparison comparison, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Assessment comparison requires the evaluation transaction.");

        var owned = OwnedAssessments(userId, positionId);
        var previousId = comparison.PreviousAssessmentId?.Value;
        if (previousId == assessmentId.Value ||
            !await owned.AnyAsync(assessment => assessment.Id == assessmentId.Value, cancellationToken) ||
            (previousId.HasValue && !await owned.AnyAsync(assessment => assessment.Id == previousId, cancellationToken)))
        {
            throw new ConcurrencyConflictException("The assessment comparison pair is outside its position scope.");
        }

        var existing = await FindAsync(userId, positionId, assessmentId, cancellationToken);
        var resultJson = JsonSerializer.Serialize(comparison.Comparison, PositionAssessmentJson.Options);
        var evidenceJson = comparison.MonitoringEvidence is { } evidence
            ? JsonSerializer.Serialize(new MonitoringEvidenceDocument(SchemaVersion, evidence), PositionAssessmentJson.Options)
            : null;
        var changesJson = comparison.MonitoringChanges is { } changes
            ? JsonSerializer.Serialize(changes, PositionAssessmentJson.Options)
            : null;
        if (existing is not null)
        {
            if (existing.SchemaVersion != SchemaVersion || existing.PreviousAssessmentId != previousId ||
                existing.MonitoringOccurredAt != comparison.MonitoringOccurredAt ||
                !JsonEquals(resultJson, existing.ResultJson) ||
                !JsonEquals(evidenceJson, existing.MonitoringEvidenceJson) ||
                !JsonEquals(changesJson, existing.MonitoringChangesJson))
            {
                throw new ConcurrencyConflictException("The assessment already has a different comparison.");
            }

            return;
        }

        dbContext.Set<PositionAssessmentComparisonEntity>().Add(new()
        {
            AssessmentId = assessmentId.Value,
            PositionId = positionId.Value,
            PreviousAssessmentId = previousId,
            SchemaVersion = SchemaVersion,
            ResultJson = resultJson,
            MonitoringEvidenceJson = evidenceJson,
            MonitoringOccurredAt = comparison.MonitoringOccurredAt,
            MonitoringChangesJson = changesJson
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private Task<PositionAssessmentComparisonEntity?> FindAsync(
        UserId userId, PositionId positionId, PositionAssessmentId assessmentId, CancellationToken cancellationToken)
    {
        var owned = OwnedAssessments(userId, positionId);
        return dbContext.Set<PositionAssessmentComparisonEntity>().AsNoTracking().SingleOrDefaultAsync(
            comparison => comparison.PositionId == positionId.Value &&
                comparison.AssessmentId == assessmentId.Value &&
                owned.Any(assessment => assessment.Id == comparison.AssessmentId),
            cancellationToken);
    }

    private IQueryable<PositionAssessmentEntity> OwnedAssessments(UserId userId, PositionId positionId) =>
        dbContext.PositionAssessments.AsNoTracking().Where(assessment =>
            assessment.PositionId == positionId.Value &&
            dbContext.Positions.Any(position => position.Id == assessment.PositionId &&
                position.ExchangeAccountId == assessment.ExchangeAccountId &&
                dbContext.ExchangeAccounts.Any(account => account.Id == position.ExchangeAccountId &&
                    account.UserId == userId.Value)));

    private async Task<PublishedRecommendationState?> GetHistoricalRecommendationAsync(
        IQueryable<PositionAssessmentEntity> owned, PositionId positionId, Guid basisId, DateTimeOffset basisCreatedAt,
        CancellationToken cancellationToken)
    {
        // Все кандидаты читаются до следующего write, под той же блокировкой позиции.
        var candidates = await (
            from recommendation in dbContext.Recommendations.AsNoTracking()
            join assessment in owned on recommendation.AssessmentId equals assessment.Id
            where recommendation.PositionId == positionId.Value &&
                (assessment.Id == basisId || assessment.WriteOrder != null || assessment.CreatedAt <= basisCreatedAt)
            orderby (assessment.Id == basisId) descending, assessment.WriteOrder.HasValue descending,
                assessment.WriteOrder descending, assessment.CreatedAt descending,
                recommendation.CreatedAt descending, recommendation.Id descending
            select new
            {
                Recommendation = new PublishedRecommendationState(recommendation.Id, recommendation.RecommendedAction,
                    recommendation.AddDecision, recommendation.Priority),
                assessment.Id,
                assessment.WriteOrder,
                assessment.CreatedAt
            })
            .Take(2)
            .ToArrayAsync(cancellationToken);

        if (candidates.Length == 0)
            return null;
        var first = candidates[0];
        if (candidates.Length == 2 &&
            (first.Id == candidates[1].Id ||
                (first.Id != basisId && first.WriteOrder is null && candidates[1].WriteOrder is null &&
                    (first.CreatedAt == candidates[1].CreatedAt || first.CreatedAt == basisCreatedAt))))
        {
            return null;
        }
        if (first.Id != basisId && first.WriteOrder is null && first.CreatedAt == basisCreatedAt)
            return null;

        return first.Recommendation;
    }

    private static StoredPositionAssessmentComparison Restore(PositionAssessmentComparisonEntity entity)
    {
        if (entity.SchemaVersion != SchemaVersion)
            throw new InvalidOperationException("Unsupported assessment comparison schema version.");

        var document = JsonSerializer.Deserialize<PositionAssessmentComparison>(entity.ResultJson, PositionAssessmentJson.Options)
            ?? throw new InvalidOperationException("The saved assessment comparison is missing.");
        var evidence = entity.MonitoringEvidenceJson is { } evidenceJson
            ? JsonSerializer.Deserialize<MonitoringEvidenceDocument>(evidenceJson, PositionAssessmentJson.Options)
            : null;
        var changes = entity.MonitoringChangesJson is { } changesJson
            ? JsonSerializer.Deserialize<PositionMonitoringChangesDocument>(changesJson, PositionAssessmentJson.Options)
            : null;
        if (evidence is { SchemaVersion: not SchemaVersion } ||
            changes is { SchemaVersion: not PositionMonitoringChangesDocument.CurrentSchemaVersion })
        {
            throw new InvalidOperationException("Версия данных сопровождения оценки не поддерживается.");
        }

        return new(entity.PreviousAssessmentId is { } previous ? PositionAssessmentId.FromGuid(previous) : null,
            document, evidence?.Evidence, entity.MonitoringOccurredAt, changes);
    }

    private static bool JsonEquals(string? left, string? right)
    {
        if (left is null || right is null)
            return left == right;

        using var leftDocument = JsonDocument.Parse(left);
        using var rightDocument = JsonDocument.Parse(right);
        return JsonElement.DeepEquals(leftDocument.RootElement, rightDocument.RootElement);
    }

    private sealed record MonitoringEvidenceDocument(int SchemaVersion, PositionMonitoringMarketEvidence Evidence);
}