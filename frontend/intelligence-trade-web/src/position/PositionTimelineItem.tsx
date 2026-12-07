import { useId } from 'react';
import { MISSING_VALUE, TRACKING_STATE_LABELS, formatTimestamp } from '../portfolio/portfolioFormatting';
import { ReasonList } from './PositionEvaluation';
import {
  ACTION_LABELS,
  ADD_DECISION_LABELS,
  DATA_QUALITY_LABELS,
  PRIORITY_LABELS,
  RECOMMENDATION_STATUS_LABELS,
  RISK_DECISION_LABELS,
  SAFETY_STATE_LABELS,
  formatFraction,
} from './positionFormatting';
import {
  CHANGE_CAUSE_LABELS,
  CHANGE_KIND_LABELS,
  MONITORING_FIELD_LABELS,
  TIMELINE_TYPE_LABELS,
  formatMonitoringValue,
  formatTimelineTime,
  snapshotChanges,
  snapshotRows,
  timelineItemSummary,
  type TimelineValueRow,
} from './positionTimelineFormatting';
import type {
  AssessmentDataQuality,
  PositionTimelineEvaluation,
  PositionTimelineItem as TimelineItem,
  PositionTimelineMonitoring,
  PositionTimelinePositionChange,
  PositionTimelineRecommendation,
} from './positionTypes';

interface PositionTimelineItemProps {
  item: TimelineItem;
  /** Актив расчёта позиции: им подписываются стоимость и PnL исторических снимков. */
  settlementAsset: string;
  presentation?: {
    expanded: boolean;
    onToggle: () => void;
    assessmentEvaluatedAt?: string;
  };
}

/**
 * Событие истории раскрывается кнопкой в карточке обзора или нативным `details` в прежнем виде.
 */
export function PositionTimelineItem({ item, settlementAsset, presentation }: PositionTimelineItemProps) {
  const typeId = useId();
  const summaryId = useId();
  const detailsId = useId();
  const type = TIMELINE_TYPE_LABELS[item.type];
  const summary = timelineItemSummary(item, presentation ? 'open-preview' : undefined);
  const timestamp = (
    <time
      className="position-timeline-time"
      dateTime={item.occurredAt}
      title={presentation ? formatTimestamp(item.occurredAt) : undefined}
    >
      {presentation ? formatTimelineTime(item.occurredAt) : formatTimestamp(item.occurredAt)}
    </time>
  );
  const details = (
    <>
      {item.type === 'positionChange' && (
        <PositionChangeDetails
          change={item.positionChange}
          settlementAsset={settlementAsset}
          mode={presentation ? 'changes' : 'snapshots'}
        />
      )}
      {item.type === 'evaluation' && <EvaluationDetails evaluation={item.evaluation} preview={Boolean(presentation)} />}
      {item.type === 'monitoring' && <MonitoringDetails monitoring={item.monitoring} />}
      {item.type === 'recommendation' && (
        <RecommendationDetails
          recommendation={item.recommendation}
          assessmentEvaluatedAt={presentation ? presentation.assessmentEvaluatedAt ?? null : undefined}
        />
      )}
    </>
  );
  const className = `position-timeline-item position-timeline-item-${item.type}`;

  return presentation ? (
    <article className={`${className} position-timeline-item-preview`} aria-labelledby={`${typeId} ${summaryId}`}>
      <button
        type="button"
        className="position-timeline-item-trigger"
        aria-controls={detailsId}
        aria-expanded={presentation.expanded}
        onClick={presentation.onToggle}
      >
        {timestamp}
        <span className="position-timeline-item-copy">
          <strong id={summaryId}>{summary}</strong>
          <span id={typeId} className="position-timeline-type">{type}</span>
        </span>
        <span className="position-timeline-item-chevron" aria-hidden="true">›</span>
      </button>
      <div id={detailsId} className="position-timeline-item-panel" hidden={!presentation.expanded}>
        {presentation.expanded && details}
      </div>
    </article>
  ) : (
    <article className={className} aria-labelledby={`${typeId} ${summaryId}`}>
      <header className="position-timeline-item-header">
        <span id={typeId} className="position-timeline-type">{type}</span>
        {timestamp}
      </header>
      <h3 id={summaryId} className="position-timeline-summary">
        {summary}
      </h3>
      <details className="position-timeline-details">
        <summary>Подробности</summary>
        {details}
      </details>
    </article>
  );
}

function ValueRows({ rows, label }: { rows: readonly TimelineValueRow[]; label?: string }) {
  return (
    <dl className="value-rows" aria-label={label}>
      {rows.map((row) => (
        <div key={row.label}>
          <dt>{row.label}</dt>
          <dd className={row.sign ? `value-${row.sign}` : undefined}>{row.value}</dd>
        </div>
      ))}
    </dl>
  );
}

