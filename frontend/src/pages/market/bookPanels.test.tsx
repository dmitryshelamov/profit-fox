import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { ChartCandle } from '@/api/market';
import { drawn, resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { putIndicators } from '@/test/indicators';
import { pair, share } from '@/test/market';
import { orderBookOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

import type { ChartData } from './chartDrawing';
import { bookDrawings } from './pair/bookDrawings';

const hour = 3_600_000;
const fourteen = Date.UTC(2026, 10, 22, 14);

function candlesBefore(before: number, count: number): ChartCandle[] {
  return Array.from({ length: count }, (_, index) => ({
    openTime: before - (count - index) * hour,
    open: 237,
    high: 239,
    low: 236,
    close: 238,
    volume: 10,
    buyVolume: 6,
  }));
}

/** The book of a candle: the depth of every band, the bids `bid` and the asks `ask` of 1 %, five times them of 5 %. */
function bookCandle(
  time: number,
  overrides: Record<string, unknown> = {},
  bid: number | null = 11_500_000,
  ask: number | null = 21_400_000,
) {
  return {
    time,
    samples: 3600,
    spread: 0.000169,
    buySlippage: 0.0002,
    sellSlippage: 0.0003,
    bidReach: null,
    askReach: null,
    bands: [
      { percent: 0.25, bid: bid === null ? null : bid / 4, ask: ask === null ? null : ask / 4 },
      { percent: 0.5, bid: bid === null ? null : bid / 2, ask: ask === null ? null : ask / 2 },
      { percent: 1, bid, ask },
      { percent: 2, bid: bid === null ? null : bid * 2, ask: ask === null ? null : ask * 2 },
      { percent: 5, bid: bid === null ? null : bid * 5, ask: ask === null ? null : ask * 5 },
    ],
    ...overrides,
  };
}

/**
 * The book of the pages of the chart: the first page has its last 72 candles — three days of collection —, an earlier
 * page none; `candle` makes the row of a candle.
 */
function bookRoute(
  candle: (time: number) => ReturnType<typeof bookCandle> = bookCandle,
): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const before = query.get('before');
    const times =
      before === null ? candlesBefore(fourteen, 72).map((item) => Number(item.openTime)) : [];
    return json({
      symbol: 'SOLUSDT',
      timeframe: query.get('timeframe'),
      candles: times.map((time) => candle(time)),
    });
  };
}

function routes(book: FakeRoute = bookRoute()) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': (request) => {
      const query = new URL(request.url).searchParams;
      const before = Number(query.get('before') ?? fourteen);
      return json({
        symbol: 'SOLUSDT',
        timeframe: query.get('timeframe'),
        loading: false,
        candles: candlesBefore(before, 500),
        funding: [],
        historyEnd: false,
      });
    },
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/order-book': () => json(orderBookOf()),
    'GET /api/market/pairs/SOLUSDT/chart/order-book': book,
  });
}

/** The points of the series of a panel, by its name and its number in the panel. */
const points = (name: string, number = 1) =>
  (drawn.series[number === 1 ? name : `${name}#${number}`] as
    { time: number; value?: number }[] | undefined) ?? [];

const valued = (name: string, number = 1) =>
  points(name, number).filter((point) => point.value !== undefined);

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Change add-pair-order-book, task 5.3: spec pair-indicators «Панели глубины и перевеса стакана».
describe('the panels of the depth and the imbalance of the book', () => {
  // Scenario «Подпись глубины».
  it('draws the bids and the asks of ±1 % and writes those of the last candle', async () => {
    putIndicators('book-depth');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() =>
      expect(drawn.paneLabels).toContain('Глубина стакана ±1 % · 11.5 / 21.4 млн $'),
    );
    expect(valued('Глубина стакана ±1 %').at(-1)?.value).toBe(11_500_000);
    expect(valued('Глубина стакана ±1 %', 2).at(-1)?.value).toBe(21_400_000);
  });

  // Scenario «Перевес продаж».
  it('draws the share of the bids in the band, in percent, with the mark of 50', async () => {
    putIndicators('book-imbalance');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(valued('Перевес стакана ±1 %')).toHaveLength(72));
    expect(Math.round(valued('Перевес стакана ±1 %').at(-1)!.value!)).toBe(35);
    expect(drawn.paneLabels).toContain('Перевес стакана ±1 % · 35 %');
    expect(drawn.lines.map((line) => (line as { price: number }).price)).toContain(50);
  });

  // Scenario «Сменили полосу».
  it('draws the band chosen in the catalog, ±5 %', async () => {
    putIndicators('book-depth');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(valued('Глубина стакана ±1 %')).toHaveLength(72));

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    await userEvent.click(within(controls).getByRole('button', { name: /^Индикаторы/ }));
    const dialog = screen.getByRole('dialog', { name: 'Индикаторы' });
    const copy = within(dialog).getByRole('group', { name: 'Глубина стакана ±1 %' });
    await userEvent.selectOptions(within(copy).getByRole('combobox', { name: 'Полоса' }), '±5 %');

    await waitFor(() =>
      expect(drawn.paneLabels.some((label) => label?.startsWith('Глубина стакана ±5 %'))).toBe(
        true,
      ),
    );
    expect(valued('Глубина стакана ±5 %').at(-1)?.value).toBe(5 * 11_500_000);
  });

  // Scenario «Полоса шире книги».
  it('writes how far the book is seen, and draws no line, when the band is wider in every candle', async () => {
    putIndicators('book-depth');
    routes(
      bookRoute((time) => bookCandle(time, { bidReach: 0.0021, askReach: 0.0023 }, null, null)),
    );
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() =>
      expect(drawn.paneLabels).toContain('Глубина стакана ±1 % · книга видна до ±0.21 %'),
    );
    expect(valued('Глубина стакана ±1 %')).toHaveLength(0);
  });
});

