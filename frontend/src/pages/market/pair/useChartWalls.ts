import { type ChartWall, getPairChartWalls } from '@/api/market';

import { useChartPages } from './useChartPages';

/** How often the first page of the walls is asked again: the answer is kept 15 seconds on the server. */
export const wallsRefreshMs = 15_000;

/**
 * The walls of the pages of the chart of a pair (change add-pair-order-book, spec pair-indicators «Стены стакана на
 * графике», scenario «Прокрутка назад»): the first page with the open walls of the book now, and every earlier page with
 * the end of its candles; a wall told by several pages is one, that of the later read.
 */
export function useChartWalls({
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
  const { items, error, retry } = useChartPages<ChartWall>({
    name: 'pair-chart-walls',
    symbol,
    timeframe,
    ends,
    enabled,
    firstRefreshMs: wallsRefreshMs,
    keyOf: (item) => `${item.wall.side}:${item.wall.price}:${item.wall.startedAt}`,
    // An open wall the first page no longer has ended too briefly to be drawn, or shrank: it is gone (second review, A).
    carry: (item) => item.until !== null,
    read: async (before) => {
      const page = await getPairChartWalls(symbol, timeframe, before);
      return { loading: false, items: page.walls };
    },
  });
  return { walls: items, error, retry };
}
