import type { MarketTimeframe } from './positionTypes';

export function isPositive(value: number | null): value is number {
  return value !== null && Number.isFinite(value) && value > 0;
}

export type PriceRow = { id: string; label: string; price: number | null; style: string };

export function priceRows(timeframe: MarketTimeframe, price: number): PriceRow[] {
  return [
    { id: 'resistance2', label: 'Сопротивление 2', price: timeframe.resistance2, style: 'second resistance' },
    { id: 'resistance1', label: 'Сопротивление 1', price: timeframe.resistance1, style: 'first resistance' },
    { id: 'last', label: 'Последняя цена', price, style: 'last' },
    { id: 'support1', label: 'Поддержка 1', price: timeframe.support1, style: 'first support' },
    { id: 'support2', label: 'Поддержка 2', price: timeframe.support2, style: 'second support' },
  ];
}

export function levelScale(timeframes: readonly MarketTimeframe[], last: number): number {
  if (!isPositive(last)) return 16;
  const span = Math.max(0, ...timeframes.map((timeframe) => {
    const offsets = priceRows(timeframe, last).flatMap(({ price }) => isPositive(price) ? [(price / last - 1) * 100] : []);
    return Math.max(...offsets) - Math.min(...offsets);
  }));
  return Math.min(16, 336 / span);
}

export function placeLevelLabels(offsets: readonly number[], heights: readonly number[], anchor: number) {
  const labels = offsets.map((offset, index) => ({ offset, center: offset, height: heights[index] ?? 28 }));
  const gap = 3;
  for (let index = anchor - 1; index >= 0; index -= 1) {
    const current = labels[index];
    const next = labels[index + 1];
    if (current && next) current.center = Math.min(current.offset, next.center - (current.height + next.height) / 2 - gap);
  }
  for (let index = anchor + 1; index < labels.length; index += 1) {
    const current = labels[index];
    const previous = labels[index - 1];
    if (current && previous) current.center = Math.max(current.offset, previous.center + (current.height + previous.height) / 2 + gap);
  }
  const top = Math.min(0, ...labels.map(({ center, height }) => center - height / 2));
  const bottom = Math.max(0, ...labels.map(({ center, height }) => center + height / 2));
  return { labels: labels.map(({ offset, center }) => ({ mark: offset - top, label: center - top })), height: bottom - top };
}
