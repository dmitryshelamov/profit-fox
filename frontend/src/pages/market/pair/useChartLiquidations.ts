import { useQueries } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState } from 'react';

import { getPairChartLiquidations, type LiquidationCandle } from '@/api/market';

import { marketRefreshMs } from '../MarketPage';

/** How often a page whose liquidations the service still loads is asked again. */
const loadingRetryMs = 5_000;

/**
 * How often the first page is asked again (spec pair-liquidations «Ликвидации по свечам», scenario «Текущая свеча»): the
 * answer is kept 10 seconds on the server (design.md, decision 6), so asked every 5 seconds the bar of the current candle
 * grows not later than 15 seconds after a liquidation.
 */
export const currentRefreshMs = 5_000;

/**
 * The liquidations of the pages of the chart of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации по
 * свечам»): the first page with the current candle, asked again every 5 seconds, and every earlier page whose candles came,
 * each asked with the same end as its candles (spec pair-indicators «Ранние страницы»), only while the panel is on. The
 * window of the first page moves with the time: the candles a first page read again no longer has stay, as the candles of
 * the chart do (task 19.11 of add-ideas-and-market); the page of another pair or timeframe starts from nothing. A page
 * the service still loads is asked again in 5 seconds; a failed one is told, asked again by the next renewal of the page
 * and at once by `retry` («Панель без данных»).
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
  const pages = useQueries({
    queries: [undefined, ...ends].map((before) => ({
      queryKey: ['pair-chart-liquidations', symbol, timeframe, before ?? 'first'],
      queryFn: () => getPairChartLiquidations(symbol, timeframe, before),
      enabled,
      refetchInterval: (query: { state: { data?: { loading: boolean }; status: string } }) =>
        query.state.data?.loading === true
          ? loadingRetryMs
          : query.state.status === 'error'
            ? marketRefreshMs
            : before === undefined
              ? currentRefreshMs
              : false,
    })),
  });
  // The candles of the former first pages that the first page read again no longer has (review of group 5).
  const first = pages[0]?.data;
  const [former, setFormer] = useState<readonly LiquidationCandle[]>([]);
  const formerFirst = useRef(first);
  useEffect(() => {
    const before = formerFirst.current;
    formerFirst.current = first;
    if (before === undefined || before === first || before.loading) {
      return;
    }

    setFormer((old) => joinCandles([old, before.candles]));
  }, [first]);
  // The pages change together with the times their answers came: the candles are joined again only then.
  const stamp = pages.map((page) => page.dataUpdatedAt).join('|');
  const candles = useMemo(
    // The earlier pages, the former first pages and the first page: a later one holds the candles of its time.
    () =>
      joinCandles([
        ...pages
          .slice(1)
          .reverse()
          .map((page) => page.data?.candles ?? []),
        former,
        first?.candles ?? [],
      ]),
    // The pages read through the stamp of their answers.
    [stamp, former],
  );
  const failed = pages.filter((page) => page.isError);
  return {
    candles,
    error: failed[0]?.error.message ?? null,
    retry: () => failed.forEach((page) => void page.refetch()),
  };
}

/** The candles of the lists by their time, each once, that of a later list kept; oldest first. */
function joinCandles(lists: readonly (readonly LiquidationCandle[])[]): LiquidationCandle[] {
  const byTime = new Map<number, LiquidationCandle>();
  lists.forEach((list) => list.forEach((candle) => byTime.set(Number(candle.time), candle)));
  return [...byTime.values()].sort((a, b) => Number(a.time) - Number(b.time));
}
