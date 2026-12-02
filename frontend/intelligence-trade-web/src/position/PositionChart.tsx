import { useEffect, useId, useImperativeHandle, useRef, useState, type FormEvent, type KeyboardEvent, type Ref } from 'react';
import {
  CandlestickSeries,
  ColorType,
  LineStyle,
  createChart,
  type AutoscaleInfoProvider,
  type IChartApi,
  type ISeriesApi,
  type LogicalRange,
  type UTCTimestamp,
} from 'lightweight-charts';
import type { ChartCandle, PriceLevel } from './positionChartAdapter';
import { chartPriceScale, formatChartPrice } from './chartPriceFormat';

interface PositionChartProps {
  candles: readonly ChartCandle[];
  levels: readonly PriceLevel[];
  /** Позиция и интервал: при смене набора свечей масштаб подгоняется под новые данные. */
  dataKey: string;
  label: string;
  presentation?: 'open-preview';
  layout?: Ref<PositionChartLayout>;
}

export interface PositionChartLayout {
  capture: () => void;
  restore: () => void;
}

const COLORS = {
  text: '#a2aec3',
  grid: '#293547',
  border: '#667789',
  crosshairLabel: '#293547',
  up: '#72d9a8',
  down: '#ff98a7',
} as const;

type ChartView = {
  time: { from: UTCTimestamp; to: UTCTimestamp } | null;
  price: { from: number; to: number } | null;
  auto: boolean;
};

type ViewSnapshot = {
  view: ChartView;
  logical: LogicalRange | null;
  revision: number;
  manualTime: boolean;
  allLevels: boolean;
};

function readView(chart: IChartApi): ChartView {
  const time = chart.timeScale().getVisibleRange();
  const price = chart.priceScale('right');
  return {
    time: time && typeof time.from === 'number' && typeof time.to === 'number'
      ? { from: time.from, to: time.to } : null,
    price: price.getVisibleRange(),
    auto: price.options().autoScale,
  };
}

function restoreView(chart: IChartApi, snapshot: ViewSnapshot, revision: number) {
  const { view, logical } = snapshot;
  if (logical && snapshot.revision === revision) chart.timeScale().setVisibleLogicalRange(logical);
  else if (view.time) chart.timeScale().setVisibleRange(view.time);
  const price = chart.priceScale('right');
  if (!view.auto && view.price) price.setVisibleRange(view.price);
  price.setAutoScale(view.auto);
}

type TimeDirection = 'back' | 'forward' | 'in' | 'out';

function changeTimeRange(chart: IChartApi, count: number, direction: TimeDirection) {
  const scale = chart.timeScale();
  const range = scale?.getVisibleLogicalRange();
  if (!range || count < 2) return false;
  const available = count - 1;
  const width = Math.max(1, Math.min(available, range.to - range.from));
  const target = Math.max(1, Math.min(available, width * (direction === 'in' ? 0.67 : direction === 'out' ? 1.5 : 1)));
  const step = direction === 'back' ? -width / 2 : direction === 'forward' ? width / 2 : 0;
  const from = Math.max(0, Math.min(available - target, range.from + step + (width - target) / 2));
  scale.setVisibleLogicalRange({ from, to: from + target });
  return true;
}

const utc = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short', timeStyle: 'short', timeZone: 'UTC' });

function viewDescription(view: ChartView | null) {
  if (!view?.time) return 'Диапазон появится после загрузки свечей.';
  const { time, price, auto } = view;
  const dates = `${utc.format(time.from * 1000)} — ${utc.format(time.to * 1000)} UTC`;
  const prices = price ? `Цены ${formatChartPrice(price.from)} — ${formatChartPrice(price.to)}.` : '';
  return `${dates}. ${prices} Автомасштаб цен ${auto ? 'включён' : 'выключен'}.`;
}

/**
 * Свечной график TradingView Lightweight Charts. Chart создаётся один раз на время жизни
 * компонента и удаляется при unmount; данные и price lines обновляются без пересоздания chart.
 * Размер следует за контейнером через встроенный `ResizeObserver` (`autoSize`).
 */
