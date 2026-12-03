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
type ScaleLabel = { at: number; text: string };
const RSI_LABELS: readonly ScaleLabel[] = [0, 30, 70, 100].map((at) => ({ at, text: String(at) }));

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
      <strong className="open-position-level-value">{formatPrice(isPositive(price) ? price : null)}</strong>
      <span className="open-position-level-name">{label}</span>
    </>
  );
  const textRows = mapped.length ? rows.filter(({ price }) => !isPositive(price)) : rows;
  return (
    <div className="open-position-level-map">
      <h5 className="open-position-level-title">
        Уровни{priceUnit && <> <span aria-hidden="true">·</span> <span className="open-position-unit">{priceUnit}</span></>}
      </h5>
      {mapped.length > 0 && (
        <div className="open-position-level-plot">
          <span className="open-position-level-axis" aria-hidden="true" />
          <ul role="list" style={{ height: geometry.height }}>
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
        </div>
      )}
      {textRows.length > 0 && (
        <ul className="open-position-level-missing" role="list">
          {textRows.map((row) => <li key={row.id}>{values(row)}</li>)}
        </ul>
      )}
    </div>
  );
}

function IndicatorScale({ value, labels = [], fill = false }: { value: number | null; labels?: readonly ScaleLabel[]; fill?: boolean }) {
  const staggered = labels.length === 3 && (labels[1]?.at ?? 100) < 25;
  return (
    <dd className="open-position-trend-scale" aria-hidden="true">
      <span className="open-position-indicator-scale">
        {labels.map(({ at }) => at > 0 && at < 100 && <span key={at} className="open-position-indicator-tick" style={{ left: `${at}%` }} />)}
        {value !== null && <span className={fill ? 'open-position-scale-fill' : 'open-position-scale-marker'}
          style={fill ? { width: `${value}%` } : { left: `${value}%` }} />}
      </span>
      {labels.length > 0 && (
        <span className={`open-position-scale-labels${staggered ? ' open-position-scale-labels-offset' : ''}`}>
          {labels.map(({ at, text }) => <span key={at} style={{ left: `${at}%` }}>{text}</span>)}
        </span>
      )}
    </dd>
  );
}

const ratio = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export function OpenPositionTrends({ timeframes, lastPrice, priceUnit }: {
  timeframes: readonly Timeframe[]; lastPrice: number; priceUnit?: string | null;
}) {
  const scale = levelScale(timeframes.map(({ timeframe }) => timeframe), lastPrice);
  const maxVolume = Math.max(2, Math.ceil(Math.max(0, ...timeframes.map(({ timeframe }) =>
    isNonnegative(timeframe.volumeRatio) ? timeframe.volumeRatio : 0)) * 2) / 2);
  const volumeLabels = [{ at: 0, text: '0×' }, { at: 100 / maxVolume, text: '1,00×' }, { at: 100, text: `${ratio.format(maxVolume)}×` }];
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
                <div className="open-position-trend-row open-position-trend-direction">
                  <dt>Тренд</dt>
                  <dd>
                    <span><Indicator value={MARKET_TREND_LABELS[timeframe.trend]} reliable={timeframe.emaIsReliable} fallback={timeframe.emaHasFallback} /></span>
                    {' '}<span aria-hidden="true">·</span>{' '}
                    <span className="open-position-trend-score" role="group" aria-label="Сила тренда">
                      <span>{strength === null ? MISSING_VALUE : `${strength}/100`}</span>
                    </span>
                  </dd>
                  <IndicatorScale value={strength} fill />
                </div>
                <div className="open-position-trend-row">
                  <dt>RSI (14)</dt><dd><Indicator value={formatScore(rsi)} reliable={timeframe.rsi14IsReliable} /></dd>
                  <IndicatorScale value={rsi} labels={RSI_LABELS} />
                </div>
                <div className="open-position-trend-row"><dt>ATR (14)</dt><dd>
                  <strong><Indicator value={formatPercent(atrPercent)} reliable={timeframe.atrIsReliable} fallback={timeframe.atrIsFallback} /></strong>
                  {atr !== null && <span className="open-position-atr-absolute">
                    <OpenPositionAmount value={formatPrice(atr)} unit={priceUnit} />
                    {atrPercent === null && <IndicatorQuality reliable={timeframe.atrIsReliable} fallback={timeframe.atrIsFallback} />}
                  </span>}
                </dd></div>
                <div className="open-position-trend-row">
                  <dt>Относительный объём</dt><dd><Indicator value={volume === null ? MISSING_VALUE : `${ratio.format(volume)}×`} reliable={timeframe.volumeRatioIsReliable} fallback={timeframe.volumeRatioIsFallback} /></dd>
                  <IndicatorScale value={volume === null ? null : 100 * volume / maxVolume} labels={volumeLabels} />
                </div>
              </dl>
              <OpenPositionPriceLevelMap timeframe={timeframe} last={lastPrice} scale={scale} priceUnit={priceUnit} />
            </div>
          );
        })}
      </div>
    </div>
  );
}
