import { useEffect, useState } from 'react';

import { type LiveCandle, liveCandleUrl } from '@/api/market';

/** How long the page waits before it connects again to a stream that broke. */
export const reconnectMs = 2000;

/** The live candle of a pair: the last one, the closed ones of the session, and whether the stream goes. */
export interface LiveState {
  readonly candle: LiveCandle | null;
  readonly closed: readonly LiveCandle[];
  readonly state: 'connecting' | 'live' | 'stopped';
  /** How many times the stream came back after a break: the chart reads its history again then (task 18.24). */
  readonly reconnects: number;
}

/**
 * The live candle of a pair on a timeframe from the stream of the API (spec market-overview «Живая свеча»): each event
 * `candle` replaces the last candle; a closed one is kept. A broken stream says so and connects again after
 * {@link reconnectMs}, once a break however many errors it tells: not more than one connection in 2 seconds. The stream is closed with the page: the API then stops taking the forming candles.
 */
export function useLiveCandle(symbol: string, timeframe: string): LiveState {
  const [live, setLive] = useState<LiveState>({
    candle: null,
    closed: [],
    state: 'connecting',
    reconnects: 0,
  });

  useEffect(() => {
    setLive({ candle: null, closed: [], state: 'connecting', reconnects: 0 });
    if (typeof EventSource === 'undefined') {
      return;
    }

    let source: EventSource | null = null;
    let timer: ReturnType<typeof setTimeout> | null = null;
    let gone = false;
    const connect = () => {
      timer = null;
      const current = new EventSource(liveCandleUrl(symbol, timeframe));
      source = current;
      // Defect 3c of the stand (change redesign-pair-page): the API ends a broken stream with its own event «error», and
      // then the stream closes with another — one break, one new connection; an error of a stream closed before is none.
      let broken = false;
      current.addEventListener('candle', (event) => {
        const candle = JSON.parse((event as MessageEvent<string>).data) as LiveCandle;
        setLive((old) => ({
          candle,
          closed: candle.closed
            ? [...old.closed.filter((item) => item.openTime !== candle.openTime), candle]
            : old.closed,
          state: 'live',
          reconnects: old.state === 'stopped' ? old.reconnects + 1 : old.reconnects,
        }));
      });
      current.addEventListener('error', () => {
        current.close();
        if (gone || broken || source !== current) {
          return;
        }

        broken = true;
        setLive((old) => ({ ...old, state: 'stopped' }));
        if (timer === null) {
          timer = setTimeout(connect, reconnectMs);
        }
      });
    };
    connect();

    return () => {
      gone = true;
      if (timer !== null) {
        clearTimeout(timer);
      }

      source?.close();
    };
  }, [symbol, timeframe]);

  return live;
}
