import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createChart } from 'lightweight-charts';

import type { ChartCandle, MarketPair, PairOrderBook } from '@/api/market';
import { drawn, nextFrame, resetDrawn, scrollChart } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { pair, share } from '@/test/market';
import { bookNow, endedWall, orderBookOf, wall, wallsPageOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

const hour = 3_600_000;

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

const chartRoute: FakeRoute = (request) => {
  const query = new URL(request.url).searchParams;
  const before = Number(query.get('before') ?? bookNow);
  return json({
    symbol: 'SOLUSDT',
    timeframe: query.get('timeframe'),
    loading: false,
    candles: candlesBefore(before, 500),
    funding: [],
    historyEnd: false,
  });
};

/** The page of SOLUSDT with its book from `book`, or from {@link orderBookOf} for every step. */
function routes(
  book: FakeRoute = () => json(orderBookOf()),
  extra: Record<string, FakeRoute> = {},
) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': chartRoute,
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/order-book': book,
    ...extra,
  });
}

const bookReads = (requests: readonly Request[]) =>
  requests
    .map((request) => new URL(request.url))
    .filter((url) => url.pathname === '/api/market/pairs/SOLUSDT/order-book');

function tabNames(): string[] {
  return within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
    .getAllByRole('tab')
    .map((tab) => (tab.textContent ?? '').replace(/\s*\d+$/, '').trim());
}

function openTab(): string {
  return (
    within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
      .getAllByRole('tab')
      .find((item) => item.getAttribute('aria-selected') === 'true')?.textContent ?? ''
  );
}

/** The tile of the tab named `name`: its value and the line under it. */
async function tile(name: string): Promise<{ value: string; note: string }> {
  const group = await screen.findByRole('group', { name });
  return {
    value: within(group).getByLabelText('Значение').textContent ?? '',
    note: within(group).queryByLabelText('Подробно')?.textContent ?? '',
  };
}

/** The rows of the table «Стены стакана», each its cells. */
function wallRows(): string[][] {
  const table = screen.getByRole('table', { name: 'Стены стакана' });
  return within(table)
    .getAllByRole('row')
    .slice(1)
    .map((row) =>
      within(row)
        .getAllByRole('cell')
        .map((cell) => cell.textContent ?? ''),
    );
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

// Change add-pair-order-book, task 2.1: spec pair-page-layout «Вкладки страницы пары» (MODIFIED).
describe('the tab «Стакан» in the row of the tabs', () => {
  it('stands between «Ликвидации» and «Фандинг»', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await screen.findByRole('tablist', { name: 'Вкладки пары' });
    expect(tabNames()).toEqual([
      'Идеи',
      'Окна',
      'Ликвидации',
      'Стакан',
      'Фандинг',
      'Спот и монета',
    ]);
  });

  // Scenario «Вкладка «Стакан»».
  it('opens «Стакан» under the chart, puts it in the address and leaves the chart where it stands', async () => {
    routes();
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await scrollChart({ from: 300, to: 340 });
    const charts = vi.mocked(createChart).mock.calls.length;

    await userEvent.click(screen.getByRole('tab', { name: 'Стакан' }));

    expect(openTab()).toContain('Стакан');
    expect(screen.getByRole('tabpanel', { name: 'Стакан' })).toBeInTheDocument();
    expect(history.location.search).toContain('tab=book');
    await nextFrame();
    expect(vi.mocked(createChart).mock.calls.length).toBe(charts);
    expect(drawn.logicalRange).toEqual({ from: 300, to: 340 });
  });

  // Scenario «Стакан у акции».
  it('is not in the row of a share, and its address opens «Идеи»', async () => {
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/strategies': () => json([]),
      'GET /api/market/pairs/SBER': () =>
        json(share('SBER', 'Сбер Банк', { price: 301.5 }) satisfies MarketPair),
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
    });
    const { history } = renderApp('/market/SBER?timeframe=4h&tab=book');

    await screen.findByLabelText('Название');
    await waitFor(() => expect(openTab()).toContain('Идеи'));
    expect(tabNames()).not.toContain('Стакан');
    await waitFor(() => expect(history.location.search).not.toContain('tab='));
    expect(requests.map((request) => new URL(request.url).pathname)).not.toContain(
      '/api/market/pairs/SBER/order-book',
    );
  });
});

