import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { marketFixture, positionFixture } from '../test/positionFixtures';
import { openPositionMarketUnits } from './openPositionMarketUnits';
import { levelScale, placeLevelLabels } from './openPositionLevelMap';
import { OpenPositionMarketFacts, PositionMarketContext } from './PositionMarketContext';
import type { MarketTimeframe } from './positionTypes';

const normalize = (value: string) => value.replace(/\s/g, ' ');

function valueOf(term: string): string {
  return normalize(screen.getByText(term, { selector: 'dt' }).nextElementSibling?.textContent ?? '');
}

function timeframeValueOf(timeframeLabel: string, term: string): string {
  const card = screen.getByRole('heading', { level: 4, name: timeframeLabel }).parentElement;
  if (card === null) {
    throw new Error(`Карточка таймфрейма ${timeframeLabel} не найдена`);
  }

  return normalize(within(card).getByText(term, { selector: 'dt' }).nextElementSibling?.textContent ?? '');
}

function renderWithPrice(price24hChangePct: number) {
  const market = marketFixture();
  render(<PositionMarketContext market={{ ...market, price: { ...market.price, price24hChangePct } }} />);
}

// Backend выставляет trend = unknown ровно тогда, когда хотя бы одна EMA недоступна (emaIsReliable = false).
const EMA_AVAILABLE: Partial<MarketTimeframe> = { ema200: 59000, emaIsReliable: true, emaHasFallback: false };
const EMA_FALLBACK: Partial<MarketTimeframe> = { ema200: 59000, emaIsReliable: true, emaHasFallback: true };
const EMA_UNAVAILABLE: Partial<MarketTimeframe> = { ema200: null, trend: 'unknown', emaIsReliable: false };

function timeframe(overrides: Partial<MarketTimeframe>): MarketTimeframe {
  return { ...marketFixture().h1, ...overrides };
}

