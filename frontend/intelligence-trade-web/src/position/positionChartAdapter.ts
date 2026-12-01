import type { CandlestickData, UTCTimestamp } from 'lightweight-charts';
import type { ChartInterval, MarketCandle, MarketTimeframe, PositionDetails, PositionMarket } from './positionTypes';

export type ChartCandle = CandlestickData<UTCTimestamp>;

export type PriceLevelKind = 'entry' | 'breakEven' | 'stopLoss' | 'takeProfit' | 'liquidation' | 'support' | 'resistance' | 'lastPrice';

export interface PriceLevel {
  kind: PriceLevelKind;
  title: string;
  price: number;
  color: string;
  dashed: boolean;
}

const LEVEL_STYLES: Record<PriceLevelKind, { title: string; color: string; dashed: boolean }> = {
  entry: { title: 'Entry', color: '#60a5fa', dashed: false },
  breakEven: { title: 'BreakEven', color: '#c084fc', dashed: true },
  stopLoss: { title: 'SL', color: '#f87171', dashed: false },
  takeProfit: { title: 'TP', color: '#4ade80', dashed: false },
  liquidation: { title: 'Liquidation', color: '#fb923c', dashed: false },
  support: { title: 'Support', color: '#22d3ee', dashed: true },
  resistance: { title: 'Resistance', color: '#facc15', dashed: true },
  lastPrice: { title: 'Последняя цена', color: '#c5d8f4', dashed: true },
};

const OPEN_PREVIEW_TITLES: Partial<Record<PriceLevelKind, string>> = {
  entry: 'Цена входа',
  stopLoss: 'Stop Loss',
  takeProfit: 'Take Profit',
  liquidation: 'Ликвидация',
};

const TIMEFRAME_BY_INTERVAL: Record<ChartInterval, 'm15' | 'h1' | 'h4' | 'd1'> = {
  '15m': 'm15',
  '1h': 'h1',
  '4h': 'h4',
  '1d': 'd1',
};

/**
 * Преобразует свечи API в формат библиотеки: время открытия — UTC seconds, порядок строго
 * возрастающий. Свечи с некорректным временем или нечисловыми OHLC отбрасываются; при
 * повторе времени сохраняется последняя полученная свеча, потому что библиотека требует
 * уникальные timestamps.
 */
export function toChartCandles(items: readonly MarketCandle[]): ChartCandle[] {
  const byTime = new Map<number, ChartCandle>();
  for (const item of items) {
    const milliseconds = Date.parse(item.openTimeUtc);
    if (
      Number.isNaN(milliseconds) ||
      !Number.isFinite(item.open) ||
      !Number.isFinite(item.high) ||
      !Number.isFinite(item.low) ||
      !Number.isFinite(item.close)
    ) {
      continue;
    }

    const time = Math.floor(milliseconds / 1000) as UTCTimestamp;
    byTime.set(time, { time, open: item.open, high: item.high, low: item.low, close: item.close });
  }

  return [...byTime.values()].sort((left, right) => left.time - right.time);
}

/**
 * В открытой карточке используются уровни сделки и последняя цена рыночного снимка.
 * На отдельном графике остаются уровни позиции и support/resistance выбранного timeframe.
 */
export function toPriceLevels(
  position: PositionDetails | null,
  market: PositionMarket | null,
  interval: ChartInterval,
  presentation?: 'open-preview',
): PriceLevel[] {
  const timeframe: MarketTimeframe | null = market === null ? null : market[TIMEFRAME_BY_INTERVAL[interval]];
  const values: [PriceLevelKind, number | null | undefined][] = presentation === 'open-preview' ? [
    ['entry', position?.averageEntryPrice],
    ['stopLoss', position?.stopLoss],
    ['takeProfit', position?.takeProfit],
    ['liquidation', position?.liquidationPrice],
    ['lastPrice', market?.price.lastPrice],
  ] : [
    ['entry', position?.averageEntryPrice],
    ['breakEven', position?.breakEvenPrice],
    ['stopLoss', position?.stopLoss],
    ['takeProfit', position?.takeProfit],
    ['liquidation', position?.liquidationPrice],
    ['support', timeframe?.support1],
    ['resistance', timeframe?.resistance1],
  ];

  return values.flatMap(([kind, price]) => {
    if (typeof price !== 'number' || !Number.isFinite(price) || price <= 0) return [];
    const style = LEVEL_STYLES[kind];
    const title = presentation === 'open-preview' ? OPEN_PREVIEW_TITLES[kind] ?? style.title : style.title;
    return [{ kind, price, ...style, title }];
  });
}
