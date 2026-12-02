import { useRef } from 'react';
import { OpenPositionMarketChartControls } from '../../../src/position/OpenPositionMarketChartControls';
import { createRoot } from 'react-dom/client';
import { PositionChart } from '../../../src/position/PositionChart';

const preview = new URLSearchParams(window.location.search).has('preview');
const candles = Array.from({ length: 150 }, (_, index) => ({
  time: 1_700_000_000 + index * 3600,
  open: preview ? .935 + Math.sin(index / 7) * .005 : 60000,
  high: preview ? .945 : 60100,
  low: preview ? .925 : 59900,
  close: preview ? .936 + Math.sin(index / 7) * .005 : 60050,
}));

const levels = preview ? [
  { kind: 'liquidation', title: 'Ликвидация', price: 139.78232036, color: '#fb923c', dashed: false },
  { kind: 'takeProfit', title: 'Take Profit', price: .15, color: '#4ade80', dashed: true },
] : [];

function Fixture() {
  const layout = useRef(null);
  const chart = <PositionChart candles={candles} levels={levels} dataKey="btc:1h" label="График позиции"
    presentation={preview ? 'open-preview' : undefined} layout={preview ? layout : undefined} />;
  return preview ? (
    <OpenPositionMarketChartControls active titleId="test-chart" positionId="btc"
      heading={<h2 id="test-chart">График</h2>} intervals={null} facts={null} data={null}
      preserveView={() => layout.current?.capture()} restoreView={() => layout.current?.restore()}>
      {chart}
    </OpenPositionMarketChartControls>
  ) : chart;
}

createRoot(document.getElementById('root')).render(<Fixture />);
