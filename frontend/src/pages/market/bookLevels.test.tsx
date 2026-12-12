import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { BookWall, PairOrderBook } from '@/api/market';
import { resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { pair, share } from '@/test/market';
import { bookNow, orderBookOf, wall } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

const hour = 3_600_000;

/** The key levels of SOLUSDT: the high of 24 hours 241.10 and the low 229.30 (spec pair-summary «Ключевые уровни по свечам»). */
function indicatorsOf() {
  const level = (price: number, side: string, days: number) => ({
    price,
    distance: price / 238.42 - 1,
    marks: [{ side, days }],
  });
  return {
    symbol: 'SOLUSDT',
    loading: false,
    price: 238.42,
    levels: [level(241.1, 'high', 1), level(229.3, 'low', 1)],
    rsi: [{ timeframe: '1h', value: 54 }],
    sma50: null,
    sma200: null,
    order: null,
    againstBtc: null,
    volatility: null,
    btcVolatility: null,
    rsiPlace: null,
    yearDays: 365,
    interestPlace: null,
  };
}

/** The walls of scenario «Стены и максимум суток»: asks 240.00 of 0.8 million and 246.50 of 2.4, a bid 236.00 of 1.6. */
const scenarioWalls: BookWall[] = [
  wall('ask', 246.5, 2_400_000, 180),
  wall('ask', 240, 800_000, 6),
  wall('bid', 236, 1_600_000, 120),
];

function routes(book: FakeRoute, extra: Record<string, FakeRoute> = {}, symbol = 'SOLUSDT') {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': () =>
      json({
        symbol,
        timeframe: '1h',
        loading: false,
        candles: Array.from({ length: 50 }, (_, index) => ({
          openTime: bookNow - (50 - index) * hour,
          open: 237,
          high: 239,
          low: 236,
          close: 238,
          volume: 10,
          buyVolume: 6,
        })),
        funding: [],
        historyEnd: true,
      }),
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/indicators': () => json(indicatorsOf()),
    'GET /api/market/pairs/SOLUSDT/order-book': book,
    ...extra,
  });
}

const bookWith = (walls: BookWall[], overrides: Partial<PairOrderBook> = {}) =>
  orderBookOf({ wallThreshold: 750_000, walls, ...overrides });

/** The rows of «Ключевые уровни», each its cells: distance, name — with the line under it of a wall —, price. */
function levelRows(): string[][] {
  const block = within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole(
    'region',
    { name: 'Ключевые уровни' },
  );
  return within(block)
    .getAllByRole('listitem')
    .map((item) => [...item.children].map((cell) => cell.textContent ?? ''));
}

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

// Change add-pair-order-book, task 4.1: spec pair-summary «Стены в ключевых уровнях».
describe('the walls in the key levels', () => {
  // Scenario «Стены и максимум суток».
  it('stands the nearest walls among the levels of the candles by price, with the price now between them', async () => {
    routes(() => json(bookWith(scenarioWalls)));
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(levelRows()).toEqual([
        ['+3.4 %', 'Стена продажстакан · 2.4 млн $ · стоит 3 ч', '246.50'],
        ['+1.1 %', 'макс 24 ч', '241.10'],
        ['+0.7 %', 'Стена продажстакан · 0.8 млн $ · стоит 6 мин', '240.00'],
        ['сейчас', 'Текущая цена', '238.42'],
        ['-1.0 %', 'Стена покупокстакан · 1.6 млн $ · стоит 2 ч', '236.00'],
        ['-3.8 %', 'мин 24 ч', '229.30'],
      ]),
    );
  });

  // Scenario «Пять стен продаж».
  it('shows the three asks nearest to the price of five', async () => {
    routes(() =>
      json(
        bookWith([
          wall('ask', 260, 900_000),
          wall('ask', 255, 900_000),
          wall('ask', 250, 900_000),
          wall('ask', 245, 900_000),
          wall('ask', 240, 900_000),
        ]),
      ),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(
        levelRows()
          .filter((row) => row[1]?.startsWith('Стена'))
          .map((row) => row[2]),
      ).toEqual(['250.00', '245.00', '240.00']),
    );
  });

  // Requirement: walls not smaller than the threshold of the pair only.
  it('leaves out the walls smaller than the threshold of the pair', async () => {
    routes(() => json(bookWith([wall('ask', 240, 700_000), wall('ask', 245, 900_000)])));
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(
        levelRows()
          .filter((row) => row[1]?.startsWith('Стена'))
          .map((row) => row[2]),
      ).toEqual(['245.00']),
    );
  });

  // Scenario «Книга не читается».
  it('shows the levels of the candles only, without a word of the failure, when the book fails', async () => {
    routes(() => json({ status: 502, detail: 'Сервис данных не отвечает' }, 502));
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(levelRows()).toHaveLength(3));
    expect(levelRows().map((row) => row[1])).toEqual(['макс 24 ч', 'Текущая цена', 'мин 24 ч']);
    const block = within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole(
      'region',
      { name: 'Ключевые уровни' },
    );
    expect(block).not.toHaveTextContent(/не читается|не отвечает|ошибк/i);
  });

  // Scenario «Акция».
  it('has no rows of walls on a share', async () => {
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/strategies': () => json([]),
      'GET /api/market/pairs/SBER': () => json(share('SBER', 'Сбер Банк', { price: 301.5 })),
      'GET /api/market/pairs/SBER/chart': () =>
        json({
          symbol: 'SBER',
          timeframe: '4h',
          loading: false,
          candles: [],
          funding: [],
          historyEnd: true,
        }),
      'GET /api/market/pairs/SBER/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
      'GET /api/market/pairs/SBER/indicators': () =>
        json({ ...indicatorsOf(), symbol: 'SBER', price: 301.5 }),
      'GET /api/market/pairs/SBER/order-book': () => json(bookWith(scenarioWalls)),
    });
    renderApp('/market/SBER?timeframe=4h');

    await screen.findByLabelText('Название');
    await waitFor(() =>
      expect(
        within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
          name: 'Ключевые уровни',
        }),
      ).toBeInTheDocument(),
    );
    expect(requests.map((request) => new URL(request.url).pathname)).not.toContain(
      '/api/market/pairs/SBER/order-book',
    );
    expect(screen.queryByText(/^Стена /)).toBeNull();
  });
});

