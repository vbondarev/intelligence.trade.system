import type { PriceLevel, PriceLevelKind } from './positionChartAdapter';
import type { PositionDetails, PositionMarket } from './positionTypes';

const integerFormat = new Intl.NumberFormat('ru-RU');
const decimalSeparator = integerFormat.formatToParts(0.1).find((part) => part.type === 'decimal')!.value;

export interface ChartLegendLevel {
  kind: PriceLevelKind;
  title: string;
  price: string;
  line: Pick<PriceLevel, 'color' | 'dashed'> | null;
  note?: string;
  calculatedEntry?: string;
}

function numberToDecimal(price: number): string {
  const [mantissa = '0', exponent] = price.toString().split('e');
  if (exponent === undefined) return mantissa;
  const [integer = '0', fraction = ''] = mantissa.split('.');
  const digits = integer + fraction;
  const point = integer.length + Number(exponent);
  if (point <= 0) return '0.' + '0'.repeat(-point) + digits;
  if (point >= digits.length) return digits.padEnd(point, '0');
  return digits.slice(0, point) + '.' + digits.slice(point);
}

function formatLegendPrice(decimal: string, scale = 0, round = false): string {
  let [integer = '0', fraction = ''] = decimal.split('.');
  fraction = fraction.replace(/0+$/, '');
  if (round && fraction.length > scale) {
    // Цифры округлённой подписи не участвуют в расчёте координат графика.
    const scaled = BigInt(integer + fraction.slice(0, scale)) + (fraction.charAt(scale) >= '5' ? 1n : 0n);
    if (scaled > 0n) {
      const digits = scaled.toString().padStart(scale + 1, '0');
      integer = digits.slice(0, digits.length - scale);
      fraction = digits.slice(digits.length - scale);
    }
  }
  fraction = fraction.padEnd(scale, '0');
  const whole = integerFormat.format(BigInt(integer));
  return fraction.length > 0 ? `${whole}${decimalSeparator}${fraction}` : whole;
}

export function toChartLegend(
  levels: readonly PriceLevel[],
  position: PositionDetails | null = null,
  market: PositionMarket | null = null,
): ChartLegendLevel[] {
  const scale = market?.instrumentPriceDecimals;
  const prices = position?.legendPrices;
  const result = levels.map(({ kind, title, price, color, dashed }): ChartLegendLevel => {
    const original = numberToDecimal(price);
    const line = { color, dashed };
    if (kind === 'support' || kind === 'resistance') {
      return {
        kind, title, line, price: formatLegendPrice(original, scale, scale !== undefined), note: 'Расчёт приложения',
      };
    }

    const precise = kind === 'lastPrice' ? market?.lastPriceText : prices?.[kind];
    const display = formatLegendPrice(precise ?? original, scale);
    if (kind !== 'entry') return { kind, title, line, price: display };
    if (prices?.entrySource === 'usdcSessionAverageUnavailable') {
      return { kind, title, line, price: display, note: 'Цена Bybit для сверки недоступна' };
    }
    const calculatedEntry = formatLegendPrice(original, scale);
    if (prices?.entrySource === 'usdcSessionAverage' && calculatedEntry !== display) {
      return { kind, title, line, price: display, calculatedEntry };
    }
    return { kind, title, line, price: display };
  });
  if (prices?.entrySource === 'usdcSessionAverage' && prices.entry !== undefined
    && !result.some(({ kind }) => kind === 'entry')) {
    result.unshift({
      kind: 'entry', title: 'Цена входа', price: formatLegendPrice(prices.entry, scale), line: null,
      note: 'Расчётная линия входа недоступна',
    });
  }
  return result;
}
