import { useId } from 'react';
import { formatNumber, formatTimestamp } from '../portfolio/portfolioFormatting';
import { OpenPositionAmount } from './OpenPositionAmount';
import { Indicator, OpenPositionTrends } from './OpenPositionTrends';
import { OpenPositionDerivatives } from './OpenPositionDerivatives';
import type { OpenPositionMarketUnits } from './openPositionMarketUnits';
import {
  MARKET_REGIME_LABELS,
  MARKET_TREND_LABELS,
  formatCompact,
  formatFraction,
  formatFundingRate,
  formatPercent,
  formatPrice,
  formatScore,
  formatSignedFraction,
  formatSignedPercent,
} from './positionFormatting';
import type { MarketTimeframe, PositionMarket } from './positionTypes';

const TIMEFRAMES = [
  { key: 'm15', label: '15m' },
  { key: 'h1', label: '1h' },
  { key: 'h4', label: '4h' },
  { key: 'd1', label: '1d' },
] as const;

function TimeframeCard({ label, timeframe }: { label: string; timeframe: MarketTimeframe }) {
  return (
    <div className="timeframe-card">
      <h4 className="timeframe-title">{label}</h4>
      <dl className="value-rows">
        <div>
          <dt>Тренд</dt>
          <dd>
            <Indicator
              value={MARKET_TREND_LABELS[timeframe.trend]}
              reliable={timeframe.emaIsReliable}
              fallback={timeframe.emaHasFallback}
            />
          </dd>
        </div>
        <div>
          <dt>RSI 14</dt>
          <dd>
            <Indicator value={formatScore(timeframe.rsi14)} reliable={timeframe.rsi14IsReliable} />
          </dd>
        </div>
        <div>
          <dt>ATR 14</dt>
          <dd>
            <Indicator
              value={formatPrice(timeframe.atr14)}
              reliable={timeframe.atrIsReliable}
              fallback={timeframe.atrIsFallback}
            />
          </dd>
        </div>
        <div>
          <dt>Отн. объём</dt>
          <dd>
            <Indicator
              value={formatScore(timeframe.volumeRatio)}
              reliable={timeframe.volumeRatioIsReliable}
              fallback={timeframe.volumeRatioIsFallback}
            />
          </dd>
        </div>
        <div>
          <dt>Поддержка</dt>
          <dd>{formatPrice(timeframe.support1)}</dd>
        </div>
        <div>
          <dt>Сопротивление</dt>
          <dd>{formatPrice(timeframe.resistance1)}</dd>
        </div>
      </dl>
    </div>
  );
}

function signClass(value: number | undefined): string | undefined {
  return value === undefined ? undefined : value > 0 ? 'value-positive' : value < 0 ? 'value-negative' : undefined;
}

export function OpenPositionMarketFacts({ market, units }: { market: PositionMarket | null; units?: OpenPositionMarketUnits }) {
  const price = market?.price;
  const change = price?.price24hChangePct;
  const funding = market?.derivatives.fundingRate;
  const nextFundingTime = market?.derivatives.nextFundingTime;
  return (
    <div className="open-position-market-facts">
      <dl className="overview-preview-metrics">
        <div className="metric market-fact-price">
          <dt>Последняя цена</dt>
          <dd>{price ? <OpenPositionAmount value={formatPrice(price.lastPrice)} unit={units?.price} /> : 'Нет данных'}</dd>
        </div>
        <div className="metric market-fact-change">
          <dt>Изменение за 24 ч</dt>
          <dd className={signClass(change)}>{change === undefined ? 'Нет данных' : formatSignedFraction(change)}</dd>
          {price && <dd className="market-fact-secondary">Диапазон: {formatPrice(price.low24h)} – {formatPrice(price.high24h)}</dd>}
        </div>
        <div className="metric market-fact-volume">
          <dt>Объём за 24 ч</dt>
          <dd>{price ? <OpenPositionAmount value={formatNumber(price.volume24h)} unit={units?.volume} /> : 'Нет данных'}</dd>
          {price && <dd className="market-fact-secondary">Оборот: <OpenPositionAmount value={formatNumber(price.turnover24h)} unit={units?.turnover} /></dd>}
        </div>
        <div className="metric market-fact-funding">
          <dt>Funding Rate</dt>
          <dd className={signClass(funding)}>{funding === undefined ? 'Нет данных' : funding === 0 ? '0,0000 %' : formatFundingRate(funding)}</dd>
          {nextFundingTime && (
            <dd className="muted open-position-next-funding">
              Следующее начисление: <time dateTime={nextFundingTime}>{formatTimestamp(nextFundingTime)}</time>
            </dd>
          )}
        </div>
      </dl>
    </div>
  );
}

/**
 * Публичный рыночный контекст инструмента. Показатели рассчитаны backend и отображаются как
 * есть; момент снимка `capturedAt` не связан с моментом оценки позиции.
 */