function Reasons({ codes, label }: { codes: readonly string[]; label: string }) {
  return codes.length === 0 ? <p className="muted">Причины не указаны.</p> : <ReasonList codes={codes} label={label} />;
}

function PositionChangeDetails({
  change,
  settlementAsset,
  mode,
}: {
  change: PositionTimelinePositionChange;
  settlementAsset: string;
  mode: 'changes' | 'snapshots';
}) {
  return (
    <div className="position-timeline-body">
      {mode === 'changes' && <ChangedValues change={change} settlementAsset={settlementAsset} />}
      {mode === 'snapshots' && <p className="muted position-timeline-note">
        Изменение зафиксировано по наблюдению позиции и не является подтверждённым ордером или исполнением.
      </p>}
      <ValueRows
        rows={[
          { label: 'Изменение', value: CHANGE_KIND_LABELS[change.kind] },
          { label: 'Причина', value: CHANGE_CAUSE_LABELS[change.cause] },
          { label: 'Состояние после изменения', value: TRACKING_STATE_LABELS[change.trackingStateAfter] },
          { label: 'Номер изменения', value: String(change.sequence) },
        ]}
      />
      {mode === 'changes' && <p className="muted position-timeline-note">
        Изменение зафиксировано по наблюдению позиции и не является подтверждённым ордером или исполнением.
      </p>}
      {mode === 'snapshots' && (
        <div className="position-timeline-snapshots">
          <section className="position-timeline-snapshot">
            <h4 className="evaluation-heading">До</h4>
            {change.before === null ? (
              <p className="muted">Предыдущее состояние не сохранено.</p>
            ) : (
              <ValueRows rows={snapshotRows(change.before, settlementAsset)} label="Состояние до изменения" />
            )}
          </section>
          <section className="position-timeline-snapshot">
            <h4 className="evaluation-heading">После</h4>
            <ValueRows rows={snapshotRows(change.after, settlementAsset)} label="Состояние после изменения" />
          </section>
        </div>
      )}
    </div>
  );
}