// Spec pair-order-book «Источник книги».
describe('the reads of the book of a pair', () => {
  // Scenario «Вкладка открыта».
  it('asks the book every 5 seconds while «Стакан» is open and every 15 seconds while it is not', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const requests = routes();
    renderApp('/market/SOLUSDT?tab=book');
    await screen.findByRole('group', { name: 'Открытых стен' });
    const opened = bookReads(requests).length;

    await act(() => vi.advanceTimersByTimeAsync(10_100));
    expect(bookReads(requests).length - opened).toBe(2);

    await userEvent.click(screen.getByRole('tab', { name: /^Идеи/ }));
    await act(() => vi.advanceTimersByTimeAsync(200));
    const closed = bookReads(requests).length;
    await act(() => vi.advanceTimersByTimeAsync(14_000));
    expect(bookReads(requests).length - closed).toBe(0);
    await act(() => vi.advanceTimersByTimeAsync(1_500));
    expect(bookReads(requests).length - closed).toBe(1);
  });
});

// Spec pair-order-book «Наименьший размер стены».
describe('the smallest size of a wall', () => {
  // Scenario «Ступени SOLUSDT».
  it('offers the four steps of the threshold, the first chosen', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    const choice = await screen.findByRole('combobox', { name: 'Наименьший размер стены' });
    expect(
      within(choice)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['≥ 0.81 млн $', '≥ 1.6 млн $', '≥ 4.1 млн $', '≥ 8.1 млн $']);
    expect((choice as HTMLSelectElement).selectedIndex).toBe(0);
  });

  // Scenario «Подняли ступень».
  it('asks the book of the step chosen and shows its tiles and walls', async () => {
    const larger = [wall('ask', 243, 1_700_000), wall('bid', 233, 3_100_000)];
    const requests = routes((request) =>
      new URL(request.url).searchParams.get('step') === '2'
        ? json(
            orderBookOf({
              step: 2,
              walls: larger,
              tiles: { ...orderBookOf().tiles!, open: 2, nearestAsk: larger[0] ?? null },
            }),
          )
        : json(
            orderBookOf({
              walls: [wall('ask', 240, 900_000), ...larger],
              tiles: { ...orderBookOf().tiles!, open: 3 },
            }),
          ),
    );
    renderApp('/market/SOLUSDT?tab=book');
    await waitFor(async () => expect((await tile('Открытых стен')).value).toBe('3'));

    await userEvent.selectOptions(
      screen.getByRole('combobox', { name: 'Наименьший размер стены' }),
      '≥ 1.6 млн $',
    );

    await waitFor(async () => expect((await tile('Открытых стен')).value).toBe('2'));
    expect(wallRows().filter((row) => !row[0]?.startsWith('цена'))).toHaveLength(2);
    expect(bookReads(requests).some((url) => url.searchParams.get('step') === '2')).toBe(true);
  });
});

