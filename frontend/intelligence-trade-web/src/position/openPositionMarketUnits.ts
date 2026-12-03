import type { PositionDetails } from './positionTypes';
import { openPositionQuoteAsset } from './positionFormatting';

export function openPositionMarketUnits(position: PositionDetails, exchange: string | null) {
  const price = openPositionQuoteAsset(position, exchange);
  if (exchange !== 'Bybit') return { price, size: null, volume: null, turnover: null };
  if (position.marketCategory === 'inverse') {
    return { price, size: 'контр.', volume: 'USD', turnover: position.settlementAsset || null };
  }
  const symbol = position.symbol.replace(/-\d{2}[A-Z]{3}\d{2}$/, '');
  const base = price && symbol.endsWith(price) ? symbol.slice(0, -price.length)
    : price === 'USDC' && symbol.endsWith('PERP') ? symbol.slice(0, -4)
    : null;
  const asset = base && /^[A-Z0-9]+$/.test(base) ? base : null;
  return { price, size: asset, volume: asset, turnover: price };
}

export type OpenPositionMarketUnits = ReturnType<typeof openPositionMarketUnits>;