// Second review, finding I: the walls do not wait for the levels of the candles.
describe('the walls in the key levels without the levels of the candles', () => {
  it('shows the walls while the levels of the candles still load', async () => {
    routes(() => json(bookWith(scenarioWalls)), {
      'GET /api/market/pairs/SOLUSDT/indicators': () =>
        json({ ...indicatorsOf(), loading: true, levels: [] }),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(levelRows().map((row) => row[2])).toEqual(['246.50', '240.00', '238.42', '236.00']),
    );
  });

  it('shows the walls when the levels of the candles failed', async () => {
    routes(() => json(bookWith(scenarioWalls)), {
      'GET /api/market/pairs/SOLUSDT/indicators': () => json({ status: 502, detail: 'нет' }, 502),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(
      () =>
        expect(levelRows().map((row) => row[2])).toEqual(['246.50', '240.00', '238.42', '236.00']),
      { timeout: 3_000 },
    );
  });
});

// Spec pair-summary «Обновление стен в ключевых уровнях».
describe('the renewal of the walls in the key levels', () => {
  // Scenario «Стену сняли».
  it('drops the row of a cancelled wall within 15 seconds and keeps the highs and lows', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    let walls = scenarioWalls;
    routes(() => json(bookWith(walls)));
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(levelRows().map((row) => row[2])).toContain('240.00'));
    const candles = levelRows().filter((row) => !row[1]?.startsWith('Стена'));

    walls = scenarioWalls.filter((item) => item.price !== 240);
    await act(() => vi.advanceTimersByTimeAsync(15_100));

    await waitFor(() => expect(levelRows().map((row) => row[2])).not.toContain('240.00'));
    expect(levelRows().filter((row) => !row[1]?.startsWith('Стена'))).toEqual(candles);
  });

  it('keeps the walls of the threshold while the tab «Стакан» shows a larger step', async () => {
    const requests = routes((request) =>
      new URL(request.url).searchParams.get('step') === '5'
        ? json(bookWith([], { step: 5 }))
        : json(bookWith(scenarioWalls)),
    );
    renderApp('/market/SOLUSDT?tab=book');
    const choice = await screen.findByRole('combobox', { name: 'Наименьший размер стены' });
    await waitFor(() =>
      expect(levelRows().filter((row) => row[1]?.startsWith('Стена'))).toHaveLength(3),
    );

    await userEvent.selectOptions(choice, '≥ 4.1 млн $');

    await waitFor(() =>
      expect(
        requests.some((request) => new URL(request.url).searchParams.get('step') === '5'),
      ).toBe(true),
    );
    expect(levelRows().filter((row) => row[1]?.startsWith('Стена'))).toHaveLength(3);
  });
});