// Spec pair-indicators «Панели спреда и проскальзывания».
describe('the panels of the spread and the slippage', () => {
  // Scenario «Подпись спреда».
  it('draws the spread in percent and writes that of the last candle', async () => {
    putIndicators('book-spread');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.paneLabels).toContain('Спред · 0.017 %'));
    expect(valued('Спред').at(-1)?.value).toBeCloseTo(0.0169, 6);
  });

  // Scenario «Тонкая книга».
  it('leaves the line of the buys without a point in a candle whose buy is not known', async () => {
    putIndicators('book-slippage');
    const thin = Number(candlesBefore(fourteen, 72)[10]!.openTime);
    routes(bookRoute((time) => bookCandle(time, time === thin ? { buySlippage: null } : {})));
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(valued('Проскальзывание 1000 $', 2)).toHaveLength(72));
    const buys = valued('Проскальзывание 1000 $');
    expect(buys).toHaveLength(71);
    expect(buys.map((point) => point.time)).not.toContain(thin / 1000);
    expect(buys.at(-1)?.value).toBeCloseTo(0.02, 6);
  });
});

// Spec pair-indicators «Панель стакана без данных».
describe('a panel of the book without data', () => {
  // Scenario «До начала сбора».
  it('has the line of the spread over the candles with minutes only, without zeros', async () => {
    putIndicators('book-spread');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(valued('Спред')).toHaveLength(72));
    expect(valued('Спред').every((point) => point.value! > 0)).toBe(true);
    expect(valued('Спред')[0]?.time).toBe(Number(candlesBefore(fourteen, 72)[0]!.openTime) / 1000);
  });

  // Scenario «Чтение не удалось».
  it('tells the failure in the panel with «Повторить» and draws the candles and the other panels', async () => {
    putIndicators('volume', 'book-spread');
    let fail = true;
    const good = bookRoute();
    routes((request) =>
      fail ? json({ status: 502, detail: 'сервис данных не ответил' }, 502) : good(request),
    );
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «Спред»' });
    const alert = await within(panel).findByRole(
      'alert',
      { name: 'Стакан графика' },
      { timeout: 3_000 },
    );
    expect(alert).toHaveTextContent('Стенд не отдал стакан: сервис данных не ответил');
    expect(drawn.candles).toHaveLength(500);
    expect(points('volume')).toHaveLength(500);

    fail = false;
    await act(() => userEvent.click(within(alert).getByRole('button', { name: 'Повторить' })));

    await waitFor(() => expect(valued('Спред')).toHaveLength(72));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });
});

// Spec pair-indicators «Пункты стакана в каталоге», scenario «Набор пары на акции».
describe('the items of the book on a share', () => {
  it('draws only «Объём» of a set with «Стены стакана» and «Спред» on SBER', async () => {
    putIndicators('volume', 'walls', 'book-spread');
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/strategies': () => json([]),
      'GET /api/market/pairs/SBER': () => json(share('SBER', 'Сбер Банк', { price: 301.5 })),
      'GET /api/market/pairs/SBER/chart': () =>
        json({
          symbol: 'SBER',
          timeframe: '4h',
          loading: false,
          candles: candlesBefore(fourteen, 50),
          funding: [],
          historyEnd: true,
        }),
      'GET /api/market/pairs/SBER/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    });
    renderApp('/market/SBER?timeframe=4h');

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    await waitFor(() =>
      expect(within(controls).getByRole('button', { name: /^Индикаторы/ })).toHaveTextContent(
        'Индикаторы · 1',
      ),
    );
    expect(drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0])).toEqual(['Объём']);
    expect(requests.map((request) => new URL(request.url).pathname)).not.toContain(
      '/api/market/pairs/SBER/chart/order-book',
    );
  });
});

