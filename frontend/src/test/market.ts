import type { MarketPair } from '@/api/market';

import { type FakeRoute, json } from './fakeApi';

/** A pair of the snapshot with the numbers a test does not check. */
export function pair(symbol: string, overrides: Partial<MarketPair> = {}): MarketPair {
  return {
    symbol,
    kind: 'crypto',
    price: 100,
    change1h: 0.001,
    change4h: 0.002,
    change24h: 0.01,
    turnover24h: 1_000_000_000,
    openInterest: 1000,
    openInterestUsdt: 500_000_000,
    fundingRate: 0.0001,
    nextFunding: null,
    updatedAt: Date.UTC(2026, 10, 22, 14, 32, 5),
    ideas: [],
    exchange: 'bybit',
    currency: 'USDT',
    ...overrides,
  };
}

/**
 * The windows of 1 to 24 hours of `SOLUSDT` as the mockup `32 Пара · окна` shows them (change add-pair-window-stats): the
 * 24 hours equal the header of the page, +4.37 % and 3.1 млрд.
 */
export function windowsOfSol(): NonNullable<MarketPair['windows']> {
  const row = (
    hours: number,
    change: number,
    turnover: number,
    volume: number,
    buyShare: number | null,
    openInterestChange: number | null,
    fundingSum: number | null,
  ) => ({ hours, change, turnover, volume, buyShare, openInterestChange, fundingSum });
  return [
    row(1, 0.0062, 180e6, 756_000, 0.58, 0.004, 0),
    row(4, 0.0185, 620e6, 2_620_000, 0.55, 0.013, 0),
    row(8, 0.031, 1.15e9, 4_880_000, 0.53, 0.026, 0.000184),
    row(12, 0.0204, 1.62e9, 6_900_000, 0.49, 0.035, 0.000184),
    row(16, 0.0112, 2.08e9, 8_880_000, 0.51, 0.022, 0.00031),
    row(20, 0.0296, 2.57e9, 10_900_000, 0.51, 0.01, 0.00031),
    row(24, 0.0437, 3.1e9, 13_200_000, 0.52, -0.012, 0.000412),
  ];
}

/** A share of MOEX of the snapshot: in roubles, without open interest and funding (change add-moex-shares). */
export function share(
  symbol: string,
  name: string,
  overrides: Partial<MarketPair> = {},
): MarketPair {
  return pair(symbol, {
    kind: 'moex',
    exchange: 'tinvest',
    currency: 'RUB',
    openInterest: null,
    openInterestUsdt: null,
    fundingRate: null,
    share: {
      uid: `uid-${symbol.toLowerCase()}`,
      name,
      lot: 10,
      priceStep: 0.01,
      shortEnabled: true,
    },
    ...overrides,
  });
}

/**
 * The list of the market of `total` pairs `P001USDT`, `P002USDT`… as the server pages it: the rows of the page asked,
 * in the order asked by their number.
 */
export function marketList(total: number): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const page = Number(query.get('page') ?? 1);
    const size = Number(query.get('pageSize') ?? 50);
    const numbers = Array.from({ length: total }, (_, index) => index + 1);
    const ordered = query.get('direction') === 'asc' ? numbers : numbers.reverse();
    const items = ordered
      .slice((page - 1) * size, page * size)
      .map((number) =>
        pair(`P${String(number).padStart(3, '0')}USDT`, { turnover24h: number * 1e6 }),
      );
    return json({
      items,
      total,
      page,
      pageSize: size,
      filterGone: false,
      updatedAt: Date.UTC(2026, 10, 22, 14, 32, 5),
    });
  };
}

/** The query of every request of the list of the market. */
export function marketQueries(requests: readonly Request[]): URLSearchParams[] {
  return requests
    .map((request) => new URL(request.url))
    .filter((url) => url.pathname === '/api/market/pairs')
    .map((url) => url.searchParams);
}
