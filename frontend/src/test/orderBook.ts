import type { BookWall, PairBookWalls, PairOrderBook } from '@/api/market';

const minute = 60_000;

/** The moment of the books of the tests: the book was sampled a second before it. */
export const bookNow = Date.UTC(2026, 10, 22, 14);

/**
 * An open wall of SOLUSDT as the API gives it (change add-pair-order-book, spec pair-order-book «Стакан в ответе API»): of
 * `usd` dollars at `price`, nothing filled, standing `minutes` minutes; its distance from the mid of 238.42.
 */
export function wall(
  side: 'bid' | 'ask',
  price: number,
  usd: number,
  minutes = 6,
  overrides: Partial<BookWall> = {},
): BookWall {
  const coins = usd / price;
  return {
    side,
    price,
    startedAt: bookNow - minutes * minute,
    endedAt: null,
    status: 'standing',
    placed: coins,
    remaining: coins,
    filled: 0,
    cancelled: 0,
    fills: 0,
    size: usd,
    placedUsd: usd,
    remainingUsd: usd,
    filledUsd: 0,
    cancelledUsd: 0,
    distance: (price - 238.42) / 238.42,
    seconds: minutes * 60,
    ...overrides,
  };
}

/**
 * The book of SOLUSDT now as the API gives it: mid 238.42, the threshold of 812 400 USDT and its four steps, the bands of
 * mockup 37 with ±1 % of spec «Все полосы видны», and five asks and five bids around the price — the nearest ask 240.00 of
 * 0.8 million, the nearest bid 236.00 of 1.6 million, the largest wall a bid 233.00 of 3.1 million standing 26 hours.
 */
export function orderBookOf(overrides: Partial<PairOrderBook> = {}): PairOrderBook {
  const walls = [
    wall('ask', 253, 600_000, 240),
    wall('ask', 250, 1_900_000, 2 * 24 * 60),
    wall('ask', 246.5, 2_400_000, 180),
    wall('ask', 243, 1_100_000, 40),
    wall('ask', 240, 800_000, 6),
    wall('bid', 236, 1_600_000, 130),
    wall('bid', 233, 3_100_000, 26 * 60),
    wall('bid', 230, 900_000, 15),
    wall('bid', 228, 700_000, 300),
    wall('bid', 225, 1_300_000, 50 * 60),
  ];
  return {
    symbol: 'SOLUSDT',
    time: bookNow - 1000,
    mid: 238.42,
    spread: 0.000084,
    bidReach: null,
    askReach: null,
    bands: [
      { percent: 0.5, bid: 1_900_000, ask: 2_400_000, reach: null },
      { percent: 1, bid: 11_460_000, ask: 21_400_000, reach: null },
      { percent: 2, bid: 8_800_000, ask: 6_900_000, reach: null },
      { percent: 5, bid: 17_200_000, ask: 15_000_000, reach: null },
    ],
    wallThreshold: 812_400,
    steps: [
      { multiplier: 1, size: 810_000 },
      { multiplier: 2, size: 1_600_000 },
      { multiplier: 5, size: 4_100_000 },
      { multiplier: 10, size: 8_100_000 },
    ],
    step: 1,
    tiles: {
      bidShare: 62,
      askShare: 38,
      bidSum: 5_600_000,
      askSum: 3_400_000,
      nearestAsk: walls[4] ?? null,
      nearestBid: walls[5] ?? null,
      largest: walls[6] ?? null,
      open: 14,
      placedLastHour: 5,
      cancelledLastHour: 2,
    },
    gap: (240 - 236) / 238.42,
    walls,
    ...overrides,
  };
}

/** An ended wall of SOLUSDT as the history gives it: of `usd` dollars placed, its end `minutes` minutes after its start. */
export function endedWall(
  side: 'bid' | 'ask',
  price: number,
  usd: number,
  startedMinutesAgo: number,
  minutes: number,
  status: 'filled' | 'cancelled' | 'outOfView' | 'lost',
  overrides: Partial<BookWall> = {},
): BookWall {
  const coins = usd / price;
  return wall(side, price, usd, startedMinutesAgo, {
    endedAt: bookNow - (startedMinutesAgo - minutes) * minute,
    status,
    remaining: 0,
    remainingUsd: 0,
    filled: status === 'filled' ? coins : 0,
    filledUsd: status === 'filled' ? usd : 0,
    cancelled: status === 'filled' ? 0 : coins,
    cancelledUsd: status === 'filled' ? 0 : usd,
    seconds: minutes * 60,
    ...overrides,
  });
}

/** A page of the history of walls of SOLUSDT as the API gives it. */
export function wallsPageOf(
  items: readonly BookWall[],
  overrides: Partial<PairBookWalls> = {},
): PairBookWalls {
  return {
    symbol: 'SOLUSDT',
    page: 1,
    pageSize: 50,
    hasMore: false,
    items: [...items],
    lastDay: items.length,
    lastDayMore: false,
    ...overrides,
  };
}
