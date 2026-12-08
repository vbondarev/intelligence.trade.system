import {
  formatAssetAmount,
  formatLeverage,
  formatNumber,
  formatSignedAssetAmount,
} from '../portfolio/portfolioFormatting';
import {
  ACTION_LABELS,
  ADD_DECISION_LABELS,
  DATA_QUALITY_LABELS,
  LIQUIDATION_STATE_LABELS,
  MARKET_TREND_LABELS,
  PRIORITY_LABELS,
  RISK_DECISION_LABELS,
  formatFundingRate,
  formatPrice,
  formatSignedPercent,
} from './positionFormatting';
import type {
  PositionChangeCause,
  PositionChangeKind,
  PositionMonitoringChangeKind,
  PositionMonitoringValue,
  PositionTimelineItem,
  PositionTimelineItemType,
  PositionTimelinePositionChange,
  PositionTimelinePositionSnapshot,
} from './positionTypes';

export const TIMELINE_TYPE_LABELS: Record<PositionTimelineItemType, string> = {
  positionChange: 'Изменение позиции',
  evaluation: 'Оценка позиции',
  recommendation: 'Рекомендация',
  monitoring: 'Событие сопровождения',
};

/** Подписи фильтра истории во множественном числе. */
export const TIMELINE_FILTER_LABELS: Record<PositionTimelineItemType, string> = {
  positionChange: 'Изменения позиции',
  evaluation: 'Оценки',
  recommendation: 'Рекомендации',
  monitoring: 'События сопровождения',
};

export const MONITORING_FIELD_LABELS: Record<PositionMonitoringChangeKind, string> = {
  recommendedAction: 'Рекомендованное действие',
  addDecision: 'Решение о наращивании',
  recommendationPriority: 'Приоритет рекомендации',
  trend: 'Тренд H4',
  support: 'Поддержка',
  resistance: 'Сопротивление',
  portfolioRisk: 'Портфельный риск',
  liquidation: 'Ликвидация',
  openInterest: 'Открытый интерес (OI)',
  funding: 'Ставка финансирования',
};

const LEVEL_PROXIMITY_LABELS = { outside: 'Вне зоны близости', near: 'В зоне близости' };
const MONITORING_VALUE_LABELS: Record<PositionMonitoringChangeKind, Readonly<Record<string, string>>> = {
  recommendedAction: ACTION_LABELS,
  addDecision: ADD_DECISION_LABELS,
  recommendationPriority: PRIORITY_LABELS,
  trend: MARKET_TREND_LABELS,
  support: LEVEL_PROXIMITY_LABELS,
  resistance: LEVEL_PROXIMITY_LABELS,
  portfolioRisk: RISK_DECISION_LABELS,
  liquidation: LIQUIDATION_STATE_LABELS,
  openInterest: { neutral: 'Нейтральное изменение', rising: 'Рост', falling: 'Снижение' },
  funding: { neutral: 'Нейтральная зона', positiveExtreme: 'Высокая положительная ставка', negativeExtreme: 'Высокая отрицательная ставка' },
};

export function formatMonitoringValue(kind: PositionMonitoringChangeKind, observation: PositionMonitoringValue): string {
  const state = MONITORING_VALUE_LABELS[kind][observation.state] ?? observation.state;
  if (observation.value == null) return state;
  if (kind === 'funding') {
    return `${state} · ${formatFundingRate(observation.value)} за ${observation.periodMinutes} мин`;
  }

  return `${state} · ${formatSignedPercent(observation.value)} за 1 ч`;
}

const DAY_FORMAT = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });
const TIME_FORMAT = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });
const FIELD_NAMES = new Intl.ListFormat('ru-RU');

interface TimelineDay {
  key: string;
  dateTime: string | null;
  label: string;
  items: PositionTimelineItem[];
}

export function formatTimelineTime(value: string): string {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : TIME_FORMAT.format(date);
}

/** Границы дней определяются в локальном времени браузера без перестановки событий. */
export function groupTimelineByDay(items: readonly PositionTimelineItem[]): TimelineDay[] {
  const groups: TimelineDay[] = [];
  const occurrences = new Map<string, number>();
  for (const item of items) {
    const date = new Date(item.occurredAt);
    const valid = !Number.isNaN(date.getTime());
    const dateTime = valid
      ? [date.getFullYear(), date.getMonth() + 1, date.getDate()]
          .map((part, index) => String(part).padStart(index === 0 ? 4 : 2, '0'))
          .join('-')
      : null;
    const previous = groups.at(-1);
    if (previous && previous.dateTime === dateTime) {
      previous.items.push(item);
      continue;
    }

    const day = dateTime ?? 'unknown';
    const occurrence = occurrences.get(day) ?? 0;
    occurrences.set(day, occurrence + 1);
    groups.push({
      key: `${day}-${occurrence}`,
      dateTime,
      label: valid ? DAY_FORMAT.format(date) : 'Дата недоступна',
      items: [item],
    });
  }
  return groups;
}

/** Подписи наблюдаемых изменений: ни одна из них не утверждает факт исполнения ордера. */
export const CHANGE_KIND_LABELS: Record<PositionChangeKind, string> = {
  new: 'Позиция обнаружена',
  updated: 'Позиция обновлена',
  increased: 'Размер позиции увеличился',
  reduced: 'Размер позиции уменьшился',
  closed: 'Позиция закрыта',
  markedUnknown: 'Состояние позиции не подтверждено',
  markedStale: 'Данные позиции устарели',
  recovered: 'Отслеживание позиции восстановлено',
};

