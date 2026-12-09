import { useQueries } from '@tanstack/react-query';
import { useMemo } from 'react';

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
 * each asked with the same end as its candles (spec pair-indicators «Ранние страницы»), only while the panel is on. A page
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
  // The pages change together with the times their answers came: the candles are joined again only then.
  const stamp = pages.map((page) => page.dataUpdatedAt).join('|');
  const candles = useMemo(
    () => {
      // A later page holds the candles of its time: the first page read again moved right replaces those it has.
      const byTime = new Map<number, LiquidationCandle>();
      [...pages]
        .reverse()
        .forEach((page) =>
          page.data?.candles.forEach((candle) => byTime.set(Number(candle.time), candle)),
        );
      return [...byTime.values()].sort((a, b) => Number(a.time) - Number(b.time));
    },
    // The pages read through the stamp of their answers.
    [stamp],
  );
  const failed = pages.filter((page) => page.isError);
  return {
    candles,
    error: failed[0]?.error.message ?? null,
    retry: () => failed.forEach((page) => void page.refetch()),
  };
}