// Spec pair-order-book «Полоса «Глубина стакана»».
describe('the band «Глубина стакана»', () => {
  // Scenario «Все полосы видны».
  it('writes the bids green and the asks red in each of the four bands', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    const band = await screen.findByRole('group', { name: '±1 %' });
    expect(within(band).getByLabelText('Покупки')).toHaveTextContent('11.5 млн $');
    expect(within(band).getByLabelText('Покупки')).toHaveClass('text-ok');
    expect(within(band).getByLabelText('Продажи')).toHaveTextContent('21.4 млн $');
    expect(within(band).getByLabelText('Продажи')).toHaveClass('text-err');
    const depth = screen.getByRole('region', { name: 'Глубина стакана' });
    expect(
      within(depth)
        .getAllByRole('group')
        .map((group) => group.getAttribute('aria-label')),
    ).toEqual(['±0.5 %', '±1 %', '±2 %', '±5 %']);
  });

  // Scenario «Книга BTCUSDT короче полосы».
  it('writes the reach of the book in place of the numbers of a band it does not reach', async () => {
    routes(() =>
      json(
        orderBookOf({
          bidReach: 0.0021,
          askReach: 0.0023,
          bands: [0.5, 1, 2, 5].map((percent) => ({
            percent,
            bid: null,
            ask: null,
            reach: 0.0021,
          })),
        }),
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    const depth = await screen.findByRole('region', { name: 'Глубина стакана' });
    const bands = within(depth).getAllByRole('group');
    expect(bands).toHaveLength(4);
    bands.forEach((band) => {
      expect(band).toHaveTextContent('книга видна до ±0.21 %');
      expect(within(band).queryByLabelText('Покупки')).toBeNull();
    });
  });
});

// Spec pair-order-book «Плитки перевеса и ближайших стен».
describe('the tiles of the shares and of the nearest walls', () => {
  // Scenario «Перевес покупок».
  it('writes the shares of the bids and the asks and their sums', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    expect(await tile('Перевес стен, покупка : продажа')).toEqual({
      value: '62 : 38',
      note: '5.6 млн $ · 3.4 млн $',
    });
  });

  // Scenario «Ближайшая стена продаж».
  it('writes the price of the nearest ask, its distance and its size', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    expect(await tile('Ближайшая стена продаж')).toEqual({
      value: '240.00',
      note: '+0.7 % · 0.8 млн $',
    });
    expect(await tile('Ближайшая стена покупок')).toEqual({
      value: '236.00',
      note: '-1.0 % · 1.6 млн $',
    });
  });

  // Scenario «Стен покупок нет».
  it('writes a dash for the nearest bid without bids, and 0 : 100', async () => {
    const asks = [wall('ask', 240, 800_000)];
    routes(() =>
      json(
        orderBookOf({
          walls: asks,
          tiles: {
            ...orderBookOf().tiles!,
            bidShare: 0,
            askShare: 100,
            bidSum: 0,
            askSum: 800_000,
            nearestBid: null,
            nearestAsk: asks[0] ?? null,
            largest: asks[0] ?? null,
            open: 1,
          },
        }),
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    expect((await tile('Ближайшая стена покупок')).value).toBe('—');
    expect((await tile('Перевес стен, покупка : продажа')).value).toBe('0 : 100');
  });
});

// Spec pair-order-book «Плитки крупнейшей стены и числа стен».
describe('the tiles of the largest wall and of the number of walls', () => {
  // Scenario «Крупнейшая стена».
  it('writes the size of the largest wall and its side, price and age', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    expect(await tile('Крупнейшая стена')).toEqual({
      value: '3.1 млн $',
      note: 'покупка 233.00 · стоит 1 д',
    });
  });

  // Scenario «Движение за час».
  it('writes the open walls and how many were placed and cancelled in the hour', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    expect(await tile('Открытых стен')).toEqual({
      value: '14',
      note: 'за час поставлено 5 · снято 2',
    });
  });
});

