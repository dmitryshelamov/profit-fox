import { useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';

import { type ChartCandle, type ChartPoint, getPairChart, getPairOpenInterest } from '@/api/market';
import { lengthOf } from '@/preview/preview';

import { marketRefreshMs } from '../MarketPage';
import { interestInUsdt, joinPages, joinPoints, withLive } from '../pairSeries';
import type { LiveState } from '../useLiveCandle';

/** How often the page asks again while the service loads the history of the pair (task 18.20). */
const historyRetryMs = 5_000;

/**
 * The history under the chart of a pair: the first page of candles and payments of the timeframe, its open interest by
 * its own request (task 19.7), the earlier pages asked at the left edge, and the closed candles of the live stream. While
 * the service loads the history the page asks again every 5 seconds (task 18.20); a failed early page waits for its
 * button.
 */
export function useChartHistory({
  symbol,
  timeframe,
  known,
  share,
  live,
}: {
  readonly symbol: string;
  readonly timeframe: string;
  /**
   * Whether the page of the instrument answered: the open interest waits for it, since a share of MOEX (change
   * add-moex-shares) has none.
   */
  readonly known: boolean;
  readonly share: boolean;
  readonly live: LiveState;
}) {
  // While the service loads the history of the pair, the page asks again every 5 seconds (task 18.20).
  const first = useQuery({
    queryKey: ['pair-chart', symbol, timeframe],
    queryFn: () => getPairChart(symbol, timeframe),
    refetchInterval: (query) => (query.state.data?.loading === true ? historyRetryMs : false),
  });
  // The open interest of the first page comes by its own request (task 19.7): the candles and the payments are drawn
  // without it, and its error leaves the chart as it is.
  // A failed one is asked again by the next renewal of the page, as the other blocks (spec pair-page-layout «Сбой одного
  // источника»); «Повторить» asks it at once.
  const firstInterest = useQuery({
    queryKey: ['pair-chart-interest', symbol, timeframe],
    queryFn: () => getPairOpenInterest(symbol, timeframe),
    refetchInterval: (query) =>
      query.state.data?.loading === true
        ? historyRetryMs
        : query.state.status === 'error'
          ? marketRefreshMs
          : false,
    enabled: known && !share,
  });
  const [earlyInterestError, setEarlyInterestError] = useState<string | null>(null);
  // The ends of the earlier pages whose candles came: the panels of other data read their pages with the same ends (change
  // redesign-pair-page, spec pair-indicators «Ранние страницы»).
  const [earlierEnds, setEarlierEnds] = useState<readonly number[]>([]);
  const [earlier, setEarlier] = useState<{
    candles: ChartCandle[];
    interest: ChartPoint[];
    funding: ChartPoint[];
    done: boolean;
  }>({
    candles: [],
    interest: [],
    funding: [],
    done: false,
  });
  const loading = useRef(false);
  // A failed early page is shown and asked again by its button only; one that is still loading is asked again later.
  const [earlyError, setEarlyError] = useState<string | null>(null);
  const [earlyLoading, setEarlyLoading] = useState(false);
  const retry = useRef<ReturnType<typeof setTimeout> | null>(null);
  // The ends of the earlier pages whose open interest failed, and the timers of those that answered «loading» (task 20.6).
  const failedInterest = useRef(new Set<number>());
  const interestRetries = useRef(new Map<number, ReturnType<typeof setTimeout>>());
  // The timer of the repeat goes with the page, and an answer that comes after the page went sets none (task 19.12).
  const gone = useRef(false);
  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
      if (retry.current !== null) {
        clearTimeout(retry.current);
        retry.current = null;
      }

      interestRetries.current.forEach(clearTimeout);
      interestRetries.current.clear();
    };
  }, []);
  // A first page read again — after a break of the stream — moved right: what the former first page had and the new one
  // does not stays with the earlier pages, so no hole opens between them (task 19.11).
  const formerFirst = useRef(first.data);
  useEffect(() => {
    const former = formerFirst.current;
    formerFirst.current = first.data;
    if (former === undefined || former === first.data || former.loading) {
      return;
    }

    setEarlier((old) => ({
      ...old,
      candles: joinPages(old.candles, former.candles),
      funding: joinPoints(old.funding, former.funding),
    }));
  }, [first.data]);
  const formerInterest = useRef(firstInterest.data);
  useEffect(() => {
    const former = formerInterest.current;
    formerInterest.current = firstInterest.data;
    if (former === undefined || former === firstInterest.data || former.loading) {
      return;
    }

    setEarlier((old) => ({ ...old, interest: joinPoints(old.interest, former.openInterest) }));
  }, [firstInterest.data]);
  const base = first.data?.candles;
  const candles = useMemo(() => {
    const joined = joinPages(earlier.candles, base ?? []);
    return live.closed.reduce((all, candle) => withLive(all, candle), joined);
  }, [earlier.candles, base, live.closed]);
  // A closed candle missed while the stream was broken is in the history read again: after the stream came back, and when
  // the live candle steps over a candle (task 18.24).
  const refetchCandles = first.refetch;
  const refetchInterest = firstInterest.refetch;
  const refetchHistory = useCallback(() => {
    void refetchCandles();
    void refetchInterest();
  }, [refetchCandles, refetchInterest]);
  useEffect(() => {
    if (live.reconnects > 0) {
      refetchHistory();
    }
  }, [live.reconnects, refetchHistory]);
  const newest = useRef<number | null>(null);
  const liveOpen = live.candle === null ? null : Number(live.candle.openTime);
  const lastOfHistory = base?.at(-1)?.openTime;
  useEffect(() => {
    if (liveOpen === null) {
      return;
    }

    const known = Math.max(
      newest.current ?? Number.NEGATIVE_INFINITY,
      Number(lastOfHistory ?? Number.NEGATIVE_INFINITY),
    );
    if (Number.isFinite(known) && liveOpen > known + lengthOf(timeframe)) {
      refetchHistory();
    }

    newest.current = Math.max(newest.current ?? liveOpen, liveOpen);
  }, [liveOpen, lastOfHistory, timeframe, refetchHistory]);
  const interest = useMemo(
    () =>
      interestInUsdt(joinPoints(earlier.interest, firstInterest.data?.openInterest ?? []), candles),
    [earlier.interest, firstInterest.data?.openInterest, candles],
  );
  const funding = useMemo(
    () => joinPoints(earlier.funding, first.data?.funding ?? []),
    [earlier.funding, first.data?.funding],
  );

  // The one timer of the repeat of the open interest of an earlier page (review of group 6): a new one takes the place of
  // the one pending, and one that fires after the page went asks nothing.
  const repeatInterest = (before: number, delay: number, ask: () => void) => {
    const pending = interestRetries.current.get(before);
    if (pending !== undefined) {
      clearTimeout(pending);
    }

    interestRetries.current.set(
      before,
      setTimeout(() => {
        interestRetries.current.delete(before);
        if (!gone.current) {
          ask();
        }
      }, delay),
    );
  };

  // The open interest of an earlier page, asked with the same end once its candles came; a failure is told, not the chart's.
  // One that answers «loading» is asked again by the timer of the candles (task 19.12); one that failed is asked again by
  // «Повторить» with the first page (task 20.6).
  const loadEarlierInterest = (before: number) => {
    if (share) {
      return;
    }

    void getPairOpenInterest(symbol, timeframe, before)
      .then((answer) => {
        if (gone.current) {
          return;
        }

        if (answer.loading) {
          repeatInterest(before, historyRetryMs, () => loadEarlierInterestRef.current(before));
          return;
        }

        failedInterest.current.delete(before);
        if (failedInterest.current.size === 0) {
          setEarlyInterestError(null);
        }

        setEarlier((old) => ({ ...old, interest: joinPoints(answer.openInterest, old.interest) }));
      })
      .catch((error: unknown) => {
        if (gone.current) {
          return;
        }

        failedInterest.current.add(before);
        setEarlyInterestError(error instanceof Error ? error.message : String(error));
        // Asked again by the next renewal of the page, as the first page (review of group 6).
        repeatInterest(before, marketRefreshMs, () => {
          if (failedInterest.current.has(before)) {
            loadEarlierInterestRef.current(before);
          }
        });
      });
  };
  const loadEarlierInterestRef = useRef(loadEarlierInterest);
  loadEarlierInterestRef.current = loadEarlierInterest;
  const retryInterest = () => {
    setEarlyInterestError(null);
    void refetchInterest();
    const failed = [...failedInterest.current];
    failedInterest.current.clear();
    failed.forEach((before) => {
      // The button asks at once: the repeat that waited for the renewal goes.
      const pending = interestRetries.current.get(before);
      if (pending !== undefined) {
        clearTimeout(pending);
        interestRetries.current.delete(before);
      }

      loadEarlierInterest(before);
    });
  };

  const loadEarlier = (asked = false) => {
    const oldest = candles[0];
    // While an early page waits for its repeat, a scroll asks nothing (task 19.12): the timer asks it.
    if (
      loading.current ||
      earlier.done ||
      ((earlyError !== null || retry.current !== null) && !asked) ||
      oldest === undefined ||
      // The backend tells the end of the history (second round of add-moex-shares, finding 9): a page of a quiet share is
      // shorter than 500 candles and still has history before it.
      first.data?.historyEnd !== false
    ) {
      return;
    }

    loading.current = true;
    setEarlyError(null);
    void getPairChart(symbol, timeframe, Number(oldest.openTime))
      .then((chart) => {
        if (chart.loading) {
          // Still loading: not the end of the history; asked again in 5 seconds, by one timer.
          setEarlyLoading(true);
          if (gone.current) {
            return;
          }

          if (retry.current !== null) {
            clearTimeout(retry.current);
          }

          retry.current = setTimeout(() => {
            retry.current = null;
            loadEarlierRef.current(true);
          }, historyRetryMs);
          return;
        }

        setEarlyLoading(false);
        setEarlier((old) => ({
          candles: joinPages(chart.candles, old.candles),
          interest: old.interest,
          funding: joinPoints(chart.funding, old.funding),
          done: chart.historyEnd,
        }));
        loadEarlierInterest(Number(oldest.openTime));
        setEarlierEnds((ends) => [...ends, Number(oldest.openTime)]);
      })
      .catch((error: unknown) => {
        setEarlyLoading(false);
        setEarlyError(error instanceof Error ? error.message : String(error));
      })
      .finally(() => {
        loading.current = false;
      });
  };
  const loadEarlierRef = useRef(loadEarlier);
  loadEarlierRef.current = loadEarlier;

  return {
    first,
    firstInterest,
    candles,
    interest,
    funding,
    earlyError,
    earlyLoading,
    earlyInterestError,
    loadEarlier,
    retryInterest,
    earlierEnds,
  };
}

export type ChartHistory = ReturnType<typeof useChartHistory>;
