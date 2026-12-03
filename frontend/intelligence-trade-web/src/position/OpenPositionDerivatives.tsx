import { useId } from 'react';
import { formatNumber, MISSING_VALUE } from '../portfolio/portfolioFormatting';
import { OpenPositionAmount } from './OpenPositionAmount';
import { MARKET_REGIME_LABELS, formatPercent, formatPrice, formatScore, formatSignedPercent } from './positionFormatting';
import type { OpenPositionMarketUnits } from './openPositionMarketUnits';
import type { PositionMarket } from './positionTypes';

const clock = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const day = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short' });

function ObservationWindow({ start, end }: { start: string; end: string }) {
  const first = new Date(start);
  const last = new Date(end);
  if (Number.isNaN(first.getTime()) || Number.isNaN(last.getTime())) return MISSING_VALUE;
  const crossesMidnight = day.format(first) !== day.format(last);
  const label = (date: Date) => crossesMidnight ? `${day.format(date)}, ${clock.format(date)}` : clock.format(date);
  return <><time dateTime={start}>{label(first)}</time> – <time dateTime={end}>{label(last)}</time></>;
}

function validFraction(value: number): boolean {
  return Number.isFinite(value) && value >= 0 && value <= 1;
}

function SplitBar({ left, right }: { left: number; right: number }) {
  return (
    <div className="open-position-split-bar" aria-hidden="true">
      <span style={{ width: `${left * 100}%` }} />
      <span style={{ width: `${right * 100}%` }} />
    </div>
  );
}

export function OpenPositionDerivatives({ market, units }: { market: PositionMarket; units?: OpenPositionMarketUnits }) {
  const orderFlowHeading = useId();
  const { derivatives, orderBook, tradeFlow, price, sentiment } = market;
  const { longRatio, shortRatio } = derivatives;
  const knownRatios = validFraction(longRatio) && validFraction(shortRatio) && (longRatio !== 0 || shortRatio !== 0);
  const drawRatios = knownRatios && Math.abs(longRatio + shortRatio - 1) < 0.00001;
  const { buyVolume, sellVolume } = tradeFlow;
  const buy = Number.isFinite(buyVolume) && buyVolume >= 0 ? buyVolume : null;
  const sell = Number.isFinite(sellVolume) && sellVolume >= 0 ? sellVolume : null;
  const total = buy !== null && sell !== null ? buy + sell : 0;
  const buyRatio = buy !== null && total > 0 ? buy / total : null;
  const sellRatio = sell !== null && total > 0 ? sell / total : null;
  const imbalances = [
    [5, orderBook.imbalanceTop5],
    [10, orderBook.imbalanceTop10],
    [20, orderBook.imbalanceTop20],
  ] as const;
  return (
    <div className="open-position-derivatives">
      <div className="open-position-derivatives-grid">
        <section>
          <h4>Деривативы</h4>
          <dl className="value-rows">
            <div><dt>Open Interest</dt><dd>{formatNumber(derivatives.openInterest)}</dd></div>
            <div><dt>Open Interest, стоимость</dt><dd>{formatNumber(derivatives.openInterestValue)}</dd></div>
            <div><dt>Изменение OI 1h</dt><dd>{formatSignedPercent(derivatives.openInterestChange1hPct)}</dd></div>
            <div><dt>Изменение OI 4h</dt><dd>{formatSignedPercent(derivatives.openInterestChange4hPct)}</dd></div>
            <div><dt>Премия к индексу</dt><dd>{formatPercent(derivatives.premiumVsIndexPct)}</dd></div>
          </dl>
          <div className="open-position-ratio">
            <h5>Long / Short</h5>
            {knownRatios ? (
              <>
                <div className="open-position-ratio-labels"><span>Long <strong>{formatPercent(longRatio * 100)}</strong></span><span>Short <strong>{formatPercent(shortRatio * 100)}</strong></span></div>
                {drawRatios && <SplitBar left={longRatio} right={shortRatio} />}
              </>
            ) : <p className="muted">Нет данных</p>}
          </div>
        </section>
        <section aria-labelledby={orderFlowHeading}>
          <h4 id={orderFlowHeading}>Стакан и сделки</h4>
          <dl className="open-position-best-quotes" aria-label="Лучшие котировки и спред">
            <div><dt>Best Bid</dt><dd><OpenPositionAmount value={formatPrice(orderBook.bestBidPrice)} unit={units?.price} /></dd></div>
            <div><dt>Best Ask</dt><dd><OpenPositionAmount value={formatPrice(orderBook.bestAskPrice)} unit={units?.price} /></dd></div>
            <div><dt>Спред</dt><dd>{formatPercent(price.spreadPct)}</dd></div>
          </dl>
          <dl className="value-rows">
            <div><dt>Режим рынка</dt><dd>{MARKET_REGIME_LABELS[sentiment.marketRegime]}</dd></div>
          </dl>
          <h5>Дисбаланс стакана</h5>
          <div className="open-position-ratio-labels" aria-hidden="true"><span>Ask</span><span>Bid</span></div>
          <dl className="open-position-imbalance">
            {imbalances.map(([depth, value]) => {
              const valid = Number.isFinite(value) && value >= -1 && value <= 1;
              return (
                <div key={depth}>
                  <dt>Top {depth}</dt>
                  <dd>
                    <span className="open-position-imbalance-track" aria-hidden="true">
                      {valid && <span className="open-position-imbalance-marker" style={{ left: `${(value + 1) * 50}%` }} />}
                    </span>
                    <span>{formatScore(valid ? value : null)}</span>
                  </dd>
                </div>
              );
            })}
          </dl>
          <div className="open-position-trade-flow">
            <h5>Поток сделок</h5>
            <dl className="open-position-flow-sides">
              <div><dt>Taker Buy</dt><dd><OpenPositionAmount value={formatNumber(buy)} unit={units?.size} /></dd>{buyRatio !== null && <dd>{formatPercent(buyRatio * 100)}</dd>}</div>
              <div><dt>Taker Sell</dt><dd><OpenPositionAmount value={formatNumber(sell)} unit={units?.size} /></dd>{sellRatio !== null && <dd>{formatPercent(sellRatio * 100)}</dd>}</div>
            </dl>
            {buyRatio !== null && sellRatio !== null && <SplitBar left={buyRatio} right={sellRatio} />}
            <dl className="value-rows">
              <div><dt>Сделки</dt><dd>{formatNumber(Number.isFinite(tradeFlow.totalTrades) ? tradeFlow.totalTrades : null)}</dd></div>
              <div><dt>Дельта потока</dt><dd>{formatSignedPercent(tradeFlow.deltaPct)}</dd></div>
              <div><dt>Окно наблюдения</dt><dd><ObservationWindow start={tradeFlow.windowStart} end={tradeFlow.windowEnd} /></dd></div>
            </dl>
          </div>
        </section>
      </div>
    </div>
  );
}