// Spec pair-order-book «Таблица «Стены стакана»».
describe('the table «Стены стакана»', () => {
  // Scenario «Пять и пять».
  it('puts the row of the price between the asks and the bids with the gap between the nearest walls', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Стены стакана' });
    const rows = wallRows();
    expect(rows.map((row) => row[0])).toEqual([
      '253.00',
      '250.00',
      '246.50',
      '243.00',
      '240.00',
      'цена 238.42',
      '236.00',
      '233.00',
      '230.00',
      '228.00',
      '225.00',
    ]);
    expect(rows[5]).toContain('между стенами 1.7 %');
    expect(rows[4]?.slice(1)).toEqual(['0.8 млн', '+0.7 %', '6 мин']);
  });

  // Scenario «Срок стены».
  it('writes how long a wall stands in minutes, hours or days', async () => {
    routes(() =>
      json(
        orderBookOf({
          walls: [
            wall('ask', 250, 900_000, 40),
            wall('ask', 245, 900_000, 130),
            wall('ask', 241, 900_000, 50 * 60),
          ],
        }),
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Стены стакана' });
    expect(
      wallRows()
        .slice(0, 3)
        .map((row) => row[3]),
    ).toEqual(['40 мин', '2 ч', '2 д']);
  });

  // Scenario «Стен нет».
  it('has the row of the price only and says that no wall is that large', async () => {
    routes(() =>
      json(
        orderBookOf({
          walls: [],
          gap: null,
          tiles: {
            ...orderBookOf().tiles!,
            open: 0,
            nearestAsk: null,
            nearestBid: null,
            largest: null,
          },
        }),
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Стены стакана' });
    expect(wallRows().map((row) => row[0])).toEqual(['цена 238.42']);
    expect(screen.getByText('Стен такого размера нет')).toBeInTheDocument();
  });

  it('draws the bar of a wall as its share of the largest wall', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=book');

    const table = await screen.findByRole('table', { name: 'Стены стакана' });
    const bars = within(table).getAllByTestId('wall-bar');
    // 2.4 million of 3.1 is 77 %.
    expect(bars[2]?.style.width).toBe(`${(2_400_000 / 3_100_000) * 100}%`);
    expect(bars[6]?.style.width).toBe('100%');
  });
});

// Spec pair-order-book «Вкладка без книги».
describe('the tab without a book', () => {
  // Scenario «Сервис данных не ответил».
  it('says that the book is not read, keeps the chart and «Идеи», and asks again in 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const requests = routes(() => json({ status: 502, detail: 'Сервис данных не отвечает' }, 502));
    renderApp('/market/SOLUSDT?tab=book');

    // The read is tried twice, a second apart, before it fails.
    expect(
      await screen.findByText('Стакан сейчас не читается', {}, { timeout: 3_000 }),
    ).toBeInTheDocument();
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    const asked = bookReads(requests).length;
    await act(() => vi.advanceTimersByTimeAsync(5_100));
    expect(bookReads(requests).length).toBeGreaterThan(asked);

    await userEvent.click(screen.getByRole('tab', { name: /^Идеи/ }));
    const ideas = await screen.findByRole('tabpanel', { name: 'Идеи' });
    // Review of groups 1–2: the panel of the ideas works, not only stands.
    expect(await within(ideas).findByText('Идей по этой паре ещё не было.')).toBeInTheDocument();
  });

  it('says the same of a book that is not collected', async () => {
    routes(() =>
      json(
        orderBookOf({
          time: null,
          mid: null,
          bands: [],
          wallThreshold: null,
          steps: [],
          tiles: null,
          gap: null,
          walls: [],
        }) satisfies PairOrderBook,
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    expect(await screen.findByText('Стакан сейчас не читается')).toBeInTheDocument();
  });

  // Scenario «Первый час сбора».
  it('shows the depth and says that the walls come within a minute', async () => {
    routes(() =>
      json(orderBookOf({ wallThreshold: null, steps: [], tiles: null, gap: null, walls: [] })),
    );
    renderApp('/market/SOLUSDT?tab=book');

    expect(await screen.findByRole('region', { name: 'Глубина стакана' })).toBeInTheDocument();
    expect(screen.getByText('Стены появятся в течение минуты')).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Открытых стен' })).toBeNull();
    expect(screen.queryByRole('table', { name: 'Стены стакана' })).toBeNull();
  });
});

/** The rows of the table «Открытые / История», each its cells. */
function historyRows(): string[][] {
  const table = screen.getByRole('table', { name: 'Открытые / История' });
  return within(table)
    .getAllByRole('row')
    .slice(1)
    .map((row) =>
      within(row)
        .getAllByRole('cell')
        .map((cell) => cell.textContent ?? ''),
    );
}

/** Opens the view of the table named `name` («Открытые …» or «История …»). */
async function openView(name: RegExp): Promise<void> {
  const views = await screen.findByRole('group', { name: 'Вид стен' });
  await userEvent.click(within(views).getByRole('button', { name }));
}

// Spec pair-order-book «Таблица «Открытые / История»», «Статус стены», «Вкладка без книги».
describe('the table «Открытые / История»', () => {
  // Scenario «Частично исполненная стена».
  it('shows the open walls from the largest with what was placed, remains and was filled', async () => {
    const partial = wall('bid', 233, 3_100_000, 26 * 60, {
      placedUsd: 3_400_000,
      remainingUsd: 3_100_000,
      filledUsd: 300_000,
      fills: 12,
    });
    routes(() => json(orderBookOf({ walls: [wall('ask', 240, 800_000), partial] })), {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () => json(wallsPageOf([])),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Открытые / История' });
    const rows = historyRows();
    expect(rows[0]).toEqual([
      'покупка',
      '233.00',
      '-2.3 %',
      '3.4 млн',
      '3.1 млн',
      '0.3 млн',
      '1 д',
      'стоит',
    ]);
    expect(rows[1]?.[0]).toBe('продажа');
  });

  it('writes the number of the open walls and of the walls of 24 hours on the switch', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(wallsPageOf([endedWall('ask', 239, 1_200_000, 60, 48, 'filled')], { lastDay: 402 })),
    });
    renderApp('/market/SOLUSDT?tab=book');

    const views = await screen.findByRole('group', { name: 'Вид стен' });
    await waitFor(() =>
      expect(
        within(views)
          .getAllByRole('button')
          .map((button) => button.textContent),
      ).toEqual(['Открытые 14', 'История 402']),
    );
  });

  // Scenario «Больше тысячи за сутки».
  it('writes 1000+ for more than a thousand walls in 24 hours', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(wallsPageOf([], { lastDay: 1000, lastDayMore: true })),
    });
    renderApp('/market/SOLUSDT?tab=book');

    expect(await screen.findByRole('button', { name: 'История 1000+' })).toBeInTheDocument();
  });

  // Scenario «Снятая стена» (owner's word 2026-12-12 «Да, показывать»): what remained below the size of a wall is shown.
  it('writes «снята» and what remained of a cancelled wall, with the note on false orders under the history', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(
          wallsPageOf([
            endedWall('ask', 241.5, 2_000_000, 30, 7, 'cancelled', {
              remaining: 100_000 / 241.5,
              remainingUsd: 100_000,
              filled: 100_000 / 241.5,
              filledUsd: 100_000,
              cancelled: 1_800_000 / 241.5,
              cancelledUsd: 1_800_000,
            }),
          ]),
        ),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await openView(/^История/);
    await waitFor(() => expect(historyRows()[0]?.[7]).toBe('снята'));
    expect(historyRows()[0]).toEqual([
      'продажа',
      '241.50',
      '+1.3 %',
      '2.0 млн',
      '0.1 млн',
      '0.1 млн',
      '7 мин',
      'снята',
    ]);
    expect(
      screen.getByText('Снятая стена, которую почти не исполнили, — признак ложной заявки'),
    ).toBeInTheDocument();
  });

  // Scenario «Потерянная стена».
  it('writes «потеряна» with a hint that the collection of the book broke off and the end is not seen', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(wallsPageOf([endedWall('bid', 230, 900_000, 90, 20, 'lost')])),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await openView(/^История/);
    const table = await screen.findByRole('table', { name: 'Открытые / История' });
    const status = await within(table).findByText('потеряна');
    // The owner's word of 2026-12-12: the collection of the book broke off — a break, a new snapshot, a restart.
    expect(status.getAttribute('title')).toBe('сбор книги прерывался, конец стены не виден');
  });

  it('writes the words of the other ends', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(
          wallsPageOf([
            endedWall('ask', 239, 1_200_000, 60, 48, 'filled'),
            endedWall('ask', 245, 1_200_000, 80, 30, 'outOfView'),
            wall('bid', 233, 3_100_000, 26 * 60),
          ]),
        ),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await openView(/^История/);
    await waitFor(() =>
      expect(historyRows().map((row) => row[7])).toEqual(['исполнена', 'ушла из стакана', 'стоит']),
    );
    expect(historyRows()[0]?.[6]).toBe('48 мин');
  });

  // Scenario «Вторая страница истории».
  it('opens the second page of the history, the walls 51 to 100', async () => {
    const page = (number: number) =>
      wallsPageOf(
        Array.from({ length: 50 }, (_, index) =>
          endedWall(
            'ask',
            240 + ((number - 1) * 50 + index) / 100,
            900_000,
            (number - 1) * 50 + index + 10,
            5,
            'cancelled',
          ),
        ),
        { next: number < 3 ? `cursor-${number}` : null, lastDay: 120 },
      );
    const requests = routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': (request) =>
        json(page(Number(new URL(request.url).searchParams.get('after')?.split('-')[1] ?? 0) + 1)),
    });
    renderApp('/market/SOLUSDT?tab=book');
    await openView(/^История/);
    await waitFor(() => expect(historyRows()[0]?.[1]).toBe('240.00'));

    await userEvent.click(screen.getByRole('button', { name: 'Дальше' }));

    await waitFor(() => expect(historyRows()[0]?.[1]).toBe('240.50'));
    expect(historyRows().at(-1)?.[1]).toBe('240.99');
    const asked = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/order-book/walls'));
    // Second review, finding J: the second page is asked after the cursor of the first.
    expect(asked.at(-1)?.searchParams.get('after')).toBe('cursor-1');

    await userEvent.click(screen.getByRole('button', { name: 'Назад' }));

    await waitFor(() => expect(historyRows()[0]?.[1]).toBe('240.00'));
  });

  // Third review, finding N: while the next page is read the table shows the old one; «Дальше» and «Назад» wait.
  it('does not page on the walls of the page before while the next one is read', async () => {
    const page = (number: number) =>
      wallsPageOf(
        Array.from({ length: 50 }, (_, index) =>
          endedWall(
            'ask',
            240 + ((number - 1) * 50 + index) / 100,
            900_000,
            index + 10,
            5,
            'cancelled',
          ),
        ),
        { next: `cursor-${number}`, lastDay: 120 },
      );
    let release: (() => void) | undefined;
    const requests = routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': (request) => {
        const number =
          Number(new URL(request.url).searchParams.get('after')?.split('-')[1] ?? 0) + 1;
        return number === 1
          ? json(page(1))
          : new Promise<Response>((resolve) => {
              release = () => resolve(json(page(number)));
            });
      },
    });
    renderApp('/market/SOLUSDT?tab=book');
    await openView(/^История/);
    await waitFor(() => expect(historyRows()[0]?.[1]).toBe('240.00'));

    await userEvent.click(screen.getByRole('button', { name: 'Дальше' }));
    await waitFor(() => expect(release).toBeDefined());
    await userEvent.click(screen.getByRole('button', { name: 'Дальше' }));
    release?.();

    await waitFor(() => expect(historyRows()[0]?.[1]).toBe('240.50'));
    expect(screen.getByText('Страница 2')).toBeInTheDocument();
    const asked = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/order-book/walls'))
      .map((url) => url.searchParams.get('after'));
    expect(asked.filter((after) => after === 'cursor-1')).toHaveLength(1);
  });

  // Scenario «История ещё не накопилась».
  it('says that the history gathers from the start of the collection while no wall has ended', async () => {
    routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(wallsPageOf([wall('bid', 233, 3_100_000, 26 * 60)])),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await openView(/^История/);
    expect(await screen.findByText('История копится с начала сбора книги')).toBeInTheDocument();
  });

  // Requirement «Наименьший размер стены»: the history is that of the step chosen.
  it('asks the history of the step chosen', async () => {
    const requests = routes(undefined, {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () => json(wallsPageOf([])),
    });
    renderApp('/market/SOLUSDT?tab=book');
    await openView(/^История/);

    await userEvent.selectOptions(
      screen.getByRole('combobox', { name: 'Наименьший размер стены' }),
      '≥ 4.1 млн $',
    );

    await waitFor(() => {
      const asked = requests
        .map((request) => new URL(request.url))
        .filter((url) => url.pathname.endsWith('/order-book/walls'));
      expect(asked.at(-1)?.searchParams.get('step')).toBe('5');
    });
  });
});

