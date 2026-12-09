import { getPairChartFundingRate } from '@/api/market';

import { marketRefreshMs } from '../MarketPage';
import { useChartPages } from './useChartPages';

/**
 * The predicted funding rate of the pages of the chart of a pair (change redesign-pair-page, spec pair-indicators
 * «Прогнозная ставка фандинга»): the first page with the current candle, asked again with the page every 15 seconds — the
 * server keeps it a minute —, and the earlier pages, as `useChartPages` reads them: what a first page read again no
 * longer has stays.
 */
export function useChartFundingRate({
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
    name: 'pair-chart-funding-rate',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: marketRefreshMs,
    read: async (before) => {
      const page = await getPairChartFundingRate(symbol, timeframe, before);
      return { loading: page.loading, items: page.points };
    },
  });
  return { points: items, error, retry };
}
