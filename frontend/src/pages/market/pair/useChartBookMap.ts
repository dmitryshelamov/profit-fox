import { getPairChartBookMap, type MapColumn } from '@/api/market';

import { useChartPages } from './useChartPages';

/** How often the first page of the map is asked again: a candle closes into a new column at most every 5 minutes. */
export const mapRefreshMs = 60_000;

/**
 * The map of the book of the pages of the chart of a pair (change add-pair-order-book, spec pair-indicators «Карта стакана
 * на графике»): a column a closed candle of every page, as far back as the service keeps them; the step of the rows and
 * how many days are kept come with each page, the same for a timeframe.
 */
export function useChartBookMap({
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
  const { items, error, retry } = useChartPages<MapColumn>({
    name: 'pair-chart-book-map',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: mapRefreshMs,
    read: async (before) => {
      const page = await getPairChartBookMap(symbol, timeframe, before);
      return { loading: false, items: page.columns };
    },
  });
  return { columns: items, error, retry };
}

/** How many days the service keeps the map of a timeframe (spec «Карта стакана на графике»). */
export function keptDaysOf(timeframe: string): number {
  return timeframe === '5m' ? 10 : timeframe === '1d' ? 730 : 90;
}
