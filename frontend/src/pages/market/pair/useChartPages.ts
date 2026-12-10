import { useQueries } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState } from 'react';

import { marketRefreshMs } from '../MarketPage';

/** How often a page the service still loads is asked again. */
const loadingRetryMs = 5_000;

/** A page of a panel of the chart: what it holds, by time, and that the service still loads it. */
interface ChartPanelPage<T> {
  readonly loading: boolean;
  readonly items: readonly T[];
}

/**
 * The pages of a panel of data of the chart of a pair (change redesign-pair-page): the first page, asked again every
 * `firstRefreshMs`, and every earlier page whose candles came, each asked with the same end as its candles (spec
 * pair-indicators «Ранние страницы»), only while the panel is on. The window of the first page moves with the time: what a
 * first page read again no longer has stays, as the candles of the chart do (task 19.11 of add-ideas-and-market; review of
 * group 5); the page of another pair or timeframe is another hook. A page the service still loads is asked again in 5
 * seconds; a failed one is told, asked again by the next renewal of the page and at once by `retry` («Панель без
 * данных»).
 */
export function useChartPages<T extends { readonly time: number | string }>({
  name,
  symbol,
  timeframe,
  ends,
  enabled,
  firstRefreshMs,
  read,
}: {
  /** The name of the panel in the keys of its queries. */
  readonly name: string;
  readonly symbol: string;
  readonly timeframe: string;
  readonly ends: readonly number[];
  readonly enabled: boolean;
  readonly firstRefreshMs: number;
  readonly read: (before: number | undefined) => Promise<ChartPanelPage<T>>;
}) {
  const pages = useQueries({
    queries: [undefined, ...ends].map((before) => ({
      queryKey: [name, symbol, timeframe, before ?? 'first'],
      queryFn: () => read(before),
      enabled,
      refetchInterval: (query: { state: { data?: { loading: boolean }; status: string } }) =>
        query.state.data?.loading === true
          ? loadingRetryMs
          : query.state.status === 'error'
            ? marketRefreshMs
            : before === undefined
              ? firstRefreshMs
              : false,
    })),
  });
  // What the former first pages had and the first page read again no longer has.
  const first = pages[0]?.data;
  const [former, setFormer] = useState<readonly T[]>([]);
  const formerFirst = useRef(first);
  useEffect(() => {
    const before = formerFirst.current;
    formerFirst.current = first;
    if (before === undefined || before === first || before.loading) {
      return;
    }

    setFormer((old) => joinByTime([old, before.items]));
  }, [first]);
  // The pages change together with the times their answers came: the items are joined again only then.
  const stamp = pages.map((page) => page.dataUpdatedAt).join('|');
  const items = useMemo(
    // The earlier pages, the former first pages and the first page: a later one holds the items of its time.
    () =>
      joinByTime([
        ...pages
          .slice(1)
          .reverse()
          .map((page) => page.data?.items ?? []),
        former,
        first?.items ?? [],
      ]),
    // The pages read through the stamp of their answers.
    [stamp, former],
  );
  const failed = pages.filter((page) => page.isError);
  return {
    items,
    // Every page asked answered, none still loading: empty `items` then are a chart without the data.
    read: enabled && pages.every((page) => page.data !== undefined && !page.data.loading),
    error: failed[0]?.error.message ?? null,
    retry: () => failed.forEach((page) => void page.refetch()),
  };
}

/** The items of the lists by their time, each once, that of a later list kept; oldest first. */
function joinByTime<T extends { readonly time: number | string }>(
  lists: readonly (readonly T[])[],
): T[] {
  const byTime = new Map<number, T>();
  lists.forEach((list) => list.forEach((item) => byTime.set(Number(item.time), item)));
  return [...byTime.values()].sort((a, b) => Number(a.time) - Number(b.time));
}
