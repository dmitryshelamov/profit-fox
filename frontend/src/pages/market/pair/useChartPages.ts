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
  keyOf,
  carry,
  read,
}: {
  /** The name of the panel in the keys of its queries. */
  readonly name: string;
  readonly symbol: string;
  readonly timeframe: string;
  readonly ends: readonly number[];
  readonly enabled: boolean;
  readonly firstRefreshMs: number;
  /**
   * What tells two items apart, their time when not given: a wall of the book by its side, price and start (change
   * add-pair-order-book), as several start in one candle.
   */
  readonly keyOf?: (item: T) => string | number;
  /**
   * Which items a first page read again no longer has are kept, all when not given (second review, finding A): an open
   * wall gone from the first page is gone, an ended one stays.
   */
  readonly carry?: (item: T) => boolean;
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

    setFormer((old) =>
      joinByTime([old, carry === undefined ? before.items : before.items.filter(carry)], keyOf),
    );
  }, [first]);
  // The pages change together with the times their answers came: the items are joined again only then.
  const stamp = pages.map((page) => page.dataUpdatedAt).join('|');
  const items = useMemo(
    // The earlier pages, the former first pages and the first page: a later one holds the items of its time.
    () =>
      joinByTime(
        [
          ...pages
            .slice(1)
            .reverse()
            .map((page) => page.data?.items ?? []),
          former,
          first?.items ?? [],
        ],
        keyOf,
      ),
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
  keyOf: (item: T) => string | number = (item) => Number(item.time),
): T[] {
  const byKey = new Map<string | number, T>();
  lists.forEach((list) => list.forEach((item) => byKey.set(keyOf(item), item)));
  return [...byKey.values()].sort((a, b) => Number(a.time) - Number(b.time));
}