export function PositionMarketContext({ market, heading: Heading = 'h2', presentation, units }: {
  market: PositionMarket;
  heading?: 'h2' | 'h3';
  presentation?: 'open-preview';
  units?: OpenPositionMarketUnits;
}) {
  const titleId = useId();
  const openPreview = presentation === 'open-preview';
  const { price, derivatives, orderBook, tradeFlow, sentiment } = market;
  const change = price.price24hChangePct;
  const title = <Heading id={titleId} className="section-title">Рыночный контекст</Heading>;
  const captured = (
    <p className="muted market-captured">
      Снимок рынка: <time dateTime={market.capturedAt}>{formatTimestamp(market.capturedAt)}</time>
    </p>
  );
  const priceMetrics = (
    <>
      <div className="metric">
        <dt>{openPreview ? 'Последняя цена' : 'Цена'}</dt>
        <dd>{formatPrice(price.lastPrice)}</dd>
      </div>
      <div className="metric">
        <dt>{openPreview ? 'Изменение за 24 ч' : 'Изменение 24ч'}</dt>
        <dd className={change > 0 ? 'value-positive' : change < 0 ? 'value-negative' : undefined}>
          {formatSignedFraction(change)}
        </dd>
      </div>
    </>
  );
  const priceRange = (
    <>
      <div className="metric">
        <dt>Минимум 24ч</dt>
        <dd>{formatPrice(price.low24h)}</dd>
      </div>
      <div className="metric">
        <dt>Максимум 24ч</dt>
        <dd>{formatPrice(price.high24h)}</dd>
      </div>
    </>
  );
  const trends = (
    <div className="timeframe-grid">
      {TIMEFRAMES.map(({ key, label }) => (
        <TimeframeCard key={key} label={label} timeframe={market[key]} />
      ))}
    </div>
  );
  const funding = (
    <div className={openPreview ? 'metric' : undefined}>
      <dt>Funding</dt>
      <dd>{formatFundingRate(derivatives.fundingRate)}</dd>
    </div>
  );
  const derivativeMetrics = (
    <>
      {!openPreview && derivatives.nextFundingTime !== null && (
        <div>
          <dt>Следующий funding</dt>
          <dd>
            <time dateTime={derivatives.nextFundingTime}>{formatTimestamp(derivatives.nextFundingTime)}</time>
          </dd>
        </div>
      )}
      <div>
        <dt>Open Interest</dt>
        <dd>{formatCompact(derivatives.openInterest)}</dd>
      </div>
      <div>
        <dt>Open Interest, стоимость</dt>
        <dd>{formatCompact(derivatives.openInterestValue)}</dd>
      </div>
      <div>
        <dt>Изменение OI 1ч / 4ч</dt>
        <dd>
          {formatSignedPercent(derivatives.openInterestChange1hPct)} /{' '}
          {formatSignedPercent(derivatives.openInterestChange4hPct)}
        </dd>
      </div>
    </>
  );
  const extraMetrics = (
    <>
      <div>
        <dt>Спред</dt>
        <dd>{formatPercent(price.spreadPct)}</dd>
      </div>
      <div>
        <dt>Long / Short</dt>
        <dd>
          {formatFraction(derivatives.longRatio)} / {formatFraction(derivatives.shortRatio)}
        </dd>
      </div>
      <div>
        <dt>Премия к индексу</dt>
        <dd>{formatPercent(derivatives.premiumVsIndexPct)}</dd>
      </div>
      <div>
        <dt>Дисбаланс стакана 5 / 10 / 20</dt>
        <dd>
          {formatScore(orderBook.imbalanceTop5)} / {formatScore(orderBook.imbalanceTop10)} /{' '}
          {formatScore(orderBook.imbalanceTop20)}
        </dd>
      </div>
      <div>
        <dt>Поток сделок, дельта</dt>
        <dd>{formatSignedPercent(tradeFlow.deltaPct)}</dd>
      </div>
      <div>
        <dt>Режим рынка</dt>
        <dd>{MARKET_REGIME_LABELS[sentiment.marketRegime]}</dd>
      </div>
    </>
  );
  const additionalLevels = TIMEFRAMES.map(({ key, label }) => (
    <div key={key}>
      <dt>Уровни 2 ({label})</dt>
      <dd>
        {formatPrice(market[key].support2)} / {formatPrice(market[key].resistance2)}
      </dd>
    </div>
  ));

  if (openPreview) {
    return (
      <section className="open-position-market-context" aria-labelledby={titleId}>
        {title}
        <details className="open-position-disclosure">
          <summary>Тренды и индикаторы</summary>
          <OpenPositionTrends priceUnit={units?.price} lastPrice={price.lastPrice} timeframes={TIMEFRAMES.map(({ key, label }) => ({ label, timeframe: market[key] }))} />
        </details>
        <details className="open-position-disclosure">
          <summary>Деривативы и стакан</summary>
          <OpenPositionDerivatives market={market} units={units} />
        </details>
      </section>
    );
  }

  return (
    <section className="panel market-context" aria-labelledby={titleId}>
      {title}
      {captured}
      <dl className="metric-grid">
        {priceMetrics}
        {priceRange}
      </dl>

      <h3 className="subsection-title">Тренды и индикаторы</h3>
      {trends}

      <h3 className="subsection-title">Деривативы</h3>
      <dl className="value-rows">
        {funding}
        {derivativeMetrics}
      </dl>

      <details className="market-extra">
        <summary>Дополнительно</summary>
        <dl className="value-rows">
          {extraMetrics}
          {additionalLevels}
        </dl>
      </details>
    </section>
  );
}