// Review of groups 1–2 of the main session.
describe('the review of the tab «Стакан»', () => {
  // Finding 1: the row of the price writes the mid with its own digits, not those of the walls.
  it('writes the mid of a cheap coin in the row of the price with all its digits', async () => {
    routes(() => json(orderBookOf({ mid: 0.010345, walls: [], gap: null })));
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Стены стакана' });
    expect(wallRows()[0]?.[0]).toBe('цена 0.010345');
  });

  it('writes the mid with more digits than the walls have', async () => {
    routes(() =>
      json(
        orderBookOf({
          mid: 0.12345,
          walls: [wall('ask', 0.13, 900_000), wall('bid', 0.12, 900_000)],
        }),
      ),
    );
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Стены стакана' });
    expect(wallRows().map((row) => row[0])).toEqual(['0.13', 'цена 0.12345', '0.12']);
  });

  // Finding 2: the step chosen holds while the tab is open, the timeframe of the chart changed.
  it('keeps the step chosen when the timeframe of the chart changes', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h&tab=book');
    await userEvent.selectOptions(
      await screen.findByRole('combobox', { name: 'Наименьший размер стены' }),
      '≥ 4.1 млн $',
    );

    const before = bookReads(requests).length;
    await userEvent.click(
      within(screen.getByRole('radiogroup', { name: 'Таймфрейм' })).getByRole('radio', {
        name: '4h',
      }),
    );

    await waitFor(() =>
      expect(
        (screen.getByRole('combobox', { name: 'Наименьший размер стены' }) as HTMLSelectElement)
          .value,
      ).toBe('5'),
    );
    await waitFor(() =>
      expect(
        bookReads(requests)
          .slice(before)
          .some((url) => url.searchParams.get('step') === '5'),
      ).toBe(true),
    );
  });

  // Finding 3: the choice shows at once, while the book of the new step is read.
  it('shows the step chosen while its book is read', async () => {
    routes((request) =>
      new URL(request.url).searchParams.get('step') === '2'
        ? new Promise<Response>(() => undefined)
        : json(orderBookOf()),
    );
    renderApp('/market/SOLUSDT?tab=book');
    const choice = await screen.findByRole('combobox', { name: 'Наименьший размер стены' });

    await userEvent.selectOptions(choice, '≥ 1.6 млн $');

    await new Promise((resolve) => setTimeout(resolve, 200));
    expect((choice as HTMLSelectElement).value).toBe('2');
  });
});

