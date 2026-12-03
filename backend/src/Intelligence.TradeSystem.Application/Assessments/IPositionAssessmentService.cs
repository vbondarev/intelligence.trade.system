using Intelligence.TradeSystem.Domain.Assessments;

namespace Intelligence.TradeSystem.Application.Assessments;

/// <summary>Выполняет детерминированную оценку позиции по зафиксированным входным данным.</summary>
public interface IPositionAssessmentService
{
    PositionAssessment Assess(PositionAssessmentInput input);
}
