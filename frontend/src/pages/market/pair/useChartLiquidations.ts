import { getPairChartLiquidations } from '@/api/market';

import { useChartPages } from './useChartPages';

/**
 * How often the first page is asked again (spec pair-liquidations «Ликвидации по свечам», scenario «Текущая свеча»): the
 * answer is kept 10 seconds on the server (design.md, decision 6), so asked every 5 seconds the bar of the current candle
 * grows not later than 15 seconds after a liquidation.
 */
export const currentRefreshMs = 5_000;

/**
 * The liquidations of the pages of the chart of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации по
 * свечам»): the first page with the current candle, asked again every 5 seconds, and the earlier pages, as
 * `useChartPages` reads them — what a first page read again no longer has stays.
 */
export function useChartLiquidations({
  symbol,
  timeframe,
  ends,
  enabled,
}: {
  readonly symbol: string;
  readonly timeframe: string;
  readonly ends: readonly number[];
  readonly enabled: boolean;
}) {
  const { items, error, retry } = useChartPages({
    name: 'pair-chart-liquidations',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: currentRefreshMs,
    read: async (before) => {
      const page = await getPairChartLiquidations(symbol, timeframe, before);
      return { loading: page.loading, items: page.candles };
    },
  });
  return { candles: items, error, retry };
}