describe('PositionMarketContext', () => {
  it('показывает четыре показателя единого снимка, диапазон и время Funding', async () => {
    const market = marketFixture();
    const user = userEvent.setup();
    render(<><OpenPositionMarketFacts market={market} /><PositionMarketContext market={market} heading="h3" presentation="open-preview" /></>);

    const region = screen.getByRole('region', { name: 'Рыночный контекст' });
    expect(valueOf('Последняя цена')).toBe('61 000');
    expect(valueOf('Изменение за 24 ч')).toBe('−1,25 %');
    expect(valueOf('Funding Rate')).toBe('+0,01 %');
    expect(valueOf('Объём за 24 ч')).toBe('15 000');
    expect(screen.getByText(/^Диапазон:/)).toHaveTextContent(/59\s800 – 62\s000/);
    expect(screen.getByText(/Следующее начисление/).querySelector('time')).toHaveAttribute('datetime', market.derivatives.nextFundingTime);
    expect(within(region).queryByText('Funding Rate')).not.toBeInTheDocument();
    expect(within(region).getByText('15m', { selector: 'h4' })).not.toBeVisible();

    const trends = within(region).getByText('Тренды и индикаторы', { selector: 'summary' });
    const derivatives = within(region).getByText('Деривативы и стакан', { selector: 'summary' });
    expect(trends.parentElement).not.toHaveAttribute('open');
    expect(derivatives.parentElement).not.toHaveAttribute('open');

    await user.click(trends);
    expect(within(region).getByRole('heading', { name: '15m' })).toBeVisible();
    expect(within(region).queryByText('Минимум 24ч')).not.toBeInTheDocument();
    expect(within(region).getAllByText('Поддержка 2')).toHaveLength(4);

    await user.click(derivatives);
    expect(derivatives.parentElement).toHaveAttribute('open');
    expect(valueOf('Open Interest')).toBe('52 000');
    expect(valueOf('Top 5')).not.toBe('');
  });

  it.each([
    ['XRPUSDT', 'USDT', 'linear', 'XRP', 'USDT', 'USDT'],
    ['BTCUSD', 'BTC', 'inverse', 'USD', 'BTC', 'USD'],
    ['ETHUSDC-27MAR26', 'USDC', 'linear', 'ETH', 'USDC', 'USDC'],
    ['BTCPERP', 'USDC', 'linear', 'BTC', 'USDC', 'USDC'],
  ] as const)('показывает исходный оборот и объём %s в единицах Bybit', (symbol, settlementAsset, marketCategory, volume, turnover, price) => {
    const units = openPositionMarketUnits(positionFixture({ symbol, settlementAsset, marketCategory }), 'Bybit');
    render(<OpenPositionMarketFacts market={marketFixture()} units={units} />);
    expect(valueOf('Последняя цена')).toBe(`61 000 ${price}`);
    expect(valueOf('Объём за 24 ч')).toBe(`15 000 ${volume}`);
    expect(screen.getByText(/^Оборот:/)).toHaveTextContent(new RegExp(`915\\s000\\s000 ${turnover}`));
  });

  it.each([
    [0.0001, '+0,01 %'],
    [-0.0001, '−0,01 %'],
    [0, '0,0000 %'],
    [null, 'Нет данных'],
  ])('показывает Funding Rate %s как %s', (rate, expected) => {
    const market = marketFixture();
    render(<OpenPositionMarketFacts market={rate === null ? null : {
      ...market, price: { ...market.price, price24hChangePct: rate }, derivatives: { ...market.derivatives, fundingRate: rate, nextFundingTime: null },
    }} />);
    expect(valueOf('Funding Rate')).toBe(expected);
    const cssClass = rate && rate > 0 ? 'value-positive' : rate && rate < 0 ? 'value-negative' : '';
    for (const label of ['Funding Rate', 'Изменение за 24 ч']) {
      expect(screen.getByText(label, { selector: 'dt' }).nextElementSibling?.className).toBe(cssClass);
    }
    expect(screen.queryByText(/Следующее начисление/)).not.toBeInTheDocument();
  });

  it.each([
    [0.0234, '+2,34 %'],
    [-0.0156, '−1,56 %'],
    [0, '0,00 %'],
  ])('shows 24h price change fraction %s as %s', (price24hChangePct, expected) => {
    renderWithPrice(price24hChangePct);

    expect(valueOf('Изменение 24ч')).toBe(expected);
  });

  it('показывает количество Open Interest и его стоимость в соответствующих строках', () => {
    render(<PositionMarketContext market={marketFixture()} />);

    expect(valueOf('Open Interest')).toBe('52 тыс.');
    expect(valueOf('Open Interest, стоимость')).toBe('3,17 млрд');
  });

  it('keeps metrics already expressed in percent units unscaled', () => {
    const market = marketFixture();
    render(
      <PositionMarketContext
        market={{
          ...market,
          price: { ...market.price, spreadPct: 0.25 },
          derivatives: { ...market.derivatives, premiumVsIndexPct: 0.05 },
        }}
      />,
    );

    expect(valueOf('Спред')).toBe('0,25 %');
    expect(valueOf('Премия к индексу')).toBe('0,05 %');
    expect(valueOf('Изменение OI 1ч / 4ч')).toBe('+0,40 % / −1,10 %');
    expect(valueOf('Поток сделок, дельта')).toBe('+9,09 %');
    expect(valueOf('Funding')).toBe('+0,01 %');
    expect(valueOf('Long / Short')).toBe('52 % / 48 %');
  });

  it.each([
    ['reliable EMA', { trend: 'bullish', ...EMA_AVAILABLE }, 'Восходящий'],
    ['EMA fallback', { trend: 'bullish', ...EMA_FALLBACK }, 'Восходящий (резервный расчёт)'],
    ['unavailable EMA', { ...EMA_UNAVAILABLE, emaHasFallback: false }, 'Не определён (ненадёжно)'],
    ['unavailable EMA with partial fallback', { ...EMA_UNAVAILABLE, emaHasFallback: true }, 'Не определён (ненадёжно)'],
  ] satisfies [string, Partial<MarketTimeframe>, string][])(
    'marks trend quality for %s',
    (_, overrides, expected) => {
      render(<PositionMarketContext market={marketFixture({ h1: timeframe(overrides) })} />);

      expect(timeframeValueOf('1h', 'Тренд')).toBe(expected);
    },
  );

  it('applies EMA quality flags of each timeframe to its own trend', () => {
    render(
      <PositionMarketContext
        market={marketFixture({
          m15: timeframe({ trend: 'sideways', ...EMA_AVAILABLE }),
          h1: timeframe({ trend: 'bullish', ...EMA_FALLBACK }),
          h4: timeframe({ trend: 'bearish', ...EMA_AVAILABLE }),
          d1: timeframe({ ...EMA_UNAVAILABLE, emaHasFallback: false }),
        })}
      />,
    );

    expect(timeframeValueOf('15m', 'Тренд')).toBe('Боковой');
    expect(timeframeValueOf('1h', 'Тренд')).toBe('Восходящий (резервный расчёт)');
    expect(timeframeValueOf('4h', 'Тренд')).toBe('Нисходящий');
    expect(timeframeValueOf('1d', 'Тренд')).toBe('Не определён (ненадёжно)');
  });

  it('keeps RSI, ATR and volume ratio quality flags independent of EMA flags', () => {
    render(
      <PositionMarketContext
        market={marketFixture({
          h1: timeframe({
            trend: 'bullish',
            ...EMA_FALLBACK,
            rsi14: 58.4,
            rsi14IsReliable: false,
            atrIsFallback: true,
            volumeRatioIsReliable: true,
            volumeRatioIsFallback: false,
          }),
          h4: timeframe({
            trend: 'bearish',
            ...EMA_AVAILABLE,
            rsi14: null,
            rsi14IsReliable: false,
            volumeRatioIsFallback: true,
          }),
        })}
      />,
    );

    expect(timeframeValueOf('1h', 'RSI 14')).toBe('58,4 (ненадёжно)');
    expect(timeframeValueOf('1h', 'ATR 14')).toMatch(/^\S+ \(резервный расчёт\)$/);
    expect(timeframeValueOf('1h', 'Отн. объём')).toBe('1,2');
    expect(timeframeValueOf('4h', 'RSI 14')).toBe('—');
    expect(timeframeValueOf('4h', 'ATR 14')).not.toMatch(/\(/);
    expect(timeframeValueOf('4h', 'Отн. объём')).toBe('1,2 (резервный расчёт)');
  });
});

describe('детали встроенного рынка', () => {
  const units = openPositionMarketUnits(positionFixture({ symbol: 'XRPUSDT' }), 'Bybit');
  async function open(market = marketFixture(), summary = 'Тренды и индикаторы') {
    const user = userEvent.setup();
    const result = render(<PositionMarketContext market={market} presentation="open-preview" units={units} />);
    await user.click(screen.getByText(summary, { selector: 'summary' }));
    return result;
  }

  it('показывает валидные баллы, границы RSI, общий масштаб объёма и обе единицы ATR', async () => {
    const m15 = timeframe({ trend: 'bullish', trendStrength: 0.82, rsi14: 58, atr14: 0.0062, volumeRatio: .84,
      lastCandle: { ...marketFixture().m15.lastCandle, close: .6253 } });
    const h1 = timeframe({ trendStrength: 0, rsi14: null, volumeRatio: 1.12, atr14: .0062,
      lastCandle: { ...marketFixture().h1.lastCandle, close: 0 } });
    const h4 = timeframe({ volumeRatio: 2.17 });
    const d1 = timeframe({ volumeRatio: -1, atr14: null });
    await open(marketFixture({ m15, h1, h4, d1 }));
    const card = screen.getByRole('heading', { name: '15m' }).parentElement!;
    const dd = (label: string) => within(card).getByText(label, { selector: 'dt' }).nextElementSibling!;
    const scale = (label: string) => dd(label).nextElementSibling!;
    expect(dd('Тренд')).toHaveTextContent('Восходящий · 82/100');
    expect(scale('Тренд').querySelector('.open-position-scale-fill')).toHaveStyle({ width: '82%' });
    expect(within(screen.getByRole('heading', { name: '1h' }).parentElement!).getByRole('group', { name: 'Сила тренда' })).toHaveTextContent('0/100');
    expect(scale('RSI (14)').querySelector('.open-position-scale-marker')).toHaveStyle({ left: '58%' });
    expect([...scale('RSI (14)').querySelectorAll('.open-position-indicator-tick')].map((node) => (node as HTMLElement).style.left)).toEqual(['30%', '70%']);
    expect([...scale('RSI (14)').querySelectorAll('.open-position-scale-labels > span')].map((node) => node.textContent)).toEqual(['0', '30', '70', '100']);
    expect(within(screen.getByRole('heading', { name: '1h' }).parentElement!).getByText('RSI (14)').nextElementSibling?.nextElementSibling?.querySelector('.open-position-scale-marker')).toBeNull();
    expect(dd('Относительный объём')).toHaveTextContent('0,84×');
    expect(scale('Относительный объём').querySelector('.open-position-scale-marker')).toHaveStyle({ left: '33.6%' });
    expect(scale('Относительный объём').querySelector('.open-position-indicator-tick')).toHaveStyle({ left: '40%' });
    expect([...scale('Относительный объём').querySelectorAll('.open-position-scale-labels > span')].map((node) => node.textContent)).toEqual(['0×', '1,00×', '2,50×']);
    expect(timeframeValueOf('1h', 'Относительный объём')).toContain('1,12×');
    expect(timeframeValueOf('4h', 'Относительный объём')).toContain('2,17×');
    expect(dd('ATR (14)')).toHaveTextContent(/0,99 %.*0,0062 USDT/);
    expect(timeframeValueOf('1h', 'ATR (14)')).toMatch(/^—.*0,0062 USDT/);
    expect(timeframeValueOf('1d', 'ATR (14)')).toBe('—');
  });

  it('строит обе пары с общей разметкой, точкой цены и раздельным списком пропусков', async () => {
    const small = timeframe({ support1: 99, support2: 98, resistance1: 101, resistance2: 102 });
    const large = timeframe({ ...small, resistance2: 140 });
    const market = marketFixture({ price: { ...marketFixture().price, lastPrice: 100 }, m15: small, h1: small, h4: large, d1: { ...small, resistance2: null } });
    expect(levelScale([small], 100)).toBe(16);
    expect(levelScale([small, large], 100)).toBeCloseTo(8);
    await open(market);
    const card = (label: string) => screen.getByRole('heading', { name: label }).parentElement!;
    expect(within(card('15m')).getByRole('heading', { name: 'Уровни USDT' })).toBeVisible();
    expect(card('15m').querySelector('.open-position-level-axis')).toHaveAttribute('aria-hidden', 'true');
    expect(card('15m').querySelector('.first.support')).toHaveTextContent('99Поддержка 1');
    expect(card('15m').querySelector('.second.support')).toHaveTextContent('98Поддержка 2');
    expect(card('15m').querySelector('.first.resistance')).toHaveTextContent('101Сопротивление 1');
    expect(card('15m').querySelector('.second.resistance')).toHaveTextContent('102Сопротивление 2');
    expect(card('15m').querySelector('.last')).toHaveTextContent('100Последняя цена');
    const distance = (element: Element) => {
      const marker = (selector: string) => parseFloat((element.querySelector(selector) as HTMLElement).style.getPropertyValue('--level-mark'));
      return marker('.last') - marker('.first.resistance');
    };
    expect(distance(card('15m'))).toBeCloseTo(distance(card('4h')));
    expect(card('1d').querySelector('.second.resistance')).toBeNull();
    expect(card('1d').querySelector('.open-position-level-missing')).toHaveTextContent('—Сопротивление 2');
    const layout = placeLevelLabels([-1, 0, 1], [24, 24, 30], 1).labels;
    expect(layout[1]!.label - layout[0]!.label).toBe(27);
    expect(layout[2]!.label - layout[1]!.label).toBe(30);
    expect(layout[2]!.mark - layout[0]!.mark).toBe(2);
  });

  it('показывает значения OI, стакан, дисбаланс и наблюдаемый поток без пересчёта дельты', async () => {
    const base = marketFixture();
    const windowStart = new Date(2026, 9, 12, 23, 58, 14).toISOString();
    const windowEnd = new Date(2026, 9, 13, 0, 3, 45).toISOString();
    await open({
      ...base, derivatives: { ...base.derivatives, longRatio: .513, shortRatio: .487, premiumVsIndexPct: .05 },
      orderBook: { ...base.orderBook, bestBidPrice: 11, bestAskPrice: 13, imbalanceTop5: -.04, imbalanceTop10: 0, imbalanceTop20: .12 },
      tradeFlow: { ...base.tradeFlow, buyVolume: 51_800, sellVolume: 48_200, deltaPct: -3.6, totalTrades: 41, windowStart, windowEnd },
    }, 'Деривативы и стакан');
    const orderFlow = within(screen.getByRole('region', { name: 'Стакан и сделки' }));
    const quotes = orderFlow.getByLabelText('Лучшие котировки и спред');
    expect([...quotes.querySelectorAll('dt')].map(({ textContent }) => textContent)).toEqual(['Best Bid', 'Best Ask', 'Спред']);
    expect(within(quotes).queryByText('Режим рынка')).not.toBeInTheDocument();
    expect(quotes.nextElementSibling).toContainElement(orderFlow.getByText('Режим рынка'));
    expect(orderFlow.getByRole('heading', { name: 'Дисбаланс стакана' })).toBeVisible();
    expect(orderFlow.getByRole('heading', { name: 'Поток сделок' })).toBeVisible();
    expect(orderFlow.getByText('Taker Buy')).toBeVisible();
    expect(orderFlow.getByText('Taker Sell')).toBeVisible();
    expect(valueOf('Open Interest')).toBe('52 000');
    expect(valueOf('Open Interest, стоимость')).toBe('3 172 000 000');
    expect(valueOf('Изменение OI 1h')).toBe('+0,40 %');
    expect(valueOf('Изменение OI 4h')).toBe('−1,10 %');
    expect(valueOf('Премия к индексу')).toBe('0,05 %');
    expect(valueOf('Best Bid')).toBe('11 USDT');
    expect(valueOf('Best Ask')).toBe('13 USDT');
    expect(valueOf('Спред')).toBe('0,00 %');
    expect(valueOf('Режим рынка')).not.toBe('');
    expect(screen.getByText('51,30 %')).toBeVisible();
    expect(screen.getByText('48,70 %')).toBeVisible();
    for (const [depth, value, left] of [[5, '−0,04', 48], [10, '0', 50], [20, '0,12', 56]] as const) {
      const valueNode = screen.getByText(`Top ${depth}`).nextElementSibling;
      expect(valueNode).toHaveTextContent(value);
      const marker = valueNode?.querySelector<HTMLElement>('.open-position-imbalance-marker');
      expect(parseFloat(marker?.style.left ?? '')).toBeCloseTo(left);
    }
    expect(valueOf('Taker Buy')).toBe('51 800 XRP');
    expect(valueOf('Taker Sell')).toBe('48 200 XRP');
    expect(screen.getByText('51,80 %')).toBeVisible();
    expect(screen.getByText('48,20 %')).toBeVisible();
    expect(valueOf('Сделки')).toBe('41');
    expect(valueOf('Дельта потока')).toBe('−3,60 %');
    expect(valueOf('Окно наблюдения')).toMatch(/12\.10\.\d+, 23:58:14 – 13\.10\.\d+, 00:03:45/);
  });

  it.each([[0, 0], [0, 1], [1, 0], [.6, .6]])('различает пустую, одностороннюю и противоречивую долю %s/%s', async (longRatio, shortRatio) => {
    const base = marketFixture();
    const { container } = await open({
      ...base, derivatives: { ...base.derivatives, longRatio, shortRatio },
      tradeFlow: { ...base.tradeFlow, buyVolume: 0, sellVolume: 0 },
    }, 'Деривативы и стакан');
    const ratio = screen.getByRole('heading', { name: 'Long / Short' }).parentElement!;
    expect(container.querySelectorAll('.open-position-split-bar')).toHaveLength(longRatio + shortRatio === 1 ? 1 : 0);
    if (longRatio + shortRatio === 0) expect(within(ratio).getByText('Нет данных')).toBeVisible();
    if (longRatio + shortRatio === 1) expect(within(ratio).getByText('100,00 %')).toBeVisible();
    expect(valueOf('Taker Buy')).toBe('0 XRP');
    expect(valueOf('Taker Sell')).toBe('0 XRP');
  });
});
