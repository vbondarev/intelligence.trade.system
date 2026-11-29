import { createRoot } from 'react-dom/client';
import { PositionChart } from '../../../src/position/PositionChart';

const candles = Array.from({ length: 150 }, (_, index) => ({
  time: 1_700_000_000 + index * 3600,
  open: 60000,
  high: 60100,
  low: 59900,
  close: 60050,
}));

createRoot(document.getElementById('root')).render(
  <PositionChart candles={candles} levels={[]} dataKey="btc:1h" label="График позиции" />,
);