export const CHANGE_CAUSE_LABELS: Record<PositionChangeCause, string> = {
  initialObservation: 'Первое наблюдение позиции',
  exchangeObservation: 'Наблюдение данных биржи',
  missingFromCompleteObservation: 'Позиция отсутствует в полном наблюдении биржи',
  positionsObservationFailed: 'Не удалось получить позиции с биржи',
  partialObservation: 'Неполное наблюдение биржи',
  freshnessExpired: 'Истёк срок свежести данных',
  observationRestored: 'Наблюдение восстановлено',
};

export interface TimelineValueRow {
  label: string;
  value: string;
  /** Знак значения для цветового выделения; `null` — без выделения. */
  sign?: 'positive' | 'negative' | null;
}

const SNAPSHOT_FIELDS = [
  ['size', 'Размер', formatNumber],
  ['averageEntryPrice', 'Средняя цена входа', formatPrice],
  ['markPrice', 'Mark (сохранённая)', formatPrice],
  ['positionValue', 'Стоимость', formatAssetAmount],
  ['unrealizedPnl', 'Нереализованный PnL', formatSignedAssetAmount],
  ['leverage', 'Плечо', formatLeverage],
  ['breakEvenPrice', 'Безубыток', formatPrice],
  ['liquidationPrice', 'Цена ликвидации', formatPrice],
  ['takeProfit', 'Take Profit', formatPrice],
  ['stopLoss', 'Stop Loss', formatPrice],
  ['trailingStop', 'Trailing Stop', formatPrice],
] as const satisfies readonly (readonly [
  keyof PositionTimelinePositionSnapshot, string, (value: number | null, asset: string) => string,
])[];

/**
 * Идентичность события внутри одной позиции: используется как React key и для исключения
 * повторно полученных записей при продолжении.
 */
export function timelineItemKey(item: PositionTimelineItem): string {
  switch (item.type) {
    case 'positionChange':
      return `positionChange:${item.positionChange.sequence}`;
    case 'evaluation':
      return `evaluation:${item.evaluation.id}`;
    case 'recommendation':
      return `recommendation:${item.recommendation.id}`;
    case 'monitoring':
      return `monitoring:${item.monitoring.assessmentId}`;
  }
}

/** Краткий результат события для свёрнутой карточки. */
export function timelineItemSummary(item: PositionTimelineItem, presentation?: 'open-preview'): string {
  switch (item.type) {
    case 'positionChange':
      return positionChangeSummary(item.positionChange, presentation);
    case 'evaluation':
      return `Данные: ${DATA_QUALITY_LABELS[item.evaluation.dataQuality.overall].toLowerCase()}. ${
        RISK_DECISION_LABELS[item.evaluation.portfolioRiskDecision]
      }.`;
    case 'recommendation':
      return ACTION_LABELS[item.recommendation.action];
    case 'monitoring':
      return FIELD_NAMES.format(item.monitoring.changes.map((change) => MONITORING_FIELD_LABELS[change.kind]));
  }
}

// Изменение размера показывается только при сохранённом прежнем состоянии: без него
// исходный размер не восстанавливается.
function positionChangeSummary(change: PositionTimelinePositionChange, presentation?: 'open-preview'): string {
  const label = CHANGE_KIND_LABELS[change.kind];
  if ((change.kind === 'increased' || change.kind === 'reduced') && change.before !== null) {
    const size = `${label}: ${formatNumber(change.before.size)} → ${formatNumber(change.after.size)}`;
    if (presentation !== 'open-preview') return size;
    const levels = changedSnapshotFields(change.before, change.after)
      .filter(([field]) => field === 'stopLoss' || field === 'takeProfit')
      .map(([, name]) => name);
    return levels.length > 0 ? `${size}. Изменены уровни: ${FIELD_NAMES.format(levels)}` : size;
  }
  if (presentation === 'open-preview' && change.kind === 'updated' && change.before !== null) {
    const fields = changedSnapshotFields(change.before, change.after).map(([, name]) => name);
    if (fields.length > 0) {
      const names = FIELD_NAMES.format(fields);
      return `${label}: ${names}`;
    }
  }

  return label;
}

/**
 * Значения сохранённого снимка позиции в фиксированном порядке. Стоимость и PnL подписаны
 * активом расчёта позиции и не являются USD или реализованным результатом сделки.
 */
export function snapshotRows(snapshot: PositionTimelinePositionSnapshot, settlementAsset: string): TimelineValueRow[] {
  return SNAPSHOT_FIELDS.map(([field, label, format]) => ({
    label,
    value: format(snapshot[field], settlementAsset),
    sign: field === 'unrealizedPnl' ? signOf(snapshot.unrealizedPnl) : undefined,
  }));
}

export function snapshotChanges(
  before: PositionTimelinePositionSnapshot,
  after: PositionTimelinePositionSnapshot,
  settlementAsset: string,
) {
  return changedSnapshotFields(before, after)
    .map(([field, label, format]) => ({
      label,
      before: format(before[field], settlementAsset),
      after: format(after[field], settlementAsset),
    }));
}

function changedSnapshotFields(before: PositionTimelinePositionSnapshot, after: PositionTimelinePositionSnapshot) {
  return SNAPSHOT_FIELDS.filter(([field]) => before[field] !== after[field]);
}

function signOf(value: number | null): 'positive' | 'negative' | null {
  if (value === null || value === 0) {
    return null;
  }

  return value > 0 ? 'positive' : 'negative';
}