function ChangedValues({ change, settlementAsset }: { change: PositionTimelinePositionChange; settlementAsset: string }) {
  if (change.kind === 'new' || change.before === null) {
    return (
      <section className="position-timeline-snapshot">
        <h4 className="evaluation-heading">{change.kind === 'new' ? 'Первое сохранённое состояние' : 'После'}</h4>
        <ValueRows rows={snapshotRows(change.after, settlementAsset)} label="Состояние после изменения" />
        {change.kind !== 'new' && <p className="muted">Предыдущее состояние не сохранено.</p>}
      </section>
    );
  }

  const changes = snapshotChanges(change.before, change.after, settlementAsset);
  if (changes.length === 0) return null;

  return (
    <table className="position-timeline-changes" aria-label="Изменившиеся параметры позиции">
      <thead>
        <tr><th scope="col">Параметр</th><th scope="col">До</th><th scope="col">После</th></tr>
      </thead>
      <tbody>
        {changes.map(({ label, before, after }) => (
          <tr key={label}>
            <th scope="row">{label}</th>
            <td>{before}</td>
            <td>{after}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function MonitoringDetails({ monitoring }: { monitoring: PositionTimelineMonitoring }) {
  return (
    <div className="position-timeline-body">
      <table className="position-timeline-changes" aria-label="Изменения сопровождения">
        <thead>
          <tr><th scope="col">Показатель</th><th scope="col">До</th><th scope="col">После</th></tr>
        </thead>
        <tbody>
          {monitoring.changes.map(({ kind, before, after }) => (
            <tr key={kind}>
              <th scope="row">{MONITORING_FIELD_LABELS[kind]}</th>
              <td>{formatMonitoringValue(kind, before)}</td>
              <td>{formatMonitoringValue(kind, after)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function qualityClass(quality: AssessmentDataQuality): string {
  return quality === 'freshCompleteReliable' ? 'data-state-ok' : 'data-state-warning';
}

// Истёкшая validUntil не помечается как проблема: историческая оценка остаётся фактом
// момента её выполнения.
function EvaluationDetails({ evaluation, preview }: { evaluation: PositionTimelineEvaluation; preview: boolean }) {
  const { dataQuality } = evaluation;
  const overall = <li className={qualityClass(dataQuality.overall)}>Итог: {DATA_QUALITY_LABELS[dataQuality.overall]}</li>;
  const details = <>
    <li className={qualityClass(dataQuality.market)}>Рынок: {DATA_QUALITY_LABELS[dataQuality.market]}</li>
    <li className={qualityClass(dataQuality.portfolio)}>Портфель: {DATA_QUALITY_LABELS[dataQuality.portfolio]}</li>
  </>;
  const decisions = <>
    <li className={dataQuality.safetyState === 'allowed' ? 'data-state-ok' : 'data-state-warning'}>
      Безопасность: {SAFETY_STATE_LABELS[dataQuality.safetyState]}
    </li>
    <li className={evaluation.portfolioRiskDecision === 'allowed' ? 'data-state-ok' : 'data-state-warning'}>
      {RISK_DECISION_LABELS[evaluation.portfolioRiskDecision]}
    </li>
  </>;
  const legacy = evaluation.isLegacy && (
    <ul className="data-state" aria-label="Признаки записи оценки">
      <li className="data-state-warning">Оценка сохранена в устаревшем формате</li>
    </ul>
  );
  const quality = (
    <>
      <h4 className="evaluation-heading">Качество входных данных</h4>
      <ul className="data-state" aria-label="Качество входных данных исторической оценки">
        {overall}
        {preview ? <>{decisions}{details}</> : <>{details}{decisions}</>}
      </ul>
    </>
  );

  return (
    <div className="position-timeline-body">
      {preview && quality}
      <dl className="value-rows">
        <div>
          <dt>Оценка выполнена</dt>
          <dd>
            <time dateTime={evaluation.evaluatedAt}>{formatTimestamp(evaluation.evaluatedAt)}</time>
          </dd>
        </div>
        <div>
          <dt>Действительна до</dt>
          <dd>
            <time dateTime={evaluation.validUntil}>{formatTimestamp(evaluation.validUntil)}</time>
          </dd>
        </div>
        <div>
          <dt>Версия правил</dt>
          <dd translate="no">{evaluation.ruleVersion}</dd>
        </div>
      </dl>
      {legacy}
      {!preview && quality}
      <h4 className="evaluation-heading">Причины и ограничения</h4>
      <Reasons codes={evaluation.reasonCodes} label="Причины исторической оценки" />
    </div>
  );
}

function RecommendationDetails({
  recommendation,
  assessmentEvaluatedAt,
}: {
  recommendation: PositionTimelineRecommendation;
  assessmentEvaluatedAt?: string | null;
}) {
  const preview = assessmentEvaluatedAt !== undefined;
  const reasons = <>
    <h4 className="evaluation-heading">Причины</h4>
    <Reasons codes={recommendation.reasonCodes} label="Причины исторической рекомендации" />
  </>;
  return (
    <div className="position-timeline-body">
      {preview && reasons}
      <dl className="value-rows">
        {preview && (
          <div>
            <dt>Связанная оценка</dt>
            <dd>
              {assessmentEvaluatedAt === null
                ? 'Время связанной оценки недоступно'
                : <time dateTime={assessmentEvaluatedAt}>{formatTimestamp(assessmentEvaluatedAt)}</time>}
            </dd>
          </div>
        )}
        <div>
          <dt>Сформирована</dt>
          <dd>
            <time dateTime={recommendation.createdAt}>{formatTimestamp(recommendation.createdAt)}</time>
          </dd>
        </div>
        <div>
          <dt>Действительна до</dt>
          <dd>
            <time dateTime={recommendation.validUntil}>{formatTimestamp(recommendation.validUntil)}</time>
          </dd>
        </div>
        <div>
          <dt>Действие</dt>
          <dd>{ACTION_LABELS[recommendation.action]}</dd>
        </div>
        <div>
          <dt>Текущий сохранённый статус записи</dt>
          <dd>{RECOMMENDATION_STATUS_LABELS[recommendation.status]}</dd>
        </div>
        <div>
          <dt>Уверенность</dt>
          <dd>{formatFraction(recommendation.confidence)}</dd>
        </div>
        <div>
          <dt>Приоритет</dt>
          <dd>{recommendation.priority === null ? MISSING_VALUE : PRIORITY_LABELS[recommendation.priority]}</dd>
        </div>
        <div>
          <dt>Увеличение позиции</dt>
          <dd>{ADD_DECISION_LABELS[recommendation.addDecision]}</dd>
        </div>
        <div>
          <dt>Оценка-основание</dt>
          <dd className="position-timeline-identifier" translate="no">
            {recommendation.assessmentId}
          </dd>
        </div>
      </dl>
      {recommendation.isLegacy && (
        <ul className="data-state" aria-label="Признаки записи рекомендации">
          <li className="data-state-warning">Рекомендация сохранена в устаревшем формате</li>
        </ul>
      )}
      {!preview && reasons}
    </div>
  );
}
