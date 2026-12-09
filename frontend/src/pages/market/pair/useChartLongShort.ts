import { getPairChartLongShort } from '@/api/market';

import { marketRefreshMs } from '../MarketPage';
import { useChartPages } from './useChartPages';

/**
 * The long/short ratio of the pages of the chart of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов по
 * свечам»): the first page, asked again with the page every 15 seconds — the server keeps it a minute —, and the earlier
 * pages with the same ends as their candles (spec pair-indicators «Ранние страницы»), only while the panel is on, as
 * `useChartPages` reads them: what a first page read again no longer has stays (review of group 7, a fix of the hook of
 * group 6). `read` once every page answered; a failed one is told, asked again by the next renewal of the page and at once
 * by `retry` («Панель без данных»).
 */
export function useChartLongShort({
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
  const { items, read, error, retry } = useChartPages({
    name: 'pair-chart-long-short',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: marketRefreshMs,
    read: async (before) => {
      const page = await getPairChartLongShort(symbol, timeframe, before);
      return { loading: page.loading, items: page.points };
    },
  });
  return { points: items, read, error, retry };
}
