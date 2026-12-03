import { createRef } from 'react';
import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { createChart, type AutoscaleInfoProvider, type CandlestickSeriesPartialOptions, type UTCTimestamp } from 'lightweight-charts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PositionChart, type PositionChartLayout } from './PositionChart';
import type { ChartVolume, PriceLevel } from './positionChartAdapter';

vi.mock('lightweight-charts', () => ({
  ColorType: { Solid: 'solid' },
  CandlestickSeries: {},
  HistogramSeries: {},
  LineStyle: { Solid: 0, Dashed: 2 },
  createChart: vi.fn(),
}));

type Range = { from: number; to: number };
type ChartOptions = Omit<CandlestickSeriesPartialOptions, 'autoscaleInfoProvider'> & { autoscaleInfoProvider?: AutoscaleInfoProvider };

const initial = { from: 0, to: 8 };
const zoomed = { from: 2, to: 6 };
const narrowed = { from: 3, to: 5 };
const baseTime = 1_700_000_000;
const candles = Array.from({ length: 9 }, (_, index) => ({
  time: (baseTime + index * 3600) as UTCTimestamp,
  open: 100,
  high: 110,
  low: 90,
  close: 105,
}));
const levels = [] as const;

function chartFixture() {
  let range = initial;
  let auto = true;
  let prices = { from: 90, to: 110 };
  function queueRange(next: Range) {
    requestAnimationFrame(() => { range = next; });
  }
  const time = {
    getVisibleRange: () => ({ from: baseTime + range.from * 3600, to: baseTime + range.to * 3600 }),
    getVisibleLogicalRange: vi.fn(() => range),
    setVisibleLogicalRange: vi.fn(queueRange),
    setVisibleRange: vi.fn(({ from, to }: Range) => queueRange({
      from: (from - baseTime) / 3600,
      to: (to - baseTime) / 3600,
    })),
    fitContent: () => queueRange(initial),
  };
  const price = {
    getVisibleRange: () => prices,
    options: () => ({ autoScale: auto }),
    setVisibleRange: (next: Range) => { prices = next; auto = false; },
    setAutoScale: vi.fn((enabled: boolean) => { auto = enabled; }),
  };
  const series = {
    applyOptions: vi.fn<(options: ChartOptions) => void>(),
    setData: vi.fn(),
    createPriceLine: vi.fn(() => ({})),
    removePriceLine: vi.fn(),
  };
  const volume = { setData: vi.fn() };
  const chart = {
    addSeries: vi.fn((_series: unknown, _options: unknown, pane?: number) => pane === 1 ? volume : series),
    panes: () => [{}, { setStretchFactor: vi.fn() }],
    timeScale: () => time,
    priceScale: () => price,
    remove: vi.fn(),
  };
  vi.mocked(createChart).mockReturnValue(chart as unknown as ReturnType<typeof createChart>);
  return { chart, time, price, series, volume, move: (next: Range) => { range = next; } };
}

function pointer(target: Element | Window, type: string, id: number) {
  const event = new MouseEvent(type, { bubbles: true, button: 0 });
  Object.defineProperty(event, 'pointerId', { value: id });
  fireEvent(target, event);
}

function startGesture() {
  const chart = screen.getByRole('group', { name: 'График позиции' });
  pointer(chart, 'pointerdown', 1);
  pointer(chart, 'pointerdown', 2);
}

function endGesture(type: 'pointerup' | 'pointercancel') {
  pointer(window, type, 1);
  pointer(window, type, 2);
}

function dateRange(range: Range) {
  const utc = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short', timeStyle: 'short', timeZone: 'UTC' });
  return `${utc.format((baseTime + range.from * 3600) * 1000)} — ${utc.format((baseTime + range.to * 3600) * 1000)} UTC`;
}

