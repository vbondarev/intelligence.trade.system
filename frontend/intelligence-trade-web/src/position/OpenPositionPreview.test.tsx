import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { evaluationFixture } from '../test/positionFixtures';
import { OpenPositionAssessment } from './OpenPositionPreview';

describe('сводка оценки открытой позиции', () => {
  it('различает время последней оценки и действующей рекомендации от прежней оценки', async () => {
    const evaluation = evaluationFixture();
    evaluation.assessment.evaluatedAt = '2026-10-12T10:10:00Z';
    evaluation.recommendation!.createdAt = '2026-10-12T10:01:00Z';
    evaluation.recommendation!.assessmentId = 'previous-assessment';
    render(
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:11:00Z')} marketCapturedAt={null}>
        {null}
      </OpenPositionAssessment>,
    );
    const panel = screen.getByRole('region', { name: 'Рекомендация' });
    expect(within(panel).getByText('Последняя оценка').querySelector('time')).toHaveAttribute('datetime', evaluation.assessment.evaluatedAt);
    expect(within(panel).getByText('Рекомендация сформирована').querySelector('time')).toHaveAttribute('datetime', evaluation.recommendation!.createdAt);
    expect(within(panel).getByText('Обоснование оценки').parentElement).not.toHaveAttribute('open');
    await userEvent.click(within(panel).getByText('Обоснование оценки'));
    expect(within(panel).getByText('Обоснование оценки').parentElement).toHaveAttribute('open');
  });

  it('показывает отсутствие рекомендации и истечение срока оценки отдельными сообщениями', () => {
    const evaluation = evaluationFixture({ recommendation: null });
    evaluation.assessment.validUntil = '2026-10-12T10:11:00Z';
    render(
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:12:00Z')} marketCapturedAt={null}>
        {null}
      </OpenPositionAssessment>,
    );
    const panel = screen.getByRole('region', { name: 'Рекомендация' });
    expect(within(panel).getByText('Рекомендации для этой оценки нет.', { exact: true })).toBeVisible();
    expect(within(panel).getAllByText('Оценка утратила временную валидность').filter((node) => !node.closest('details'))).toHaveLength(1);
    expect(within(panel).queryByText('Удерживать', { exact: true })).not.toBeInTheDocument();
  });
});
