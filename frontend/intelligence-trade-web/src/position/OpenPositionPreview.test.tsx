import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { evaluationFixture, positionFixture } from '../test/positionFixtures';
import { OpenPositionAssessment, OpenPositionSummary, OpenPositionTime } from './OpenPositionPreview';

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
    expect(within(panel).getByText('Обоснование оценки').parentElement).not.toHaveAttribute('open');
    await userEvent.click(within(panel).getByText('Обоснование оценки'));
    expect(within(panel).getByText('Обоснование оценки').parentElement).toHaveAttribute('open');
    expect(within(panel).getByText('Сформирована').nextElementSibling?.querySelector('time')).toHaveAttribute('datetime', evaluation.recommendation!.createdAt);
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

  it('показывает предупреждения о данных и действующей по сроку оценке при закрытом обосновании', () => {
    const evaluation = evaluationFixture();
    const assessment = evaluation.assessment;
    assessment.validUntil = '2026-10-12T11:00:00Z';
    assessment.inputIdentity.marketCapturedAt = '2026-10-12T10:00:00Z';
    assessment.isLegacy = true;
    assessment.dataQuality = { ...assessment.dataQuality, overall: 'stale', market: 'partial', portfolio: 'uncertain', safetyState: 'blocked' };
    assessment.portfolioRiskDecision = 'blocked';
    evaluation.recommendation!.validUntil = '2026-10-12T10:01:00Z';
    render(
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:12:00Z')} marketCapturedAt="2026-10-12T10:10:00Z">
        {null}
      </OpenPositionAssessment>,
    );
    const warnings = within(screen.getByRole('list', { name: 'Предупреждения оценки' }));
    expect(warnings.getByText(/Рыночный контекст новее/)).toBeVisible();
    expect(warnings.getByText(/устаревшем формате/)).toBeVisible();
    for (const label of [/^Итог:/, /^Рынок:/, /^Портфель:/, /^Безопасность:/, /увеличение риска/i]) {
      expect(warnings.getByText(label)).toBeVisible();
    }
    expect(warnings.queryByText(/утратила временную валидность/)).not.toBeInTheDocument();
    expect(screen.getAllByText('Рекомендация утратила временную валидность').find((node) => !node.closest('details'))).toBeVisible();
  });
});

it('различает валюту котировки цены и актив расчёта инверсной позиции', () => {
  render(<OpenPositionSummary exchange="Bybit" position={positionFixture({
    marketCategory: 'inverse', settlementAsset: 'BTC', averageEntryPrice: 123, positionValue: 0.5, markPrice: null,
  })} />);
  expect(screen.getByText('123 USD')).toBeVisible();
  expect(screen.getByText('0,5 BTC')).toBeVisible();
  expect(screen.getByText('Mark · сохранённая').nextElementSibling).toHaveTextContent('—');
  expect(within(screen.getByRole('region', { name: 'Уровни позиции' })).getByText('USD')).toBeVisible();
});

it('оставляет полную отметку времени доступной при компактном отображении', () => {
  const value = '2026-10-12T10:00:00Z';
  const { container } = render(<OpenPositionTime value={value} now={Date.parse('2026-10-12T10:05:00Z')} />);
  const time = container.querySelector('time');
  expect(time).toHaveAttribute('datetime', value);
  expect(time).toHaveAttribute('title', expect.stringContaining('2026'));
  expect(time?.querySelector('[aria-hidden="true"]')).toHaveTextContent(/^\d\d:\d\d$/);
});
