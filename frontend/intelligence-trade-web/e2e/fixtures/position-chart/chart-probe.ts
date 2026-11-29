import { createChart as createRealChart, type LogicalRange, type Time } from 'lightweight-charts';

export * from 'lightweight-charts';

export type ChartReading = {
  time: { from: Time; to: Time } | null;
  logical: LogicalRange | null;
  price: { from: number; to: number } | null;
  auto: boolean;
};

declare global {
  interface Window {
    readPositionChart?: () => ChartReading;
  }
}

export const createChart: typeof createRealChart = (container, options) => {
  const chart = createRealChart(container, options);
  Object.defineProperty(window, 'readPositionChart', {
    value: (): ChartReading => {
      const time = chart.timeScale();
      const price = chart.priceScale('right');
      return {
        time: time.getVisibleRange(),
        logical: time.getVisibleLogicalRange(),
        price: price.getVisibleRange(),
        auto: price.options().autoScale,
      };
    },
  });
  return chart;
};
