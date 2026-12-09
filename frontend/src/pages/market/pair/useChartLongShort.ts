import { useQueries } from '@tanstack/react-query';
import { useMemo } from 'react';

import { type ChartPoint, getPairChartLongShort } from '@/api/market';

import { joinPoints } from '../pairSeries';

/** How often a page whose ratio the service still loads is asked again. */
const loadingRetryMs = 5_000;

/**
 * The long/short ratio of the pages of the chart of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов по
 * свечам»): the first page and every earlier page whose candles came, each asked with the same end as its candles
 * (spec pair-indicators «Ранние страницы»), only while the panel is on. A page the service still loads is asked again in
 * 5 seconds; a failed one is told, with `retry` asking the failed ones again («Панель без данных»).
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
  const pages = useQueries({
    queries: [undefined, ...ends].map((before) => ({
      queryKey: ['pair-chart-long-short', symbol, timeframe, before ?? 'first'],
      queryFn: () => getPairChartLongShort(symbol, timeframe, before),
      enabled,
      refetchInterval: (query: { state: { data?: { loading: boolean } } }) =>
        query.state.data?.loading === true ? loadingRetryMs : false,
    })),
  });
  // The pages change together with the times their answers came: the points are joined again only then.
  const stamp = pages.map((page) => page.dataUpdatedAt).join('|');
  const points = useMemo(
    () =>
      pages.reduce<ChartPoint[]>(
        (all, page) => (page.data === undefined ? all : joinPoints(page.data.points, all)),
        [],
      ),
    // The pages read through the stamp of their answers.
    [stamp],
  );
  const failed = pages.filter((page) => page.isError);
  return {
    points,
    error: failed[0]?.error.message ?? null,
    retry: () => failed.forEach((page) => void page.refetch()),
  };
}
