import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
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
  assessmentQualityRows,
  assessmentStatusRows,
  formatPrice,
  isPast,
  reasonCodeLabel,
} from './positionFormatting';
import type { PositionDetails, PositionEvaluation as Evaluation } from './positionTypes';
import { OpenPositionAmount } from './OpenPositionAmount';
import { openPositionMarketUnits } from './openPositionMarketUnits';

const localDay = new Intl.DateTimeFormat('ru-RU', { year: 'numeric', month: 'numeric', day: 'numeric' });
const shortDay = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short' });
const shortTime = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });

export function OpenPositionTime({ value, calendarDay }: { value: string; calendarDay: number }) {
  const date = new Date(value);
  const full = formatTimestamp(value);
  if (Number.isNaN(date.getTime())) return <time dateTime={value}>{full}</time>;
  const current = new Date(calendarDay);
  const time = shortTime.format(date);
  let label = time;
  if (date.getFullYear() !== current.getFullYear()) label = full;
  else if (localDay.format(date) !== localDay.format(current)) label = `${shortDay.format(date)}, ${time}`;
  return (
    <time dateTime={value} title={full}>
      <span aria-hidden="true">{label}</span><span className="screen-reader-only">{full}</span>
    </time>
  );
}

export function OpenPositionActions({ position, busy, onEvaluate }: {
  position: PositionDetails | null;
  busy: boolean;
  onEvaluate: () => void;
}) {
  const [tooltipDismissed, setTooltipDismissed] = useState(false);
  const action = useRef<HTMLDivElement>(null);
  const tooltip = useRef<HTMLSpanElement>(null);

  useEffect(() => {
    function dismissTooltip(event: KeyboardEvent) {
      if (event.key !== 'Escape' || !tooltip.current?.getClientRects().length) return;
      if (event.target instanceof Node && action.current?.contains(event.target)) {
        event.preventDefault();
        event.stopPropagation();
      }
      setTooltipDismissed(true);
    }

    document.addEventListener('keydown', dismissTooltip, true);
    return () => document.removeEventListener('keydown', dismissTooltip, true);
  }, []);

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
      <div
        className="open-position-assess-action"
        ref={action}
        onPointerEnter={(event) => {
          if (event.pointerType !== 'touch') setTooltipDismissed(false);
        }}
      >
        <button
          type="button"
          className="button button-secondary overview-icon-button open-position-assess"
          aria-label="Оценить позицию"
          aria-disabled={busy || position === null}
          aria-busy={busy}
          onFocus={() => setTooltipDismissed(false)}
          onClick={() => { if (position !== null) onEvaluate(); }}
        >
          <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M2 15l4-6 4 3 4-7 3 2" />
            <path d="M3.5 20v-2.5M7 20v-5M10.5 20v-3" />
            <circle cx="15.5" cy="15" r="4.5" />
            <path d="m18.7 18.2 3.2 3.2" />
          </svg>
        </button>
        {!tooltipDismissed && (
          <span className="overview-tooltip open-position-assess-tooltip" ref={tooltip} role="tooltip">Оценить позицию</span>
        )}
      </div>
    </>
  );
}

export function OpenPositionAssessment({ evaluation, now, calendarDay, marketCapturedAt, children }: {
  evaluation: Evaluation | null;
  now: number;
  calendarDay: number;
  marketCapturedAt: string | null;
  children: ReactNode;
}) {
  const titleId = useId();
  const recommendation = evaluation?.recommendation;
  const reason = recommendation?.action.reasonCodes[0] ?? recommendation?.reasonCodes[0];
  const warnings = evaluation ? [
    ...assessmentStatusRows({ assessment: evaluation.assessment, marketCapturedAt, now }),
    ...assessmentQualityRows(evaluation.assessment),
  ].filter(({ className }) => className === 'data-state-warning') : [];

  return (
    <section className="panel open-position-recommendation" aria-labelledby={titleId}>
      <header className="open-position-recommendation-header">
        <h3 id={titleId} className="section-title">Рекомендация</h3>
        {evaluation && (
          <span>Последняя оценка <OpenPositionTime value={evaluation.assessment.evaluatedAt} calendarDay={calendarDay} /></span>
        )}
      </header>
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
                {recommendation.status !== 'active' && <p className="data-state-warning">{RECOMMENDATION_STATUS_LABELS[recommendation.status]}</p>}
                {recommendation.status !== 'expired' && isPast(recommendation.validUntil, now) && (
                  <p className="data-state-warning">Рекомендация утратила временную валидность</p>
                )}
              </>
            ) : <p>Рекомендации для этой оценки нет.</p>}
            {warnings.length > 0 && (
              <ul className="data-state open-position-warnings" aria-label="Предупреждения оценки">
                {warnings.map(({ className, label }) => <li key={label} className={className}>{label}</li>)}
              </ul>
            )}
          </div>
          <details className="overview-disclosure open-position-disclosure">
            <summary>Обоснование оценки</summary>
            <PositionEvaluation assessment={evaluation.assessment} marketCapturedAt={marketCapturedAt} now={now} />
            <PositionRecommendation recommendation={evaluation.recommendation} now={now} />
          </details>
        </>
      )}
    </section>
  );
}

export function OpenPositionSummary({ position, exchange }: { position: PositionDetails; exchange: string | null }) {
  const priceTitle = useId();
  const levelTitle = useId();
  const parametersTitle = useId();
  const { price, size } = openPositionMarketUnits(position, exchange);
  return (
    <div className="open-position-summary">
      <section aria-labelledby={priceTitle}>
        <h3 id={priceTitle} className="section-title">Цена</h3>
        <dl className="overview-preview-metrics open-position-summary-prices">
          <div><dt>Средняя цена входа</dt><dd><OpenPositionAmount value={formatPrice(position.averageEntryPrice)} unit={price} /></dd></div>
          <div>
            <dt>Mark</dt>
            <dd><OpenPositionAmount value={formatPrice(position.markPrice)} unit={price} /></dd>
            <dd className="open-position-unit">Из снимка позиции</dd>
          </div>
        </dl>
      </section>
      <section aria-labelledby={levelTitle}>
        <h3 id={levelTitle} className="section-title">Уровни позиции</h3>
        <dl className="overview-preview-metrics open-position-summary-levels">
          <div><dt>Stop Loss</dt><dd><OpenPositionAmount value={formatPrice(position.stopLoss)} unit={price} /></dd></div>
          <div><dt>Take Profit</dt><dd><OpenPositionAmount value={formatPrice(position.takeProfit)} unit={price} /></dd></div>
          <div><dt>Ликвидация</dt><dd><OpenPositionAmount value={formatPrice(position.liquidationPrice)} unit={price} /></dd></div>
        </dl>
      </section>
      <section aria-labelledby={parametersTitle}>
        <h3 id={parametersTitle} className="section-title">Параметры позиции</h3>
        <dl className="overview-preview-metrics open-position-summary-parameters">
          <div><dt>Стоимость позиции</dt><dd><OpenPositionAmount value={formatAssetAmount(position.positionValue, '').trimEnd()} unit={position.settlementAsset} /></dd></div>
          <div><dt>Размер</dt><dd><OpenPositionAmount value={formatNumber(position.size)} unit={size} /></dd></div>
          <div><dt>Плечо</dt><dd>{formatLeverage(position.leverage)}</dd></div>
          <div><dt>Безубыток</dt><dd><OpenPositionAmount value={formatPrice(position.breakEvenPrice)} unit={price} /></dd></div>
        </dl>
      </section>
    </div>
  );
}
