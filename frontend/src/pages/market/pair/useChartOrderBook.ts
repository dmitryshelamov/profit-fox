import { getPairChartOrderBook } from '@/api/market';

import { currentRefreshMs } from './useChartLiquidations';
import { useChartPages } from './useChartPages';

/** The panels of the book (change add-pair-order-book, design.md, decision 10): one read serves the four. */
export const bookPanelIds: readonly string[] = [
  'book-depth',
  'book-imbalance',
  'book-spread',
  'book-slippage',
];

/**
 * How often the first page of `1d` is asked again (owner's decision 2026-12-12): the server keeps it a minute, as it sums
 * the minutes of the book since the start of the collection.
 */
export const dayFirstPageRefreshMs = 60_000;

/**
 * The book of the pages of the chart of a pair (change add-pair-order-book, spec pair-indicators «Панели глубины и
 * перевеса стакана», «Панели спреда и проскальзывания»): the first page with the current candle from its minutes so far,
 * asked again every 5 seconds — on `1d` every minute —, and the earlier pages, as `useChartPages` reads them.
 */
export function useChartOrderBook({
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
    name: 'pair-chart-order-book',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: timeframe === '1d' ? dayFirstPageRefreshMs : currentRefreshMs,
    read: async (before) => {
      const page = await getPairChartOrderBook(symbol, timeframe, before);
      return { loading: false, items: page.candles };
    },
  });
  return { candles: items, error, retry };
}
