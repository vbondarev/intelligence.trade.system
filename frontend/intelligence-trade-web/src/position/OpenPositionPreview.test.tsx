import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { evaluationFixture, positionFixture } from '../test/positionFixtures';
import { OpenPositionAssessment, OpenPositionSummary, OpenPositionTime } from './OpenPositionPreview';
import { useLocalCalendarDay } from './useLocalCalendarDay';
import { useValidityClock } from './useValidityClock';

const OCTOBER_12 = Date.parse('2026-10-12T10:00:00Z');

describe('сводка оценки открытой позиции', () => {
  it('различает время последней оценки и действующей рекомендации от прежней оценки', async () => {
    const evaluation = evaluationFixture();
    evaluation.assessment.evaluatedAt = '2026-10-12T10:10:00Z';
    evaluation.recommendation!.createdAt = '2026-10-12T10:01:00Z';
    evaluation.recommendation!.assessmentId = 'previous-assessment';
    render(
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:11:00Z')} calendarDay={OCTOBER_12} marketCapturedAt={null}>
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
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:12:00Z')} calendarDay={OCTOBER_12} marketCapturedAt={null}>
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
      <OpenPositionAssessment evaluation={evaluation} now={Date.parse('2026-10-12T10:12:00Z')} calendarDay={OCTOBER_12} marketCapturedAt="2026-10-12T10:10:00Z">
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
    symbol: 'BTCUSD', marketCategory: 'inverse', settlementAsset: 'BTC', averageEntryPrice: 123, positionValue: 0.5, markPrice: null,
  })} />);
  const prices = within(screen.getByRole('region', { name: /^Цена$/ }));
  expect(prices.getByText('Средняя цена входа').nextElementSibling).toHaveTextContent('123 USD');
  expect(prices.getByText('Mark').nextElementSibling).toHaveTextContent(/^—$/);
  expect(prices.queryByText('Стоимость позиции')).not.toBeInTheDocument();
  const parameters = within(screen.getByRole('region', { name: 'Параметры позиции' }));
  expect(parameters.getByText('Стоимость позиции').nextElementSibling).toHaveTextContent('0,5 BTC');
  expect(parameters.getByText('Размер').nextElementSibling).toHaveTextContent('контр.');
  expect(within(screen.getByRole('region', { name: 'Уровни позиции' })).getAllByText('USD')).toHaveLength(3);
});

it('отображает Mark со своим источником, единицы уровней и все параметры без раскрытия', () => {
  render(<OpenPositionSummary exchange="Bybit" position={positionFixture({
    symbol: 'XRPUSDT', averageEntryPrice: 0.6, markPrice: 0.62, stopLoss: 0.5, takeProfit: 0.7, liquidationPrice: null, breakEvenPrice: 0.651,
  })} />);
  const prices = within(screen.getByRole('region', { name: /^Цена$/ }));
  expect(prices.getByText('Средняя цена входа').nextElementSibling).toHaveTextContent('0,6 USDT');
  expect(prices.getByText('Mark').nextElementSibling).toHaveTextContent('0,62 USDT');
  expect(prices.getByText('Из снимка позиции', { exact: true })).toBeVisible();
  const levels = within(screen.getByRole('region', { name: 'Уровни позиции' }));
  expect(levels.getByRole('heading')).toHaveTextContent(/^Уровни позиции$/);
  expect(levels.getByText('Stop Loss').nextElementSibling).toHaveTextContent('0,5 USDT');
  expect(levels.getByText('Take Profit').nextElementSibling).toHaveTextContent('0,7 USDT');
  expect(levels.getByText('Ликвидация').nextElementSibling).toHaveTextContent(/^—$/);
  const parameters = within(screen.getByRole('region', { name: 'Параметры позиции' }));
  for (const term of ['Стоимость позиции', 'Размер', 'Плечо', 'Безубыток']) {
    expect(parameters.getByText(term).nextElementSibling).toBeVisible();
  }
  expect(parameters.getByText('Размер').nextElementSibling).toHaveTextContent('XRP');
  expect(parameters.getByText('Безубыток').nextElementSibling).toHaveTextContent('0,651 USDT');
});

it('оставляет полную отметку времени доступной при компактном отображении', () => {
  const value = '2026-10-12T10:00:00Z';
  const { container } = render(<OpenPositionTime value={value} calendarDay={OCTOBER_12} />);
  const time = container.querySelector('time');
  expect(time).toHaveAttribute('datetime', value);
  expect(time).toHaveAttribute('title', expect.stringContaining('2026'));
  expect(time?.querySelector('[aria-hidden="true"]')).toHaveTextContent(/^\d\d:\d\d$/);
});

describe('календарные метки открытой карточки', () => {
  const midnight = new Date(2026, 9, 12).getTime();
  const beforeMidnight = midnight - 30_000;
  const observedAt = new Date(beforeMidnight).toISOString();

  afterEach(() => {
    vi.useRealTimers();
  });

  it.each([false, true])('обновляет метки после полуночи (пауза данных: %s)', async (paused) => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    vi.setSystemTime(beforeMidnight);
    const evaluation = paused ? evaluationFixture() : null;
    if (evaluation) {
      evaluation.assessment.evaluatedAt = observedAt;
      evaluation.assessment.validUntil = new Date(midnight).toISOString();
      evaluation.recommendation!.validUntil = evaluation.assessment.validUntil;
    }

    function Card({ active }: { active: boolean }) {
      const calendarDay = useLocalCalendarDay(active);
      const now = useValidityClock(
        [evaluation?.assessment.validUntil, evaluation?.recommendation?.validUntil],
        paused ? beforeMidnight : null,
      );
      if (!active) return null;
      return (
        <>
          <OpenPositionTime value={observedAt} calendarDay={calendarDay} />
          <OpenPositionAssessment evaluation={evaluation} now={now} calendarDay={calendarDay} marketCapturedAt={null}>
            {null}
          </OpenPositionAssessment>
        </>
      );
    }

    const { container, rerender, unmount } = render(<Card active />);
    const labels = () => Array.from(
      container.querySelectorAll('time[title] > [aria-hidden="true"]'),
      (label) => label.textContent,
    );
    expect(labels()).toEqual(paused ? ['23:59', '23:59'] : ['23:59']);
    expect(vi.getTimerCount()).toBe(1);

    await act(() => vi.advanceTimersByTimeAsync(29_999));
    expect(labels()).toEqual(paused ? ['23:59', '23:59'] : ['23:59']);
    await act(() => vi.advanceTimersByTimeAsync(2));
    expect(labels()).toEqual(paused ? ['11 окт., 23:59', '11 окт., 23:59'] : ['11 окт., 23:59']);
    expect(screen.queryByText('Оценка утратила временную валидность')).not.toBeInTheDocument();
    expect(screen.queryByText('Рекомендация утратила временную валидность')).not.toBeInTheDocument();
    expect(vi.getTimerCount()).toBe(1);

    rerender(<Card active={false} />);
    expect(vi.getTimerCount()).toBe(0);
    rerender(<Card active />);
    expect(vi.getTimerCount()).toBe(1);
    unmount();
    expect(vi.getTimerCount()).toBe(0);
  });
});