export function PositionChart({ candles, levels, dataKey, label, presentation, layout }: PositionChartProps) {
  const openPreview = presentation === 'open-preview';
  const containerRef = useRef<HTMLDivElement>(null);
  const chartRef = useRef<IChartApi | null>(null);
  const seriesRef = useRef<ISeriesApi<'Candlestick'> | null>(null);
  const priceBase = useRef(100);
  const [view, setView] = useState<ChartView | null>(null);
  const [help, setHelp] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const allLevels = useRef(false);
  const candleCount = useRef(0);
  const transition = useRef<{ key: string | null; snapshot: ViewSnapshot } | null>(null);
  const lastView = useRef<typeof transition.current>(null);
  const layoutFrame = useRef(0);
  const discardGesture = useRef<() => void>(() => {});
  const resetLevelMode = useRef<(all: boolean) => void>(() => {});
  const [undo, setUndo] = useState<ViewSnapshot | null>(null);
  const [announcement, setAnnouncement] = useState('');
  const [timeError, setTimeError] = useState('');
  const [priceError, setPriceError] = useState('');
  const id = useId();
  const key = useRef<string | null>(null);
  const manualTime = useRef(false);
  const revision = useRef(0);
  const publish = useRef<(announce?: boolean) => void>(() => {});

  useImperativeHandle(layout, () => ({
    capture() {
      if (chartRef.current) transition.current = { key: key.current, snapshot: readSnapshot(chartRef.current) };
    },
    restore() {
      const captured = transition.current ?? lastView.current;
      transition.current = null;
      cancelAnimationFrame(layoutFrame.current);
      layoutFrame.current = requestAnimationFrame(() => {
        layoutFrame.current = requestAnimationFrame(() => {
          const chart = chartRef.current;
          if (!chart || !captured || key.current !== captured.key || !candles.length) return;
          const snapshot = captured.snapshot;
          const saved = snapshot.view.time;
          if (snapshot.revision !== revision.current && saved) {
            const from = Math.max(saved.from, candles[0]!.time) as UTCTimestamp;
            const to = Math.min(saved.to, candles[candles.length - 1]!.time) as UTCTimestamp;
            restoreView(chart, {
              ...snapshot,
              logical: null,
              view: { ...snapshot.view, time: from <= to ? { from, to } : null },
            }, revision.current);
          } else {
            restoreView(chart, snapshot, revision.current);
          }
          manualTime.current = snapshot.manualTime;
          publish.current();
        });
      });
    },
  }));

  function readSnapshot(chart: IChartApi): ViewSnapshot {
    return {
      view: readView(chart),
      logical: chart.timeScale().getVisibleLogicalRange(),
      revision: revision.current,
      manualTime: manualTime.current,
      allLevels: allLevels.current,
    };
  }

  useEffect(() => {
    const element = containerRef.current;
    if (element === null) return;
    const container = element;

    const chart = createChart(container, {
      autoSize: true,
      layout: {
        background: { type: ColorType.Solid, color: 'transparent' },
        textColor: COLORS.text,
        fontFamily: getComputedStyle(container).fontFamily,
        attributionLogo: false,
      },
      grid: {
        vertLines: { color: COLORS.grid },
        horzLines: { color: COLORS.grid },
      },
      rightPriceScale: { borderColor: COLORS.border },
      timeScale: { borderColor: COLORS.border, timeVisible: true, secondsVisible: false, lockVisibleTimeRangeOnResize: openPreview },
      ...(openPreview && {
        handleScroll: { mouseWheel: false },
        handleScale: { mouseWheel: false, axisDoubleClickReset: { price: false, time: true } },
      }),
      crosshair: {
        vertLine: { labelBackgroundColor: COLORS.crosshairLabel },
        horzLine: { labelBackgroundColor: COLORS.crosshairLabel },
      },
      kineticScroll: { mouse: false, touch: false },
      localization: { locale: 'ru-RU' },
    });
    chartRef.current = chart;
    priceBase.current = 100;
    seriesRef.current = chart.addSeries(CandlestickSeries, {
      priceFormat: { type: 'custom', formatter: formatChartPrice, minMove: 0.01, base: 100 },
      upColor: COLORS.up,
      downColor: COLORS.down,
      wickUpColor: COLORS.up,
      wickDownColor: COLORS.down,
      borderVisible: false,
    });

    let frame = 0;
    let gestureFrame = 0;
    let restoreFrame = 0;
    let gestureId = 0;
    let wheelTimer: ReturnType<typeof setTimeout> | undefined;
    let before: ViewSnapshot | null = null;
    let gestureKey: string | null = null;
    const pointers = new Set<number>();

    publish.current = (announce = false) => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        const snapshot = readSnapshot(chart);
        const current = snapshot.view;
        lastView.current = { key: key.current, snapshot };
        setView(current);
        if (announce) setAnnouncement(viewDescription(current));
      });
    };
    function begin() {
      if (before && gestureKey === key.current) return;
      gestureId += 1;
      cancelAnimationFrame(restoreFrame);
      before = readSnapshot(chart);
      gestureKey = key.current;
    }
    function finish(cancelled = false) {
      const previous = before;
      const previousKey = gestureKey;
      const completedGesture = gestureId;
      before = null;
      cancelAnimationFrame(gestureFrame);
      gestureFrame = requestAnimationFrame(() => {
        gestureFrame = 0;
        if (!previous || chartRef.current !== chart || key.current !== previousKey) return;
        if (cancelled) {
          const restoredRevision = revision.current;
          allLevels.current = previous.allLevels;
          setShowAll(previous.allLevels);
          restoreView(chart, previous, restoredRevision);
          manualTime.current = previous.manualTime;
          // Lightweight Charts применяет диапазон в своём кадре отрисовки.
          restoreFrame = requestAnimationFrame(() => {
            if (gestureId !== completedGesture || chartRef.current !== chart ||
                key.current !== previousKey || revision.current !== restoredRevision) return;
            const snapshot = readSnapshot(chart);
            const restored = snapshot.view;
            lastView.current = { key: key.current, snapshot };
            setView(restored);
            setAnnouncement(viewDescription(restored));
          });
          return;
        }
        const next = readView(chart);
        const logical = chart.timeScale().getVisibleLogicalRange();
        const movedTime = previous.logical?.from !== logical?.from || previous.logical?.to !== logical?.to;
        const changed = movedTime || previous.view.auto !== next.auto ||
          previous.view.price?.from !== next.price?.from || previous.view.price?.to !== next.price?.to;
        if (!changed) return;
        if (movedTime) manualTime.current = true;
        setUndo(previous);
        lastView.current = { key: key.current, snapshot: readSnapshot(chart) };
        setView(next);
        setAnnouncement(viewDescription(next));
      });
    }
    function pointerDown(event: PointerEvent) {
      if (event.button !== 0) return;
      begin();
      pointers.add(event.pointerId);
    }
    function pointerUp(event: PointerEvent) {
      if (pointers.delete(event.pointerId) && pointers.size === 0) finish();
    }
    function pointerCancel(event: PointerEvent) {
      if (!pointers.has(event.pointerId)) return;
      pointers.clear();
      clearTimeout(wheelTimer);
      finish(true);
    }
    function chartArea(event: MouseEvent) {
      const bounds = container.getBoundingClientRect();
      if (event.clientY < bounds.top || event.clientY >= bounds.bottom - chart.timeScale().height()) return null;
      if (event.clientX < bounds.left || event.clientX >= bounds.right) return null;
      return event.clientX >= bounds.right - chart.priceScale('right').width() ? 'price' : 'plot';
    }
    function wheel(event: WheelEvent) {
      if (openPreview) {
        if (event.ctrlKey || event.metaKey || !event.deltaY || candleCount.current < 2 || chartArea(event) !== 'plot') return;
        if (!chart.timeScale().getVisibleLogicalRange()) return;
        event.preventDefault();
      }
      begin();
      if (openPreview) changeTimeRange(chart, candleCount.current, event.deltaY < 0 ? 'in' : 'out');
      clearTimeout(wheelTimer);
      wheelTimer = setTimeout(() => { if (pointers.size === 0) finish(); }, 120);
    }
    discardGesture.current = () => {
      gestureId += 1;
      cancelAnimationFrame(gestureFrame);
      cancelAnimationFrame(restoreFrame);
      clearTimeout(wheelTimer);
      before = null;
      setUndo(null);
    };
    resetLevelMode.current = on => {
      discardGesture.current();
      allLevels.current = on;
      setShowAll(on);
      chart.priceScale('right').setAutoScale(true);
      publish.current(true);
    };
    function doubleClick(event: MouseEvent) {
      if (openPreview) {
        if (chartArea(event) === 'price' && candleCount.current > 0) resetLevelMode.current(false);
        return;
      }
      if (gestureFrame !== 0) return;
      begin();
      finish();
    }
    container.addEventListener('pointerdown', pointerDown, true);
    container.addEventListener('wheel', wheel, { capture: true, passive: !openPreview });
    container.addEventListener('dblclick', doubleClick, true);
    window.addEventListener('pointerup', pointerUp, true);
    window.addEventListener('pointercancel', pointerCancel, true);

    return () => {
      cancelAnimationFrame(frame);
      cancelAnimationFrame(layoutFrame.current);
      cancelAnimationFrame(gestureFrame);
      cancelAnimationFrame(restoreFrame);
      clearTimeout(wheelTimer);
      container.removeEventListener('pointerdown', pointerDown, true);
      container.removeEventListener('wheel', wheel, true);
      container.removeEventListener('dblclick', doubleClick, true);
      window.removeEventListener('pointerup', pointerUp, true);
      window.removeEventListener('pointercancel', pointerCancel, true);
      seriesRef.current = null;
      chartRef.current = null;
      chart.remove();
    };
  }, [openPreview]);

  useEffect(() => {
    const series = seriesRef.current;
    if (series === null) return;
    const prices = candles.flatMap(({ open, high, low, close }) => [open, high, low, close]);
    prices.push(...levels.map(({ price }) => price));
    const base = 10 ** chartPriceScale(prices);
    if (priceBase.current !== base) {
      series.applyOptions({ priceFormat: { type: 'custom', formatter: formatChartPrice, minMove: 1 / base, base } });
      priceBase.current = base;
      publish.current();
    }
  }, [candles, levels]);

  useEffect(() => {
    const series = seriesRef.current;
    if (series === null || !openPreview) return;
    series.applyOptions({ priceLineVisible: false, lastValueVisible: false });
    return () => {
      if (seriesRef.current === series) {
        series.applyOptions({ priceLineVisible: true, lastValueVisible: true, autoscaleInfoProvider: undefined });
      }
    };
  }, [openPreview]);

  useEffect(() => {
    const series = seriesRef.current;
    if (series === null || !openPreview) return;
    const prices = levels.map(({ price }) => price).filter((price) => Number.isFinite(price) && price > 0);
    const minLevel = Math.min(...prices);
    const maxLevel = Math.max(...prices);
    const autoscaleInfoProvider: AutoscaleInfoProvider = (original) => {
      const info = original();
      if (!allLevels.current || !info?.priceRange || prices.length === 0) return info;
      return {
        ...info,
        priceRange: {
          minValue: Math.min(info.priceRange.minValue, minLevel),
          maxValue: Math.max(info.priceRange.maxValue, maxLevel),
        },
      };
    };
    series.applyOptions({ autoscaleInfoProvider });

    // Пересчитываем действующий автомасштаб и сохраняем пользовательский диапазон.
    const scale = chartRef.current?.priceScale('right');
    if (scale?.options().autoScale) scale.setAutoScale(true);
    publish.current();
  }, [levels, openPreview]);

  useEffect(() => {
    const series = seriesRef.current;
    const chart = chartRef.current;
    if (series === null || chart === null) {
      return;
    }

    const sameKey = key.current === dataKey;
    const previous = sameKey && manualTime.current ? readView(chart).time : null;
    key.current = dataKey;
    revision.current += 1;
    candleCount.current = candles.length;
    series.setData([...candles]);
    if (!sameKey) {
      allLevels.current = false;
      manualTime.current = false;
      chart.priceScale('right').setAutoScale(true);
    }
    const first = candles[0]?.time;
    const last = candles.at(-1)?.time;
    if (previous && first !== undefined && last !== undefined && previous.to >= first && previous.from <= last) {
      chart.timeScale().setVisibleRange({
        from: Math.max(first, previous.from) as UTCTimestamp,
        to: Math.min(last, previous.to) as UTCTimestamp,
      });
    } else {
      chart.timeScale().fitContent();
    }
    publish.current();
    if (!sameKey) {
      const reset = requestAnimationFrame(() => {
        setShowAll(false);
        setUndo(null);
        setAnnouncement('');
        setTimeError('');
        setPriceError('');
      });
      return () => cancelAnimationFrame(reset);
    }
  }, [candles, dataKey]);

  useEffect(() => {
    const series = seriesRef.current;
    if (series === null) {
      return;
    }

    const lines = levels.map((level) =>
      series.createPriceLine({
        price: level.price,
        color: level.color,
        lineWidth: 1,
        lineStyle: level.dashed ? LineStyle.Dashed : LineStyle.Solid,
        axisLabelVisible: true,
        axisLabelTextColor: '#000000',
        title: level.title,
      }),
    );

    return () => {
      // После unmount chart уже удалён вместе с серией: удалять её линии не требуется.
      if (seriesRef.current === series) {
        for (const line of lines) {
          series.removePriceLine(line);
        }
      }
    };
  }, [levels]);

  function changeTime(direction: TimeDirection) {
    const chart = chartRef.current;
    if (!chart || !changeTimeRange(chart, candles.length, direction)) return;
    if (openPreview) discardGesture.current();
    manualTime.current = true;
    publish.current(true);
  }

  function zoomPrice(factor: number) {
    if (!candles.length) return;
    const scale = chartRef.current?.priceScale('right');
    const range = scale?.getVisibleRange();
    if (!scale || !range) return;
    const center = range.from + (range.to - range.from) / 2;
    const half = (range.to - range.from) * factor / 2;
    const from = center - half;
    const to = center + half;
    if (!Number.isFinite(from) || !Number.isFinite(to) || to <= from) return;
    discardGesture.current();
    scale.setVisibleRange({ from, to });
    publish.current(true);
  }

  function handleChartKeys(event: KeyboardEvent<HTMLDivElement>) {
    if (event.target !== event.currentTarget || event.ctrlKey || event.metaKey || event.altKey) return;
    switch (event.key) {
      case 'ArrowLeft': changeTime('back'); break;
      case 'ArrowRight': changeTime('forward'); break;
      case '+': case '=': changeTime('in'); break;
      case '-': case '−': changeTime('out'); break;
      case 'ArrowUp': zoomPrice(.8); break;
      case 'ArrowDown': zoomPrice(1.25); break;
      case '0': if (candles.length) resetLevelMode.current(false); break;
      default: return;
    }
    event.preventDefault();
  }

  function applyUndo() {
    const chart = chartRef.current;
    if (!chart || !undo) return;
    discardGesture.current();
    allLevels.current = undo.allLevels;
    setShowAll(undo.allLevels);
    restoreView(chart, undo, revision.current);
    manualTime.current = undo.manualTime;
    setUndo(null);
    publish.current(true);
  }

  function setRange(event: FormEvent<HTMLFormElement>, kind: 'time' | 'price') {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const parse = (name: string) => {
      const text = String(data.get(name) ?? '').trim();
      if (!text) return NaN;
      return kind === 'time' ? Date.parse(text + 'Z') / 1000 : Number(text.replace(',', '.'));
    };
    const from = parse('from');
    const to = parse('to');
    const chart = chartRef.current;
    if (!chart) return;
    if (kind === 'time') {
      const first = candles[0]?.time;
      const last = candles.at(-1)?.time;
      if (!Number.isFinite(from) || !Number.isFinite(to) || from >= to || first === undefined || last === undefined || from < first || to > last) {
        setTimeError('Укажите начало и конец по UTC внутри периода загруженных свечей. Конец должен быть позже начала.');
        return;
      }
      setTimeError('');
      chart.timeScale().setVisibleRange({ from: from as UTCTimestamp, to: to as UTCTimestamp });
      manualTime.current = true;
    } else {
      if (!Number.isFinite(from) || !Number.isFinite(to) || from < 0 || from >= to) {
        setPriceError('Введите две цены. Минимальная цена должна быть неотрицательной и меньше максимальной.');
        return;
      }
      setPriceError('');
      chart.priceScale('right').setVisibleRange({ from, to });
    }
    publish.current(true);
  }

  const atStart = !view?.time || view.time.from <= (candles[0]?.time ?? Infinity);
  const atEnd = !view?.time || view.time.to >= (candles.at(-1)?.time ?? -Infinity);
  return (
    <>
      <div ref={containerRef} className="position-chart" role="group" aria-label={label}
        tabIndex={openPreview ? 0 : undefined} onKeyDown={openPreview ? handleChartKeys : undefined} />
      {openPreview && (
        <div className="open-position-chart-toolbar">
          <button type="button" className="button button-secondary" disabled={!candles.length || !levels.length}
            aria-pressed={showAll} onClick={() => resetLevelMode.current(!allLevels.current)}>
            {showAll ? 'Вернуться к свечам' : 'Показать все уровни'}
          </button>
          <button type="button" className="button button-secondary" aria-expanded={help}
            aria-controls={id + '-chart-help'} onClick={() => setHelp(value => !value)}>Управление графиком</button>
          <div id={id + '-chart-help'} hidden={!help} className="open-position-chart-help">
            <p>Перетащите график или используйте ← / → для сдвига. Колесо, два пальца или + / − меняют масштаб времени.</p>
            <p>Перетащите правую шкалу или используйте ↑ / ↓ для масштаба цены. Двойной клик по шкале или 0 сбрасывает масштаб цены.</p>
            <div className="open-position-chart-toolbar">
              <button type="button" className="button button-secondary" disabled={atStart} onClick={() => changeTime('back')}>Раньше</button>
              <button type="button" className="button button-secondary" disabled={atEnd} onClick={() => changeTime('forward')}>Позже</button>
              <button type="button" className="button button-secondary" disabled={candles.length < 2} onClick={() => changeTime('in')}>Увеличить масштаб времени</button>
              <button type="button" className="button button-secondary" disabled={candles.length < 2} onClick={() => changeTime('out')}>Уменьшить масштаб времени</button>
              <button type="button" className="button button-secondary" disabled={!view?.price} onClick={() => zoomPrice(.8)}>Увеличить масштаб цены</button>
              <button type="button" className="button button-secondary" disabled={!view?.price} onClick={() => zoomPrice(1.25)}>Уменьшить масштаб цены</button>
              <button type="button" className="button button-secondary" disabled={!view?.price} onClick={() => resetLevelMode.current(false)}>Сбросить масштаб цены</button>
              <button type="button" className="button button-secondary" disabled={!undo} onClick={applyUndo}>Отменить изменение вида</button>
            </div>
          </div>
        </div>
      )}
      {openPreview && levels.length > 0 && (
        <ul className="position-chart-levels" role="list" aria-label="Ценовые уровни">
          {levels.map(({ kind, title, price, color }) => (
            <li key={kind}>
              <span className="position-chart-level-color" style={{ backgroundColor: color }} aria-hidden="true" />
              <span>{title}</span>
              <strong>{formatChartPrice(price)}</strong>
            </li>
          ))}
        </ul>
      )}
      <p className="muted chart-attribution">
        <a href="https://www.tradingview.com/">Графики TradingView</a>{' '}
        <span lang="en">TradingView Lightweight Charts™ · Copyright © 2025 TradingView, Inc.</span>
      </p>
      {!openPreview && <details className="chart-controls">
        <summary>Вид графика</summary>
        <p>{viewDescription(view)}</p>
        {candles.length < 2 && <p>Для прокрутки и масштаба нужны как минимум две свечи.</p>}
        {candles.length >= 2 && (atStart || atEnd) && <p>Достигнута {atStart && atEnd ? 'граница с обеих сторон' : atStart ? 'начальная граница' : 'конечная граница'} загруженных данных.</p>}
        <div className="form-actions">
          <button type="button" className="button button-secondary" disabled={atStart} onClick={() => changeTime('back')}>Раньше</button>
          <button type="button" className="button button-secondary" disabled={atEnd} onClick={() => changeTime('forward')}>Позже</button>
          <button type="button" className="button button-secondary" disabled={candles.length < 2} onClick={() => changeTime('in')}>Увеличить масштаб времени</button>
          <button type="button" className="button button-secondary" disabled={atStart && atEnd} onClick={() => changeTime('out')}>Уменьшить масштаб времени</button>
          <button type="button" className="button button-secondary" disabled={!view?.time} onClick={() => {
            chartRef.current?.timeScale().fitContent();
            manualTime.current = false;
            publish.current(true);
          }}>Показать все свечи</button>
        </div>
        <form key={`${dataKey}-time`} className="chart-range" onSubmit={(event) => setRange(event, 'time')}>
          <label className="field">Начало диапазона (UTC)
            <input name="from" type="datetime-local" step="60" aria-invalid={!!timeError} aria-describedby={timeError ? `${id}-time` : undefined} onChange={() => setTimeError('')} />
          </label>
          <label className="field">Конец диапазона (UTC)
            <input name="to" type="datetime-local" step="60" aria-invalid={!!timeError} aria-describedby={timeError ? `${id}-time` : undefined} onChange={() => setTimeError('')} />
          </label>
          {timeError && <p id={`${id}-time`} role="alert">{timeError}</p>}
          <button className="button button-secondary" disabled={candles.length < 2}>Установить диапазон времени</button>
        </form>
        <form key={`${dataKey}-price`} className="chart-range" onSubmit={(event) => setRange(event, 'price')}>
          <p>Цена в единицах шкалы графика. Допускается запятая или точка.</p>
          <label className="field">Минимальная цена
            <input name="from" inputMode="decimal" aria-invalid={!!priceError} aria-describedby={priceError ? `${id}-price` : undefined} onChange={() => setPriceError('')} />
          </label>
          <label className="field">Максимальная цена
            <input name="to" inputMode="decimal" aria-invalid={!!priceError} aria-describedby={priceError ? `${id}-price` : undefined} onChange={() => setPriceError('')} />
          </label>
          {priceError && <p id={`${id}-price`} role="alert">{priceError}</p>}
          <button className="button button-secondary" disabled={!view?.price}>Установить диапазон цен</button>
        </form>
        <div className="form-actions">
          <button type="button" className="button button-secondary" aria-pressed={view?.auto ?? true} onClick={() => {
            chartRef.current?.priceScale('right').setAutoScale(true);
            publish.current(true);
          }}>Автомасштаб цен</button>
          <button type="button" className="button button-secondary" disabled={!undo} onClick={() => {
            if (!undo || !chartRef.current) return;
            restoreView(chartRef.current, undo, revision.current);
            manualTime.current = undo.manualTime;
            setUndo(null);
            publish.current(true);
          }}>Отменить изменение вида</button>
        </div>
      </details>}
      <p className="sr-only chart-view-status" role="status">{announcement}</p>
    </>
  );
}