// The owner's word of 2026-12-12 (spec «Таблица «Открытые / История»», scenario «Свежая стена не в истории»): the history
// holds the walls of 5 minutes and longer; a younger open wall is in «Открытые» only. The floor is the service's: the
// page shows the book and the history as they come.
describe('a fresh wall', () => {
  it('is in «Открытые» and not in «История»', async () => {
    const fresh = wall('bid', 236, 1_600_000, 3);
    routes(() => json(orderBookOf({ walls: [fresh] })), {
      'GET /api/market/pairs/SOLUSDT/order-book/walls': () =>
        json(wallsPageOf([endedWall('ask', 239, 1_200_000, 60, 48, 'filled')])),
    });
    renderApp('/market/SOLUSDT?tab=book');

    await screen.findByRole('table', { name: 'Открытые / История' });
    expect(historyRows().map((row) => row[1])).toEqual(['236.00']);
    await openView(/^История/);
    await waitFor(() => expect(historyRows().map((row) => row[1])).toEqual(['239.00']));
  });
});

// Second review, finding H (design.md: the choice holds while the tab is open).
describe('the step chosen after leaving the tab', () => {
  const choice = () =>
    screen.getByRole('combobox', { name: 'Наименьший размер стены' }) as HTMLSelectElement;

  it('goes back to the first step when another tab was opened, by a click or by the address', async () => {
    routes();
    const { history } = renderApp('/market/SOLUSDT?tab=book');
    await userEvent.selectOptions(
      await screen.findByRole('combobox', { name: 'Наименьший размер стены' }),
      '≥ 4.1 млн $',
    );

    await userEvent.click(screen.getByRole('tab', { name: /^Идеи/ }));
    await userEvent.click(screen.getByRole('tab', { name: 'Стакан' }));
    await waitFor(() => expect(choice().value).toBe('1'));

    await userEvent.selectOptions(choice(), '≥ 4.1 млн $');
    act(() => history.push('/market/SOLUSDT?tab=funding'));
    await screen.findByRole('tabpanel', { name: 'Фандинг' });
    act(() => history.push('/market/SOLUSDT?tab=book'));
    await waitFor(() => expect(choice().value).toBe('1'));
  });

  it('goes back to the first step after another pair', async () => {
    routes();
    const { history } = renderApp('/market/SOLUSDT?tab=book');
    await userEvent.selectOptions(
      await screen.findByRole('combobox', { name: 'Наименьший размер стены' }),
      '≥ 4.1 млн $',
    );

    act(() => history.push('/market/BTCUSDT?tab=book'));
    await screen.findByText('Пары BTCUSDT нет');
    act(() => history.push('/market/SOLUSDT?tab=book'));

    await waitFor(() => expect(choice().value).toBe('1'));
  });
});