// Second review, finding K: «книга видна до …» counts the candles on the screen, not every page read.
describe('the note of the reach of the book', () => {
  it('writes the reach when no candle on the screen has the band, an old candle off the screen having it', () => {
    const times = candlesBefore(fourteen, 100).map((candle) => Number(candle.openTime));
    const rows = times.map((time, index) =>
      index === 0
        ? bookCandle(time)
        : bookCandle(time, { bidReach: 0.0021, askReach: 0.0023 }, null, null),
    );
    const data = {
      candles: candlesBefore(fourteen, 100),
      live: null,
      orderBook: rows,
      visible: { from: times[50]!, to: times[99]! },
    } as unknown as ChartData;

    expect(bookDrawings['book-depth']!.caption!(data, { band: 1 })).toBe('книга видна до ±0.21 %');
  });
});

// Third review, finding M: the live candle on the screen is among the candles the words of the panels count.
describe('the words of the panels of the book with the live candle', () => {
  it('write the book of the live candle after a scroll that keeps it on the screen', async () => {
    putIndicators('book-depth');
    const good = bookRoute();
    routes((request) => {
      if (new URL(request.url).searchParams.has('before')) {
        return good(request);
      }

      const times = candlesBefore(fourteen, 72).map((item) => Number(item.openTime));
      return json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        candles: [
          ...times.map((time) => bookCandle(time)),
          bookCandle(fourteen, {}, 9_900_000, 8_800_000),
        ],
      });
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    act(() =>
      FakeEventSource.last().send('candle', {
        openTime: fourteen,
        open: 236,
        high: 237,
        low: 235,
        close: 236,
        volume: 12,
        closed: false,
        updatedAt: fourteen + 60_000,
      }),
    );
    await waitFor(() =>
      expect(drawn.paneLabels).toContain('Глубина стакана ±1 % · 9.9 / 8.8 млн $'),
    );

    act(() => {
      drawn.logicalRange = { from: 450, to: 500 };
      drawn.rangeChange?.({ from: 450, to: 500 });
    });

    await waitFor(() =>
      expect(drawn.paneLabels).toContain('Глубина стакана ±1 % · 9.9 / 8.8 млн $'),
    );
    expect(drawn.paneLabels).not.toContain('Глубина стакана ±1 % · 11.5 / 21.4 млн $');
  });

  // The reviewer's question: a row of the book at a time without a candle adds no point to the time scale.
  it('puts no point of the book where the chart has no candle', () => {
    const times = candlesBefore(fourteen, 3).map((candle) => Number(candle.openTime));
    const data = {
      candles: candlesBefore(fourteen, 3).filter((_, index) => index !== 1),
      live: null,
      orderBook: times.map((time) => bookCandle(time)),
    } as unknown as ChartData;

    const [bids] = bookDrawings['book-spread']!.points(data, {});

    expect(bids?.map((point) => Number(point.time) * 1000)).toEqual([times[0], times[2]]);
  });
});

// Owner's decision 2026-12-12 («Да, держать минуту»): the first page of the book on 1d is kept a minute by the server, so
// the page asks it again every minute, not every 5 seconds; the other timeframes as before.
describe('the renewal of the first page of the book of the panels', () => {
  const firstPages = (requests: readonly Request[]) =>
    requests
      .map((request) => new URL(request.url))
      .filter(
        (url) => url.pathname.endsWith('/chart/order-book') && !url.searchParams.has('before'),
      ).length;

  it('asks the first page of 1d again after a minute, not before', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      putIndicators('book-depth');
      const requests = routes();
      renderApp('/market/SOLUSDT?timeframe=1d');
      await waitFor(() => expect(firstPages(requests)).toBe(1));

      await act(() => vi.advanceTimersByTimeAsync(30_000));
      expect(firstPages(requests)).toBe(1);

      await act(() => vi.advanceTimersByTimeAsync(31_000));
      await waitFor(() => expect(firstPages(requests)).toBe(2));
    } finally {
      vi.useRealTimers();
    }
  });

  it('asks the first page of 1h again after 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      putIndicators('book-depth');
      const requests = routes();
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(firstPages(requests)).toBe(1));

      await act(() => vi.advanceTimersByTimeAsync(5_100));
      await waitFor(() => expect(firstPages(requests)).toBe(2));
    } finally {
      vi.useRealTimers();
    }
  });
});
