import { useLayoutEffect, useRef, useState, type CSSProperties } from 'react';
import { MISSING_VALUE } from '../portfolio/portfolioFormatting';
import { OpenPositionAmount } from './OpenPositionAmount';
import { MARKET_TREND_LABELS, formatPercent, formatPrice, formatScore } from './positionFormatting';
import type { MarketTimeframe } from './positionTypes';
import { isPositive, levelScale, placeLevelLabels, priceRows, type PriceRow } from './openPositionLevelMap';

function IndicatorQuality({ reliable, fallback }: { reliable: boolean; fallback: boolean }) {
  if (!reliable) return <span className="indicator-flag"> (ненадёжно)</span>;
  return fallback ? <span className="indicator-flag"> (резервный расчёт)</span> : null;
}

export function Indicator({ value, reliable, fallback = false }: { value: string; reliable: boolean; fallback?: boolean }) {
  if (value === MISSING_VALUE) return <>{value}</>;
  return (
    <>
      {value}
      <IndicatorQuality reliable={reliable} fallback={fallback} />
    </>
  );
}

type Timeframe = { label: string; timeframe: MarketTimeframe };


function isNonnegative(value: number | null): value is number {
  return value !== null && Number.isFinite(value) && value >= 0;
}

function OpenPositionPriceLevelMap({ timeframe, last, scale, priceUnit }: {
  timeframe: MarketTimeframe; last: number; scale: number; priceUnit?: string | null;
}) {
  const labels = useRef(new Map<string, HTMLSpanElement>());
  const [heights, setHeights] = useState<Record<string, number>>({});
  const rows = priceRows(timeframe, last);
  const mapped = isPositive(last) ? rows.filter((row) => isPositive(row.price)).sort((a, b) => b.price! - a.price!) : [];
  const listKey = mapped.map(({ id }) => id).join(':');
  useLayoutEffect(() => {
    if (!listKey) return;
    const elements = [...labels.current.entries()];
    const measure = () => {
      const next = Object.fromEntries(elements.map(([id, element]) => [id, element.getBoundingClientRect().height]));
      setHeights((previous) => elements.every(([id]) => previous[id] === next[id]) ? previous : next);
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    elements.forEach(([, element]) => observer.observe(element));
    return () => observer.disconnect();
  }, [listKey]);

  const offsets = mapped.map(({ price }) => (1 - price! / last) * 100 * scale);
  const geometry = placeLevelLabels(offsets, mapped.map(({ id }) => heights[id] ?? 28), mapped.findIndex(({ id }) => id === 'last'));
  const values = ({ label, price }: PriceRow) => (
    <>
      <span>{label}</span>
      <strong><OpenPositionAmount value={formatPrice(isPositive(price) ? price : null)} unit={priceUnit} /></strong>
    </>
  );
  const textRows = mapped.length ? rows.filter(({ price }) => !isPositive(price)) : rows;
  return (
    <div className="open-position-level-map">
      {mapped.length > 0 && (
        <ul className="open-position-level-plot" role="list" style={{ height: geometry.height }}>
          {geometry.labels.map(({ mark, label }, index) => {
            const row = mapped[index]!;
            return (
              <li key={row.id} className={row.style} style={{ '--level-mark': `${mark}px`, '--level-label': `${label}px` } as CSSProperties}>
                <span className="open-position-level-mark" aria-hidden="true" />
                {Math.abs(mark - label) > .1 && <span className="open-position-level-connector" aria-hidden="true" />}
                <span className="open-position-level-label" ref={(element) => {
                  if (element) labels.current.set(row.id, element);
                  else labels.current.delete(row.id);
                }}>{values(row)}</span>
              </li>
            );
          })}
        </ul>
      )}
      {textRows.length > 0 && (
        <ul className="open-position-level-missing" role="list">
          {textRows.map((row) => <li key={row.id}>{values(row)}</li>)}
        </ul>
      )}
    </div>
  );
}

function IndicatorScale({ value, ticks = [], fill = false }: { value: number | null; ticks?: readonly number[]; fill?: boolean }) {
  return (
    <span className="open-position-indicator-scale" aria-hidden="true">
      {ticks.map((tick) => <span key={tick} className="open-position-indicator-tick" style={{ left: `${tick}%` }} />)}
      {value !== null && <span className={fill ? 'open-position-scale-fill' : 'open-position-scale-marker'}
        style={fill ? { width: `${value}%` } : { left: `${value}%` }} />}
    </span>
  );
}

const ratio = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export function OpenPositionTrends({ timeframes, lastPrice, priceUnit }: {
  timeframes: readonly Timeframe[]; lastPrice: number; priceUnit?: string | null;
}) {
  const scale = levelScale(timeframes.map(({ timeframe }) => timeframe), lastPrice);
  const maxVolume = Math.max(2, Math.ceil(Math.max(0, ...timeframes.map(({ timeframe }) =>
    isNonnegative(timeframe.volumeRatio) ? timeframe.volumeRatio : 0)) * 2) / 2);
  return (
    <div className="open-position-trends">
      <div className="timeframe-grid">
        {timeframes.map(({ label, timeframe }) => {
          const { trendStrength, rsi14, atr14, volumeRatio } = timeframe;
          const strength = Number.isFinite(trendStrength) ? Math.round(Math.min(1, Math.max(0, trendStrength)) * 100) : null;
          const rsi = isNonnegative(rsi14) && rsi14 <= 100 ? rsi14 : null;
          const atr = isNonnegative(atr14) ? atr14 : null;
          const atrPercent = atr !== null && isPositive(timeframe.lastCandle.close) ? atr / timeframe.lastCandle.close * 100 : null;
          const volume = isNonnegative(volumeRatio) ? volumeRatio : null;
          return (
            <div className="timeframe-card" key={label}>
              <h4 className="timeframe-title">{label}</h4>
              <dl className="open-position-trend-metrics">
                <div><dt>Тренд</dt><dd><Indicator value={MARKET_TREND_LABELS[timeframe.trend]} reliable={timeframe.emaIsReliable} fallback={timeframe.emaHasFallback} /></dd></div>
                <div><dt>Сила тренда</dt><dd>{strength === null ? MISSING_VALUE : `${strength}/100`}<IndicatorScale value={strength} fill /></dd></div>
                <div><dt>RSI (14)</dt><dd><Indicator value={formatScore(rsi)} reliable={timeframe.rsi14IsReliable} />
                  <IndicatorScale value={rsi} ticks={[30, 70]} /><span className="open-position-scale-labels" aria-hidden="true"><span>30</span><span>70</span></span>
                </dd></div>
                <div><dt>ATR (14)</dt><dd><Indicator value={formatPercent(atrPercent)} reliable={timeframe.atrIsReliable} fallback={timeframe.atrIsFallback} />
                  {atr !== null && <span className="open-position-atr-absolute">
                    <OpenPositionAmount value={formatPrice(atr)} unit={priceUnit} />
                    {atrPercent === null && <IndicatorQuality reliable={timeframe.atrIsReliable} fallback={timeframe.atrIsFallback} />}
                  </span>}
                </dd></div>
                <div><dt>Относительный объём</dt><dd><Indicator value={volume === null ? MISSING_VALUE : `${ratio.format(volume)}×`} reliable={timeframe.volumeRatioIsReliable} fallback={timeframe.volumeRatioIsFallback} />
                  <IndicatorScale value={volume === null ? null : 100 * volume / maxVolume} ticks={[100 / maxVolume]} />
                  <span aria-hidden="true" className="open-position-scale-baseline" style={{ left: `${100 / maxVolume}%` }}>1,00×</span>
                </dd></div>
              </dl>
              <OpenPositionPriceLevelMap timeframe={timeframe} last={lastPrice} scale={scale} priceUnit={priceUnit} />
            </div>
          );
        })}
      </div>
    </div>
  );
}
