import { describe, expect, it } from 'vitest';
import { candleFixture, marketFixture, positionFixture } from '../test/positionFixtures';
import { toChartCandles, toOpenPositionChartData, toPriceLevels } from './positionChartAdapter';

describe('toChartCandles', () => {
  it('converts OHLC to UTC seconds keeping values unchanged', () => {
    const candle = candleFixture('2026-10-12T08:00:00Z', 61000);

    expect(toChartCandles([candle])).toEqual([
      { time: Date.UTC(2026, 9, 12, 8) / 1000, open: 60900, high: 61200, low: 60700, close: 61000 },
    ]);
  });

  it('interprets offsets as UTC instants', () => {
    const [candle] = toChartCandles([candleFixture('2026-10-12T11:00:00+03:00')]);

    expect(candle?.time).toBe(Date.UTC(2026, 9, 12, 8) / 1000);
  });

  it('sorts ascending and keeps the last candle for a repeated time', () => {
    const result = toChartCandles([
      candleFixture('2026-10-12T08:00:00Z', 100),
      candleFixture('2026-10-12T06:00:00Z', 200),
      candleFixture('2026-10-12T08:00:00Z', 300),
      candleFixture('2026-10-12T07:00:00Z', 400),
    ]);

    expect(result.map((candle) => candle.close)).toEqual([200, 400, 300]);
    expect(result.map((candle) => candle.time)).toEqual(
      [6, 7, 8].map((hour) => Date.UTC(2026, 9, 12, hour) / 1000),
    );
  });

  it('отбрасывает свечи с некорректным временем', () => {
    const valid = candleFixture('2026-10-12T08:00:00Z');

    const result = toChartCandles([
      { ...valid, openTimeUtc: 'not-a-date' },
      valid,
    ]);

    expect(result).toHaveLength(1);
    expect(result[0]?.close).toBe(valid.close);
  });

  describe.each(['open', 'high', 'low', 'close'] as const)('%s', (field) => {
    it.each([Number.NaN, Number.POSITIVE_INFINITY, Number.NEGATIVE_INFINITY])(
      'отбрасывает свечу со значением %s и сохраняет корректную свечу без изменений',
      (invalidPrice) => {
        const invalid = { ...candleFixture('2026-10-12T07:00:00Z'), [field]: invalidPrice };
        const valid = candleFixture('2026-10-12T08:00:00Z', 61000);

        expect(toChartCandles([invalid, valid])).toEqual([
          { time: Date.UTC(2026, 9, 12, 8) / 1000, open: 60900, high: 61200, low: 60700, close: 61000 },
        ]);
      },
    );
  });

  it('returns an empty series for no candles', () => {
    expect(toChartCandles([])).toEqual([]);
  });
});