describe('PositionChart', () => {
  let frames: Map<number, FrameRequestCallback>;

  beforeEach(() => {
    frames = new Map();
    let nextFrame = 0;
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.set(++nextFrame, callback);
      return nextFrame;
    });
    vi.stubGlobal('cancelAnimationFrame', (id: number) => frames.delete(id));
  });

  afterEach(() => vi.unstubAllGlobals());

  function advanceFrame() {
    act(() => {
      // Вызовы, запланированные во время отрисовки, выполняются в следующем кадре.
      for (const id of [...frames.keys()]) {
        const callback = frames.get(id);
        frames.delete(id);
        callback?.(0);
      }
    });
  }

  function setup() {
    const chart = chartFixture();
    const page = render(<PositionChart candles={candles} levels={levels} dataKey="btc:1h" label="График позиции" />);
    advanceFrame();
    fireEvent.click(screen.getByText('Вид графика'));
    const status = screen.getByRole('status');
    const undo = screen.getByRole('button', { name: 'Отменить изменение вида' });
    return { ...chart, status, undo, ...page };
  }

  it('показывает подписанные уровни вместо встроенной линии закрытия только в открытой карточке', () => {
    const { series } = chartFixture();
    const previewLevels: PriceLevel[] = [
      { kind: 'entry', title: 'Цена входа', price: 105, color: '#60a5fa', dashed: false },
      { kind: 'lastPrice', title: 'Последняя цена', price: 105, color: '#c5d8f4', dashed: true },
    ];
    const { rerender } = render(<PositionChart candles={candles} levels={previewLevels} dataKey="btc:1h" label="График позиции" />);
    expect(series.applyOptions).not.toHaveBeenCalledWith(expect.objectContaining({ priceLineVisible: false }));
    expect(screen.queryByRole('group', { name: 'Ценовые уровни' })).not.toBeInTheDocument();

    rerender(<PositionChart candles={candles} levels={previewLevels} dataKey="btc:1h" label="График позиции" presentation="open-preview" />);
    expect(series.applyOptions).toHaveBeenCalledWith({ priceLineVisible: false, lastValueVisible: false });
    expect(series.createPriceLine).toHaveBeenCalledWith(expect.objectContaining({ title: 'Последняя цена', price: 105, axisLabelVisible: true }));
    const legend = screen.getByRole('group', { name: 'Ценовые уровни' });
    expect(within(legend).getAllByRole('listitem')).toHaveLength(2);
    expect(within(legend).getByText('Цена входа')).toBeVisible();
    expect(within(legend).getByText('Последняя цена')).toBeVisible();
    expect(within(legend).getByRole('heading', { name: 'Уровни позиции' })).toBeVisible();
    expect(within(legend).getByRole('heading', { name: 'Уровни рынка' })).toBeVisible();
    expect(within(legend).getByText('Последняя цена').previousElementSibling).toHaveStyle({ borderTopStyle: 'dashed' });
    expect(within(legend).getByText('Цена входа').previousElementSibling).toHaveStyle({ borderTopStyle: 'solid' });
  });

  it('применяет свечи и объём одной выборки в двух рядах и очищает их одновременно', () => {
    const { chart, series, volume } = chartFixture();
    const bars = candles.map(({ time }, index) => ({ time, value: index * 100 }));
    const graph = (key: string, prices: typeof candles, volumes: ChartVolume[]) => (
      <PositionChart candles={prices} volumes={volumes} levels={levels} dataKey={key} label="График позиции" presentation="open-preview" />
    );
    const { rerender, unmount } = render(graph('btc:1h', candles, bars));
    expect(chart.addSeries).toHaveBeenCalledWith(expect.anything(), expect.anything(), 1);
    expect(series.setData).toHaveBeenLastCalledWith(candles);
    expect(volume.setData).toHaveBeenLastCalledWith(bars);
    expect(volume.setData.mock.calls.at(-1)?.[0].map(({ time }: ChartVolume) => time)).toEqual(candles.map(({ time }) => time));
    rerender(graph('btc:4h', [], []));
    expect(series.setData).toHaveBeenLastCalledWith([]);
    expect(volume.setData).toHaveBeenLastCalledWith([]);
    const updated = bars.slice(2).map((bar) => ({ ...bar, value: bar.value + 1 }));
    rerender(graph('btc:4h', candles.slice(2), updated));
    expect(series.setData).toHaveBeenLastCalledWith(candles.slice(2));
    expect(volume.setData).toHaveBeenLastCalledWith(updated);
    unmount();
    expect(chart.remove).toHaveBeenCalledTimes(1);
  });

  it('сохраняет фокус графика и убирает отдельную справку во встроенной карточке', () => {
    chartFixture();
    render(<PositionChart candles={candles} levels={levels} dataKey="btc:1h"
      label="График позиции" presentation="open-preview" />);
    expect(screen.queryByText('Вид графика')).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'График позиции' })).toHaveAttribute('tabindex', '0');
    expect(screen.queryByRole('button', { name: 'Управление графиком' })).not.toBeInTheDocument();
  });

  it('добавляет дальние уровни к авторанжу и сохраняет ручной диапазон при обновлении уровней', () => {
    const { price, series } = chartFixture();
    const previewLevels: PriceLevel[] = [
      { kind: 'liquidation', title: 'Ликвидация', price: 55, color: '#fb923c', dashed: false },
      { kind: 'takeProfit', title: 'Take Profit', price: 160, color: '#4ade80', dashed: false },
    ];
    const layout = createRef<PositionChartLayout>();
    const chart = (levels: PriceLevel[]) => (
      <PositionChart candles={candles} levels={levels} dataKey="btc:1h" label="График позиции" presentation="open-preview" layout={layout} />
    );
    const provider = () => series.applyOptions.mock.calls
      .map(([options]) => options.autoscaleInfoProvider)
      .filter((candidate) => candidate !== undefined)
      .at(-1);
    const base = { priceRange: { minValue: 90, maxValue: 110 }, margins: { above: 4, below: 2 } };
    const { rerender } = render(chart(previewLevels));
    expect(provider()?.(() => base)).toEqual(base);
    act(() => layout.current?.toggleLevels());
    expect(provider()?.(() => base)).toEqual({ ...base, priceRange: { minValue: 55, maxValue: 160 } });
    expect(provider()?.(() => null)).toBeNull();
    expect(provider()?.(() => ({ priceRange: null }))).toEqual({ priceRange: null });

    const manual = { from: 85, to: 125 };
    price.setVisibleRange(manual);
    price.setAutoScale.mockClear();
    rerender(chart([{ ...previewLevels[0]!, price: 44 }, previewLevels[1]!]));
    expect(price.setAutoScale).not.toHaveBeenCalled();
    expect(price.getVisibleRange()).toEqual(manual);
    expect(provider()?.(() => base)).toEqual({ ...base, priceRange: { minValue: 44, maxValue: 160 } });

    act(() => layout.current?.toggleLevels());
    expect(price.setAutoScale).toHaveBeenCalledWith(true);
    expect(provider()?.(() => base)).toEqual(base);
  });

  it('публикует статус после отложенного восстановления диапазона, не создавая Undo', () => {
    const { move, status, time, price, undo } = setup();
    startGesture();
    move(zoomed);
    expect(time.getVisibleLogicalRange()).toEqual(zoomed);
    endGesture('pointercancel');
    advanceFrame();
    expect(time.getVisibleLogicalRange()).toEqual(zoomed);
    expect(status).toBeEmptyDOMElement();
    advanceFrame();
    expect(time.getVisibleLogicalRange()).toEqual(initial);
    expect(price.options().autoScale).toBe(true);
    expect(status).toHaveTextContent(dateRange(initial));
    expect(status).toHaveTextContent('Автомасштаб цен включён.');
    expect(undo).toBeDisabled();
  });

  it('восстанавливает ручную цену и сохраняет прежний Undo', () => {
    const { move, status, time, price, undo } = setup();
    const manualPrices = { from: 70, to: 130 };
    price.setVisibleRange(manualPrices);
    startGesture();
    move(zoomed);
    endGesture('pointerup');
    advanceFrame();
    expect(undo).toBeEnabled();
    expect(time.getVisibleLogicalRange()).toEqual(zoomed);
    expect(status).toHaveTextContent(dateRange(zoomed));

    startGesture();
    move(narrowed);
    price.setVisibleRange({ from: 85, to: 115 });
    price.setAutoScale(true);
    endGesture('pointercancel');
    advanceFrame();
    advanceFrame();
    expect(time.getVisibleLogicalRange()).toEqual(zoomed);
    expect(price.getVisibleRange()).toEqual(manualPrices);
    expect(price.options().autoScale).toBe(false);
    expect(status).toHaveTextContent(dateRange(zoomed));
    expect(status).toHaveTextContent('Автомасштаб цен выключен.');
    expect(undo).toBeEnabled();

    fireEvent.click(undo);
    advanceFrame();
    expect(time.getVisibleLogicalRange()).toEqual(initial);
    expect(price.getVisibleRange()).toEqual(manualPrices);
    expect(status).toHaveTextContent(dateRange(initial));
    expect(undo).toBeDisabled();
  });

  it('не публикует отменённый жест после начала нового', () => {
    const { move, status } = setup();
    startGesture();
    move(zoomed);
    endGesture('pointercancel');
    advanceFrame();
    startGesture();
    advanceFrame();
    expect(status).toBeEmptyDOMElement();
  });

  it('не считывает восстановление после смены позиции', () => {
    const { move, status, time, rerender } = setup();
    startGesture();
    move(zoomed);
    endGesture('pointercancel');
    advanceFrame();
    rerender(<PositionChart candles={candles} levels={levels} dataKey="eth:1h" label="График позиции" />);
    advanceFrame();
    expect(time.getVisibleLogicalRange()).toEqual(initial);
    expect(status).toBeEmptyDOMElement();
  });

  it('отменяет чтение вида при размонтировании', () => {
    const { move, time, unmount } = setup();
    startGesture();
    move(zoomed);
    endGesture('pointercancel');
    advanceFrame();
    time.getVisibleLogicalRange.mockClear();
    unmount();
    advanceFrame();
    expect(time.getVisibleLogicalRange).not.toHaveBeenCalled();
  });
});
