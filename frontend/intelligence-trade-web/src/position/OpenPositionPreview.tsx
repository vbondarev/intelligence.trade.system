import { Tooltip } from '@mantine/core';
import { useId, type ReactNode } from 'react';
import {
  formatAssetAmount,
  formatLeverage,
  formatNumber,
  formatSignedAssetAmount,
  formatTimestamp,
  pnlClassName,
} from '../portfolio/portfolioFormatting';
import { PositionEvaluation } from './PositionEvaluation';
import { PositionRecommendation } from './PositionRecommendation';
import {
  ACTION_LABELS,
  RECOMMENDATION_STATUS_LABELS,
  formatPrice,
  isPast,
  reasonCodeLabel,
} from './positionFormatting';
import type { PositionDetails, PositionEvaluation as Evaluation } from './positionTypes';

export function OpenPositionActions({ position, busy, onEvaluate }: {
  position: PositionDetails | null;
  busy: boolean;
  onEvaluate: () => void;
}) {
  return (
    <>
      {position && (
        <dl className="open-position-pnl">
          <dt>Нереализованный PnL</dt>
          <dd className={pnlClassName(position.unrealizedPnl)}>
            {formatSignedAssetAmount(position.unrealizedPnl, position.settlementAsset)}
          </dd>
        </dl>
      )}
      <Tooltip label="Оценить позицию" events={{ hover: true, focus: true, touch: false }}>
        <button
          type="button"
          className="button button-secondary overview-icon-button open-position-assess"
          aria-label="Оценить позицию"
          aria-disabled={busy || position === null}
          onClick={() => { if (position !== null) onEvaluate(); }}
        >
          <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M2 15l4-6 4 3 4-7 3 2" />
            <circle cx="15.5" cy="15" r="4.5" />
            <path d="m18.7 18.2 3.2 3.2" />
          </svg>
        </button>
      </Tooltip>
    </>
  );
}

export function OpenPositionAssessment({ evaluation, now, marketCapturedAt, children }: {
  evaluation: Evaluation | null;
  now: number;
  marketCapturedAt: string | null;
  children: ReactNode;
}) {
  const titleId = useId();
  const recommendation = evaluation?.recommendation;
  const reason = recommendation?.action.reasonCodes[0] ?? recommendation?.reasonCodes[0];

  return (
    <section className="panel open-position-recommendation" aria-labelledby={titleId}>
      <h3 id={titleId} className="section-title">Рекомендация</h3>
      {children}
      {evaluation && (
        <>
          <div className="open-position-evaluation-summary">
            {recommendation ? (
              <>
                <p className={`recommendation-action recommendation-action-${recommendation.action.value}`}>
                  {ACTION_LABELS[recommendation.action.value]}
                </p>
                {reason && <p>{reasonCodeLabel(reason)}</p>}
                <p className="muted">
                  Рекомендация сформирована <time dateTime={recommendation.createdAt}>{formatTimestamp(recommendation.createdAt)}</time>
                </p>
                {recommendation.status !== 'active' && <p className="muted">{RECOMMENDATION_STATUS_LABELS[recommendation.status]}</p>}
                {recommendation.status !== 'expired' && isPast(recommendation.validUntil, now) && (
                  <p className="data-state-warning">Рекомендация утратила временную валидность</p>
                )}
              </>
            ) : <p>Рекомендации для этой оценки нет.</p>}
            <p className="muted">
              Последняя оценка <time dateTime={evaluation.assessment.evaluatedAt}>{formatTimestamp(evaluation.assessment.evaluatedAt)}</time>
            </p>
            {isPast(evaluation.assessment.validUntil, now) && (
              <p className="data-state-warning">Оценка утратила временную валидность</p>
            )}
          </div>
          <details className="overview-disclosure">
            <summary>Обоснование оценки</summary>
            <PositionEvaluation assessment={evaluation.assessment} marketCapturedAt={marketCapturedAt} now={now} />
            <PositionRecommendation recommendation={evaluation.recommendation} now={now} />
          </details>
        </>
      )}
    </section>
  );
}

export function OpenPositionSummary({ position }: { position: PositionDetails }) {
  const priceTitle = useId();
  const levelTitle = useId();
  return (
    <div className="open-position-summary">
      <section aria-labelledby={priceTitle}>
        <h3 id={priceTitle} className="section-title">Цена и объём</h3>
        <dl className="overview-preview-metrics">
          <div><dt>Средняя цена входа</dt><dd>{formatPrice(position.averageEntryPrice)}</dd></div>
          <div><dt>Mark (сохранённая)</dt><dd>{formatPrice(position.markPrice)}</dd></div>
          <div><dt>Стоимость позиции</dt><dd>{formatAssetAmount(position.positionValue, position.settlementAsset)}</dd></div>
        </dl>
      </section>
      <section aria-labelledby={levelTitle}>
        <h3 id={levelTitle} className="section-title">Уровни позиции</h3>
        <dl className="overview-preview-metrics">
          <div><dt>Stop Loss</dt><dd>{formatPrice(position.stopLoss)}</dd></div>
          <div><dt>Take Profit</dt><dd>{formatPrice(position.takeProfit)}</dd></div>
          <div><dt>Цена ликвидации</dt><dd>{formatPrice(position.liquidationPrice)}</dd></div>
        </dl>
      </section>
      <details className="overview-disclosure">
        <summary>Размер, плечо и безубыток</summary>
        <dl className="overview-preview-metrics">
          <div><dt>Размер</dt><dd>{formatNumber(position.size)}</dd></div>
          <div><dt>Плечо</dt><dd>{formatLeverage(position.leverage)}</dd></div>
          <div><dt>Безубыток</dt><dd>{formatPrice(position.breakEvenPrice)}</dd></div>
        </dl>
      </details>
    </div>
  );
}