describe('toPriceLevels', () => {
  it('builds position levels and support/resistance of the timeframe matching the interval', () => {
    const market = marketFixture({
      m15: { ...marketFixture().m15, support1: 60500, resistance1: 61500 },
      h4: { ...marketFixture().h4, support1: 57000, resistance1: 66000 },
    });

    const levels = toPriceLevels(positionFixture(), market, '4h');

    expect(levels.map((level) => [level.kind, level.title, level.price])).toEqual([
      ['entry', 'Entry', 60000],
      ['breakEven', 'BreakEven', 60100],
      ['stopLoss', 'SL', 58000],
      ['takeProfit', 'TP', 65000],
      ['liquidation', 'Liquidation', 50000],
      ['support', 'Support', 57000],
      ['resistance', 'Resistance', 66000],
    ]);
    expect(toPriceLevels(positionFixture(), market, '15m').find((level) => level.kind === 'support')?.price).toBe(60500);
  });

  it('omits missing, zero and negative values', () => {
    const position = positionFixture({
      breakEvenPrice: null,
      takeProfit: 0,
      stopLoss: -1,
      liquidationPrice: null,
    });
    const market = marketFixture({ h1: { ...marketFixture().h1, support1: null, resistance1: Number.NaN } });

    expect(toPriceLevels(position, market, '1h').map((level) => level.kind)).toEqual(['entry']);
  });

  it('works while position or market are not loaded', () => {
    expect(toPriceLevels(null, null, '1h')).toEqual([]);
    expect(toPriceLevels(null, marketFixture(), '1d').map((level) => level.kind)).toEqual(['support', 'resistance']);
    expect(toPriceLevels(positionFixture(), null, '1h').map((level) => level.kind)).not.toContain('support');
  });

  it.each([
    ['15m', 'm15'], ['1h', 'h1'], ['4h', 'h4'], ['1d', 'd1'],
  ] as const)('открытая карточка показывает уровни сделки и рынка на интервале %s', (interval, timeframe) => {
    const position = positionFixture({ markPrice: 61200 });
    const market = marketFixture({ [timeframe]: { ...marketFixture()[timeframe], support1: 59500, resistance1: 63000 } });

    expect(toPriceLevels(position, market, interval, 'open-preview')
      .map(({ kind, title, price }) => [kind, title, price])).toEqual([
      ['entry', 'Цена входа', 60000],
      ['breakEven', 'Безубыток', 60100],
      ['stopLoss', 'Stop Loss', 58000],
      ['takeProfit', 'Take Profit', 65000],
      ['liquidation', 'Ликвидация', 50000],
      ['lastPrice', 'Последняя цена', 61000],
      ['support', 'Поддержка', 59500],
      ['resistance', 'Сопротивление', 63000],
    ]);
    expect(toPriceLevels(position, market, interval, 'open-preview').slice(-2).every(({ dashed }) => dashed)).toBe(true);
  });

  it('не заменяет недоступную последнюю цену сохранённой Mark и не создаёт фиктивные уровни', () => {
    const position = positionFixture({ averageEntryPrice: null, breakEvenPrice: null, takeProfit: 0, stopLoss: -1, liquidationPrice: null });
    const market = marketFixture({
      price: { ...marketFixture().price, lastPrice: Number.NaN },
      h1: { ...marketFixture().h1, support1: 0, resistance1: null },
    });

    expect(toPriceLevels(position, market, '1h', 'open-preview')).toEqual([]);
    expect(toPriceLevels(position, null, '1h', 'open-preview')).toEqual([]);
    expect(toPriceLevels(null, marketFixture(), '1h', 'open-preview').map(({ kind }) => kind)).toEqual(['lastPrice', 'support', 'resistance']);
  });

  it('uses distinct colors for every level kind', () => {
    const levels = toPriceLevels(positionFixture(), marketFixture(), '1h');

    expect(new Set(levels.map((level) => level.color)).size).toBe(levels.length);
  });
});

it('синхронно сортирует свечи и объём, берёт последнюю валидную запись дубля и сохраняет ноль', () => {
  const at = (hour: number) => `2026-10-12T0${hour}:00:00Z`;
  const first = { ...candleFixture(at(6)), volume: 0 };
  const dupe = { ...candleFixture(at(7)), volume: 100 };
  const up = { ...dupe, volume: 200, open: dupe.close - 1 };
  const down = { ...candleFixture(at(8)), volume: 300, open: dupe.close + 1 };
  const invalid = { ...candleFixture(at(9)), volume: -1 };
  const data = toOpenPositionChartData([invalid, dupe, first, down, up, { ...up, high: NaN, volume: 500 }]);
  expect(data.candles.map(({ time }) => time)).toEqual(data.volumes.map(({ time }) => time));
  expect(data.volumes.map((bar) => 'value' in bar ? bar.value : null)).toEqual([0, 200, 300, null]);
  expect(data.volumes[1]).toMatchObject({ color: '#72d9a899' });
  expect(data.volumes[2]).toMatchObject({ color: '#ff98a799' });
});
