import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createChart } from 'lightweight-charts';

import type { Idea } from '@/api/ideas';
import type { ChartCandle } from '@/api/market';
import type { RiskState } from '@/api/risk';
import type { Trade } from '@/api/trades';
import { chartColors } from '@/preview/CandleChart';
import { drawn, nextFrame, resetDrawn, scrollChart } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { idea, ideaPage, scannerState } from '@/test/ideas';
import { putIndicators } from '@/test/indicators';
import { pair, share, windowsOfSol } from '@/test/market';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import { preview, riskState, trade, tradePage } from '@/test/trades';

import { liquidationColors } from './chartPanels';
import { currentRefreshMs } from './pair/useChartLiquidations';

const hour = 3_600_000;
const fourteen = Date.UTC(2026, 10, 22, 14);

/** `count` closed candles of the timeframe ending before `before`: the last one opened at `before - step`. */
function candlesBefore(before: number, step: number, count: number, close = 236): ChartCandle[] {
  return Array.from({ length: count }, (_, index) => ({
    openTime: before - (count - index) * step,
    open: close - 1,
    high: close + 1,
    low: close - 2,
    close,
    volume: 10,
    buyVolume: 6,
  }));
}

/** A page of 500 candles before the moment asked, with two payments, and more history before it. */
function chartPage(request: Request, step = hour) {
  const query = new URL(request.url).searchParams;
  const before = Number(query.get('before') ?? fourteen);
  return {
    symbol: 'SOLUSDT',
    timeframe: query.get('timeframe'),
    loading: false,
    candles: candlesBefore(before, step, 500),
    funding: [
      { time: before - 16 * hour, value: 0.0001 },
      { time: before - 8 * hour, value: -0.00004 },
    ],
    historyEnd: false,
  };
}

function chartRoute(step = hour): FakeRoute {
  return (request) => json(chartPage(request, step));
}

/** The open interest of the window of a page of the chart (task 19.7): a point of 24 000 coins on every candle. */
function interestRoute(step = hour): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const before = Number(query.get('before') ?? fourteen);
    return json({
      symbol: 'SOLUSDT',
      timeframe: query.get('timeframe'),
      loading: false,
      openInterest: candlesBefore(before, step, 500).map((candle) => ({
        time: candle.openTime,
        value: 24_000,
        open: 24_000,
        high: 24_000,
        low: 24_000,
      })),
    });
  };
}

/**
 * The long/short ratio of the window of a page of the chart (change redesign-pair-page): 58.12 % longs on every candle, but
 * 57.31 % on the last one.
 */
function longShortChartRoute(step = hour, firstEnd: () => number = () => fourteen): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const end = query.get('before');
    const before = end === null ? firstEnd() : Number(end);
    const candles = candlesBefore(before, step, 500);
    return json({
      symbol: 'SOLUSDT',
      timeframe: query.get('timeframe'),
      loading: false,
      points: candles.map((candle, index) => ({
        time: candle.openTime,
        value: index === candles.length - 1 ? 0.5731 : 0.5812,
      })),
    });
  };
}

/** The long/short ratio of the pair (change redesign-pair-page): its last point `minutesAgo` minutes ago and its windows. */
function longShortOf(
  minutesAgo: number | null,
  changes: (number | null)[] = Array<number | null>(10).fill(0.021),
) {
  return {
    symbol: 'SOLUSDT',
    loading: false,
    ...(minutesAgo === null
      ? {}
      : { last: { time: Date.now() - minutesAgo * 60_000, long: 0.5812, short: 0.4188 } }),
    windows: [5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440].map((minutes, index) => ({
      minutes,
      change: changes[index] ?? null,
    })),
  };
}

/** The liquidations of longs and shorts of a window, and whether a minute of it was heard not wholly. */
type LiquidationWindow = readonly [longs: number, shorts: number, incomplete?: boolean];

/**
 * The liquidations of the ten windows of SOLUSDT (change redesign-pair-page): the day of scenario «Лонгов больше», 6.1 and
 * 3.9 million, and the hour with minutes heard not wholly.
 */
const liquidationWindows: Readonly<Record<number, LiquidationWindow>> = {
  5: [12_000, 0],
  15: [30_000, 5_000],
  30: [50_000, 20_000],
  60: [70_000, 28_000, true],
  240: [310_000, 240_000],
  480: [600_000, 500_000],
  720: [1_100_000, 900_000],
  960: [2_000_000, 1_200_000],
  1200: [3_000_000, 2_000_000],
  1440: [6_100_000, 3_900_000],
};

/** The largest minute of scenario «Крупнейшая минута»: 09:14 in Moscow, 2.4 million of longs in 37 liquidations. */
const nineFourteen = Date.UTC(2026, 10, 22, 6, 14);

/** The liquidations of the pair (change redesign-pair-page): its ten windows and the largest minutes of its day. */
function liquidationsOf(
  options: {
    readonly windows?: Readonly<Record<number, LiquidationWindow>>;
    readonly largest?: readonly {
      time: number;
      longs: number;
      shorts: number;
      count: number;
      incomplete: boolean;
    }[];
  } = {},
) {
  const windows = { ...liquidationWindows, ...options.windows };
  return {
    symbol: 'SOLUSDT',
    loading: false,
    windows: [5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440].map((minutes) => ({
      minutes,
      longs: windows[minutes]![0],
      shorts: windows[minutes]![1],
      incomplete: windows[minutes]![2] ?? false,
    })),
    largest: options.largest ?? [
      { time: nineFourteen, longs: 2_400_000, shorts: 0, count: 37, incomplete: false },
      { time: nineFourteen - 3 * hour, longs: 0, shorts: 540_000, count: 12, incomplete: true },
    ],
  };
}

/**
 * The liquidations of the window of a page of the chart (change redesign-pair-page): every second candle has 100 000 of
 * longs and 50 000 of shorts, the others none; the one before the last was heard not wholly. The first page, asked without
 * an end, ends at `firstEnd` — 14:00 unless the window moved on — and has its current candle too, with `current` of longs
 * and 0.3 million of shorts, as scenario «Каскад лонгов»; none when `current` gives null. `since` is the start of the
 * collection: no candle before it has liquidations (scenario «До начала сбора»).
 */
function liquidationsChartRoute(
  step = hour,
  current: () => number | null = () => 4_200_000,
  firstEnd: () => number = () => fourteen,
  since = 0,
): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const end = query.get('before');
    const before = end === null ? firstEnd() : Number(end);
    const now = current();
    const candles = candlesBefore(before, step, 500).filter(
      (candle) => Number(candle.openTime) >= since,
    );
    return json({
      symbol: 'SOLUSDT',
      timeframe: query.get('timeframe'),
      loading: false,
      candles: [
        ...candles
          .filter((_, index) => index % 2 === 1)
          .map((candle, index, all) => ({
            time: candle.openTime,
            longs: 100_000,
            shorts: 50_000,
            incomplete: index === all.length - 1,
          })),
        ...(end === null && now !== null
          ? [{ time: before, longs: now, shorts: 300_000, incomplete: false }]
          : []),
      ],
    });
  };
}

/**
 * The predicted funding rate of the window of a page of the chart (change redesign-pair-page): 0.0050 % on every candle
 * but 0.0081 % on the one before the last and 0.0100 % on the last, as scenario «Ставка растёт к выплате»; the first page,
 * asked without an end, ends at `firstEnd` and has its current candle too.
 */
function fundingRateRoute(step = hour, firstEnd: () => number = () => fourteen): FakeRoute {
  return (request) => {
    const query = new URL(request.url).searchParams;
    const end = query.get('before');
    const before = end === null ? firstEnd() : Number(end);
    const candles = candlesBefore(before, step, 500);
    return json({
      symbol: 'SOLUSDT',
      timeframe: query.get('timeframe'),
      loading: false,
      // A payment in every eighth candle, the last of them the candle before the last (spec «Прогнозная ставка фандинга»).
      payments: candles.filter((_, index) => index % 8 === 2).map((candle) => candle.openTime),
      points: [
        ...candles.map((candle, index) => ({
          time: candle.openTime,
          value: index === candles.length - 1 ? 0.000081 : 0.00005,
        })),
        ...(end === null ? [{ time: before, value: 0.0001 }] : []),
      ],
    });
  };
}

/** The funding of the pair for its tab (change redesign-pair-page, spec pair-funding-costs). */
function fundingOf(overrides: Record<string, unknown> = {}) {
  return {
    symbol: 'SOLUSDT',
    loading: false,
    rate: 0.0001,
    nextPayment: Date.now() + (2 * 3600 + 27 * 60 + 55) * 1000,
    stepHours: 8,
    periods: [
      { days: 1, sum: 0.000412, count: 3, coveredDays: 1 },
      { days: 7, sum: 0.0021, count: 21, coveredDays: 7 },
      { days: 30, sum: 0.009, count: 90, coveredDays: 30 },
      { days: 365, sum: 0.05, count: 240, coveredDays: 80 },
    ],
    // The payments of 30 days, every 8 hours: the eleventh −0.0450 %, the twenty-first +0.0200 % (spec «График выплат»).
    recent: Array.from({ length: 90 }, (_, index) => ({
      time: fourteen - (90 - index) * 8 * hour,
      rate: index === 10 ? -0.00045 : index === 20 ? 0.0002 : 0.0001,
      accumulated7d: 0.0021,
    })),
    ...overrides,
  };
}

/**
 * A page of the payments of the pair, 50 a page from 400, the newest first: the second of the first page is high,
 * `+0.0450 %`, the third negative.
 */
function paymentsRoute(): FakeRoute {
  return (request) => {
    const page = Number(new URL(request.url).searchParams.get('page') ?? 1);
    return json({
      symbol: 'SOLUSDT',
      loading: false,
      page,
      pageSize: 50,
      items: Array.from({ length: 50 }, (_, index) => {
        const number = (page - 1) * 50 + index;
        return {
          time: fourteen - (number + 1) * 8 * hour,
          rate: number === 1 ? 0.00045 : number === 2 ? -0.00004 : 0.0001,
          // Spec «Колонки таблицы выплат»: the rate of a year, the sum of 7 days and the price; the fourth without a candle.
          annual: number === 1 ? 0.49 : number === 2 ? -0.0438 : 0.201,
          accumulated7d: 0.00214,
          price: number === 3 ? null : 237.1,
        };
      }),
      hasMore: page < 8,
    });
  };
}

function routes(ideas: readonly Idea[] = [], extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () =>
      json(
        pair('SOLUSDT', {
          price: 238.42,
          change24h: 0.0437,
          fundingRate: 0.000184,
          nextFunding: null,
        }),
      ),
    'GET /api/market/pairs/SOLUSDT/chart': chartRoute(),
    'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestRoute(),
    'GET /api/market/pairs/SOLUSDT/chart/long-short': longShortChartRoute(),
    'GET /api/market/pairs/SOLUSDT/long-short': () => json(longShortOf(4)),
    'GET /api/market/pairs/SOLUSDT/liquidations': () => json(liquidationsOf()),
    'GET /api/market/pairs/SOLUSDT/chart/liquidations': liquidationsChartRoute(),
    'GET /api/market/pairs/SOLUSDT/chart/funding-rate': fundingRateRoute(),
    'GET /api/market/pairs/SOLUSDT/funding': () => json(fundingOf()),
    'GET /api/market/pairs/SOLUSDT/funding/payments': paymentsRoute(),
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: ideas, total: ideas.length, page: 1, pageSize: 50, filterGone: false }),
    ...extra,
  });
}

/** Opens the catalog of indicators by the button over the chart. */
async function openCatalog(): Promise<HTMLElement> {
  const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
  await userEvent.click(within(controls).getByRole('button', { name: /^Индикаторы/ }));
  return screen.getByRole('dialog', { name: 'Индикаторы' });
}

/** The names of the panels under the candles, from the top, without their values. */
const panelNames = () => drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0]);

/** The open times of the candles at the left and the right edge of the visible logical range of the fake chart. */
function candlesInView(): [number | undefined, number | undefined] {
  const range = drawn.logicalRange;
  if (range === null) {
    throw new Error('The chart shows no range.');
  }

  const at = (index: number) =>
    (drawn.candles[Math.round(index)] as { time: number } | undefined)?.time;
  return [at(range.from), at(range.to)];
}

/**
 * The logical index of the end of the lines of an open idea on the fake chart: the hourly slots after the last candle
 * stand on the time scale one after another.
 */
function lineEnd(): number {
  const last = (drawn.candles.at(-1) as { time: number }).time;
  const end = (drawn.segments[0]!.data.at(-1) as { time: number }).time;
  return drawn.candles.length - 1 + (end - last) / 3600;
}

/**
 * Holds the animation frames as a tab in the background does (task 23.1): what the chart and the page ask for on a frame
 * waits. Returns what lets them go: the frames held run, and the next one after them.
 */
function pauseFrames(): () => Promise<void> {
  const request = globalThis.requestAnimationFrame;
  const cancel = globalThis.cancelAnimationFrame;
  const held = new Map<number, FrameRequestCallback>();
  let next = 0;
  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
    next += 1;
    held.set(next, callback);
    return next;
  });
  vi.stubGlobal('cancelAnimationFrame', (id: number) => held.delete(id));
  return async () => {
    vi.stubGlobal('requestAnimationFrame', request);
    vi.stubGlobal('cancelAnimationFrame', cancel);
    act(() => [...held.values()].forEach((callback) => callback(performance.now())));
    await nextFrame();
  };
}

const chartQueries = (requests: readonly Request[]) =>
  requests
    .map((request) => new URL(request.url))
    .filter((url) => url.pathname === '/api/market/pairs/SOLUSDT/chart')
    .map((url) => url.searchParams);

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Spec market-overview «Страница пары» (task 14.2).
describe('the page of a pair', () => {
  // Scenario «До выплаты».
  it('counts the time to the next payment', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { nextFunding: Date.now() + (hour + 27 * 60_000 + 55_000) + 600 })),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(screen.getByLabelText('До выплаты')).toHaveTextContent(/^01:27:5[45]$/),
    );
    expect(screen.getByLabelText('Цена')).toHaveTextContent('100.00+1.00 % за 24 ч');
  });

  // Scenario «Одна выплата».
  it('puts a dash for the time to the payment when only one payment is known', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    expect(await screen.findByLabelText('До выплаты')).toHaveTextContent('—');
    expect(screen.getByLabelText('Цена')).toHaveTextContent('238.42+4.37 % за 24 ч');
    expect(screen.getByLabelText('Фандинг')).toHaveTextContent('0.0184 %');
  });

  // Scenario «Пары нет».
  // Defect 11 of the stand: until the API says what the symbol is, the page shows that it loads, without the tabs and the
  // layout of a pair — a share would show them wrongly.
  it('shows that it loads, without the tabs and the chart, until the pair answers', async () => {
    let answer: (response: Response) => void = () => undefined;
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });
    renderApp('/market/SOLUSDT');

    expect(await screen.findByRole('status', { name: 'Пара загружается' })).toBeInTheDocument();
    expect(screen.queryByRole('tablist', { name: 'Вкладки пары' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'График' })).toBeNull();
    expect(screen.queryByRole('complementary', { name: 'Колонка пары' })).toBeNull();

    act(() => answer(json(pair('SOLUSDT', { price: 238.42 }))));

    await screen.findByRole('tablist', { name: 'Вкладки пары' });
    expect(screen.queryByRole('status', { name: 'Пара загружается' })).toBeNull();
  });

  it('says the pair does not exist and leads to «Рынок»', async () => {
    routes([], { 'GET /api/market/pairs/NOSUCHUSDT': () => json({ status: 404 }, 404) });
    renderApp('/market/NOSUCHUSDT');

    expect(await screen.findByRole('heading', { name: 'Пары NOSUCHUSDT нет' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: '← Рынок' })).toHaveAttribute('href', '/market');
    expect(screen.queryByTestId('chart')).toBeNull();
  });

  // Change redesign-pair-page, task 1.4: the tiles of the header as the mockup 34 lays them out; tasks 5.7 and 6.6:
  // «Ликвидации 24 ч» and «Лонги / шорты» after them.
  it('shows the tiles «Цена», «Оборот 24 ч», «OI», «Фандинг», «До выплаты», «Ликвидации 24 ч» and «Лонги / шорты» in the header, in this order', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const header = await screen.findByLabelText('Шапка пары');
    const tiles = await within(header).findAllByRole('group');
    expect(tiles.map((tile) => tile.firstElementChild?.textContent)).toEqual([
      'Цена',
      'Оборот 24 ч',
      'OI',
      'Фандинг',
      'До выплаты',
      'Ликвидации 24 ч',
      'Лонги / шорты',
    ]);
    expect(within(tiles[2]!).getByLabelText('OI')).toBeInTheDocument();
  });

  // Defect 8 of the stand: from 1200 px the symbol stands left and the seven tiles right of it in one row, as the mockup 34
  // lays them out; narrower, the tiles stand in a grid of four columns.
  it('lays the tiles out in a grid of four columns, in one row right of the symbol from 1280 pixels', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const header = await screen.findByLabelText('Шапка пары');
    await screen.findByLabelText('Цена');
    const tiles = within(header).getAllByRole('group')[0]!.parentElement!;
    // Review of the stand: the row of the longest symbol, 1000000BABYDOGEUSDT, and the seven tiles fits from 1280 pixels,
    // its marks going under the symbol; the tiles do not shrink.
    expect(header).toHaveClass('min-[1280px]:flex-row', 'min-[1280px]:justify-between');
    expect(tiles).toHaveClass(
      'grid',
      'grid-cols-4',
      'min-[1280px]:flex',
      'min-[1280px]:flex-nowrap',
      'min-[1280px]:shrink-0',
    );
    expect(within(header).getByRole('heading', { name: 'SOLUSDT' }).parentElement).toHaveClass(
      'flex-wrap',
    );
  });

  // Scenario «Значение не посчитано».
  it('puts a dash in the tile «OI» while the scanner has not counted it, and shows the other tiles', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { openInterest: null, openInterestUsdt: null })),
    });
    renderApp('/market/SOLUSDT');

    expect(await screen.findByLabelText('OI')).toHaveTextContent(/^—$/);
    expect(screen.getByLabelText('Цена')).toHaveTextContent('100.00');
    expect(screen.getByLabelText('Оборот 24 ч')).toHaveTextContent('1.00 млрд');
    expect(screen.getByLabelText('Фандинг')).toHaveTextContent('0.0100 %');
    expect(screen.getByLabelText('До выплаты')).toHaveTextContent('—');
  });
});

/** Whether `second` stands after `first` in the page, from the top. */
function follows(first: Element, second: Element): boolean {
  return Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING);
}

/** The names of the tabs of the page, without the count of the ideas. */
function tabNames(): string[] {
  return within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
    .getAllByRole('tab')
    .map((tab) => (tab.textContent ?? '').replace(/\s*\d+$/, '').trim());
}

/** The tab open now. */
function openTab(): HTMLElement {
  const tab = within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
    .getAllByRole('tab')
    .find((item) => item.getAttribute('aria-selected') === 'true');
  if (tab === undefined) {
    throw new Error('No tab is open.');
  }

  return tab;
}

// Change redesign-pair-page, task 1.1: spec pair-page-layout «Части страницы пары», «Узкий экран», «Блоки правой колонки».
describe('the layout of the page of a pair', () => {
  // Scenario «Страница SOLUSDT».
  it('puts under the header the chart with the column of 300 pixels right of it, and the tabs under them', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const tabs = await screen.findByRole('tablist', { name: 'Вкладки пары' });
    const chart = screen.getByRole('region', { name: 'График' });
    const header = screen.getByLabelText('Шапка пары');
    const controls = screen.getByRole('toolbar', { name: 'Управление графиком' });
    const column = screen.getByRole('complementary', { name: 'Колонка пары' });
    const grid = chart.parentElement!;

    expect(column.parentElement).toBe(grid);
    expect(grid).toHaveClass('min-[1200px]:grid-cols-[minmax(0,1fr)_300px]');
    expect(column).toHaveClass('min-[1200px]:col-start-2');
    expect(chart).toHaveClass('min-[1200px]:col-start-1');
    expect(follows(header, controls)).toBe(true);
    expect(follows(controls, chart)).toBe(true);
    expect(follows(chart, column)).toBe(true);
    expect(follows(column, tabs)).toBe(true);
    expect(grid.contains(tabs)).toBe(false);
  });

  // Scenario «Высота графика растёт с панелями», with the panels there are now: the fourth after the three by default.
  it('keeps the height of the candles and makes the chart longer when a panel is put under it', async () => {
    routes();
    renderApp('/market/SOLUSDT');
    const chart = await screen.findByTestId('chart');
    const height = () => parseFloat(chart.style.height);
    const before = height();

    await openCatalog();
    await userEvent.click(
      within(screen.getByRole('listitem', { name: 'CVD' })).getByRole('button', {
        name: 'Добавить',
      }),
    );

    expect(height()).toBe(before + 88);
    expect(drawn.paneFactors[0]).toBe(4.5);
    expect(follows(chart, screen.getByRole('tablist', { name: 'Вкладки пары' }))).toBe(true);
  });

  // Scenario «Высота графика растёт с панелями» itself: the sixth panel, after the five of the set.
  it('keeps the height of the candles and makes the page longer when the sixth panel is put under the chart', async () => {
    putIndicators('volume', 'delta', 'interest', 'longs', 'funding');
    routes();
    renderApp('/market/SOLUSDT');
    const chart = await screen.findByTestId('chart');
    const height = () => parseFloat(chart.style.height);
    await waitFor(() => expect(drawn.paneFactors).toHaveLength(6));
    const before = height();

    await openCatalog();
    await userEvent.click(
      within(screen.getByRole('listitem', { name: 'CVD' })).getByRole('button', {
        name: 'Добавить',
      }),
    );

    expect(drawn.paneFactors).toHaveLength(7);
    expect(height()).toBe(before + 88);
    expect(drawn.paneFactors[0]).toBe(4.5);
    expect(follows(chart, screen.getByRole('tablist', { name: 'Вкладки пары' }))).toBe(true);
  });

  // Scenario «Экран 1024 пикселя».
  it('puts the column under the chart on a screen narrower than 1200 pixels, its blocks in a row, the tabs under them', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const tabs = await screen.findByRole('tablist', { name: 'Вкладки пары' });
    const chart = screen.getByRole('region', { name: 'График' });
    const column = screen.getByRole('complementary', { name: 'Колонка пары' });
    const grid = chart.parentElement!;

    // Below 1200 pixels the grid has one column: the chart takes the whole width and the column stands under it.
    expect(grid).toHaveClass('grid', 'grid-cols-1');
    expect(column).toHaveClass('grid', 'grid-cols-3', 'min-[1200px]:grid-cols-1');
    expect(follows(column, tabs)).toBe(true);
  });

  // Scenario «Три блока».
  it('has «Сводка за 24 ч», «Ключевые уровни» and «Индикаторы сейчас» in the column, from the top', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const column = await screen.findByRole('complementary', { name: 'Колонка пары' });
    expect(
      within(column)
        .getAllByRole('region')
        .map((block) => block.getAttribute('aria-label')),
    ).toEqual(['Сводка за 24 ч', 'Ключевые уровни', 'Индикаторы сейчас']);
    expect(within(column).getByRole('heading', { name: 'Сводка за 24 ч' })).toBeInTheDocument();
  });

  // Scenario «Один блок без данных».
  it('says in a block that has no data that there is none, and shows the other blocks', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const column = await screen.findByRole('complementary', { name: 'Колонка пары' });
    expect(within(column).getByRole('region', { name: 'Индикаторы сейчас' })).toHaveTextContent(
      'данных нет',
    );
    expect(within(column).getByRole('region', { name: 'Сводка за 24 ч' })).toBeVisible();
    expect(within(column).getByRole('region', { name: 'Ключевые уровни' })).toBeVisible();
  });
});

// Change redesign-pair-page, task 1.1: spec pair-page-layout «Строка управления графиком».
describe('the row of the controls of the chart', () => {
  it('has the live candle on the left, then «Лонг», «Шорт», «Индикаторы» and the timeframe', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    const row = within(controls);
    const live = row.getByRole('status', { name: 'Живая свеча' });
    const long = await row.findByRole('button', { name: 'Лонг' });
    const short = row.getByRole('button', { name: 'Шорт' });
    const indicators = row.getByRole('button', { name: /^Индикаторы/ });
    const timeframe = row.getByRole('radiogroup', { name: 'Таймфрейм' });

    expect(follows(live, long)).toBe(true);
    expect(follows(long, short)).toBe(true);
    expect(follows(short, indicators)).toBe(true);
    expect(follows(indicators, timeframe)).toBe(true);
  });

  // Change redesign-pair-page, task 11.9: scenario «Шаблон из строки» — «Шаблон ▾» right of «Индикаторы», mockup 41.
  it('applies a template from the menu «Шаблон ▾» as the catalog does and closes it', async () => {
    putIndicators('volume', 'atr');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    const button = within(controls).getByRole('button', { name: 'Шаблон' });
    expect(follows(within(controls).getByRole('button', { name: /^Индикаторы/ }), button)).toBe(
      true,
    );
    expect(button).toHaveAttribute('aria-expanded', 'false');

    await userEvent.click(button);

    const menu = screen.getByRole('menu', { name: 'Шаблоны' });
    expect(
      within(menu)
        .getAllByRole('menuitem')
        .map((item) => item.textContent),
    ).toEqual(['Поток заявок', 'Охота за ликвидациями', 'Теханализ']);
    await userEvent.click(within(menu).getByRole('menuitem', { name: 'Поток заявок' }));

    expect(screen.queryByRole('menu', { name: 'Шаблоны' })).toBeNull();
    await waitFor(() => expect(panelNames()).toEqual(['Объём', 'Покупки − продажи', 'CVD', 'OI']));
    expect(within(controls).getByRole('button', { name: /^Индикаторы/ })).toHaveTextContent(
      'Индикаторы · 4',
    );
  });

  it('closes the menu of templates by Escape without a change', async () => {
    putIndicators('volume', 'atr');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    await userEvent.click(within(controls).getByRole('button', { name: 'Шаблон' }));
    await userEvent.keyboard('{Escape}');

    expect(screen.queryByRole('menu', { name: 'Шаблоны' })).toBeNull();
    expect(within(controls).getByRole('button', { name: /^Индикаторы/ })).toHaveTextContent(
      'Индикаторы · 2',
    );
  });

  // Scenario «Пять индикаторов».
  it('writes «Индикаторы · 5» on the button when five indicators are on', async () => {
    putIndicators('volume', 'delta', 'cvd', 'interest', 'funding');
    routes();
    renderApp('/market/SOLUSDT');

    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });
    expect(within(controls).getByRole('button', { name: /^Индикаторы/ })).toHaveTextContent(
      'Индикаторы · 5',
    );
  });
});

// Change redesign-pair-page, task 1.1: spec pair-page-layout «Вкладки страницы пары», «Вкладка в адресе».
describe('the tabs of the page of a pair', () => {
  // Change add-pair-order-book: «Стакан» stands between «Ликвидации» and «Фандинг» (spec «Вкладки страницы пары», MODIFIED).
  it('has «Идеи», «Окна», «Ликвидации», «Стакан», «Фандинг» and «Спот и монета», in this order', async () => {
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

  // Scenario «Вкладка по умолчанию».
  it('opens «Идеи» with the table of the ideas of the pair when the address has no tab', async () => {
    routes([idea({ id: 'long-1' })]);
    const { history } = renderApp('/market/SOLUSDT');

    const panel = await screen.findByRole('tabpanel', { name: 'Идеи' });
    expect(await within(panel).findByRole('table', { name: 'Идеи пары' })).toBeInTheDocument();
    expect(openTab()).toHaveTextContent('Идеи');
    expect(history.location.search).not.toContain('tab=');
  });

  // Scenario «Число на вкладке» (spec market-overview «Идеи пары»).
  it('writes the number of the ideas of the pair on «Идеи»', async () => {
    routes(['a', 'b', 'c', 'd'].map((id) => idea({ id })));
    renderApp('/market/SOLUSDT');

    await screen.findByRole('table', { name: 'Идеи пары' });
    await waitFor(() => expect(openTab()).toHaveTextContent(/^Идеи\s*4$/));
  });

  // Scenario «Смена вкладки».
  it('opens «Фандинг» under the chart without drawing the chart again or moving it', async () => {
    const requests = routes();
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await scrollChart({ from: 300, to: 340 });
    const charts = vi.mocked(createChart).mock.calls.length;
    const asked = chartQueries(requests).length;

    await userEvent.click(screen.getByRole('tab', { name: 'Фандинг' }));

    expect(openTab()).toHaveTextContent('Фандинг');
    expect(screen.getByRole('tabpanel', { name: 'Фандинг' })).toBeInTheDocument();
    expect(history.location.search).toContain('tab=funding');
    await nextFrame();
    expect(vi.mocked(createChart).mock.calls.length).toBe(charts);
    expect(chartQueries(requests)).toHaveLength(asked);
    expect(drawn.logicalRange).toEqual({ from: 300, to: 340 });
    expect(drawn.candles).toHaveLength(500);
  });

  // Scenario «Ссылка на вкладку».
  it('opens the tab of the address', async () => {
    routes();
    const { history } = renderApp('/market/SOLUSDT?tab=liquidations');

    // The tab is checked once the pair answered: it stays after the answer, not only before it.
    await screen.findByLabelText('Цена');
    expect(openTab()).toHaveTextContent('Ликвидации');
    expect(history.location.search).toContain('tab=liquidations');
    expect(screen.getByRole('tabpanel', { name: 'Ликвидации' })).toBeInTheDocument();
  });

  // Scenario «Неизвестная вкладка».
  it('opens «Идеи» when the address has a tab the page does not have', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=orderbook');

    await screen.findByRole('tablist', { name: 'Вкладки пары' });
    expect(openTab()).toHaveTextContent('Идеи');
  });

  // Scenario «Ссылка на идею».
  it('opens «Идеи» with the row of the idea chosen when an idea of «Идеи» is clicked', async () => {
    const sol = idea({ id: 'idea-sol' });
    routes([sol], {
      'GET /api/ideas/state': () => json(scannerState()),
      'GET /api/ideas': ideaPage([sol]),
      'GET /api/ideas/strategies': () => json({ total: 1, strategies: [], filterGone: false }),
    });
    renderApp('/ideas');

    await userEvent.click(await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' }));

    const panel = await screen.findByRole('tabpanel', { name: 'Идеи' });
    expect(await within(panel).findByRole('row', { name: /idea-sol$/ })).toHaveAttribute(
      'aria-selected',
      'true',
    );
    expect(openTab()).toHaveTextContent('Идеи');
  });

  it('opens the tab of an address with an idea, the idea staying chosen on the chart', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) })]);
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h&tab=windows&idea=long-1');
    await screen.findByLabelText('Цена');

    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    expect(openTab()).toHaveTextContent('Окна');
    expect(history.location.search).toContain('tab=windows');
    expect(history.location.search).toContain('idea=long-1');
  });

  // Scenario «Идея и другая вкладка».
  it('opens another tab by a click while an idea is chosen, and the same tab when the address is opened again', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) })]);
    const first = renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    await userEvent.click(screen.getByRole('tab', { name: 'Окна' }));

    expect(openTab()).toHaveTextContent('Окна');
    expect(first.history.location.search).toContain('tab=windows');
    expect(first.history.location.search).toContain('idea=long-1');
    expect(drawn.segments).toHaveLength(3);
    const address = `${first.history.location.pathname}${first.history.location.search}`;
    first.unmount();
    resetDrawn();

    const again = renderApp(address);
    await screen.findByLabelText('Цена');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    expect(openTab()).toHaveTextContent('Окна');
    expect(again.history.location.search).toContain('tab=windows');
    expect(again.history.location.search).toContain('idea=long-1');
  });
});

/** The cells of a row of the table of windows, its caption first. */
function windowRow(caption: string): string[] {
  const table = screen.getByRole('table', { name: 'Окна пары' });
  const row = within(table)
    .getAllByRole('row')
    .find((item) => within(item).queryByRole('rowheader')?.textContent === caption);
  if (row === undefined) {
    throw new Error(`No row «${caption}» in the table of windows.`);
  }

  return within(row)
    .getAllByRole('cell')
    .map((cell) => cell.textContent ?? '');
}

/** The lengths of the windows in minutes, in the order of the columns of the table. */
const windowMinutes = [5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440];

/** The cell of a row of the table of windows in the column of the window of `minutes`. */
function windowCell(caption: string, minutes: number): HTMLElement {
  const table = screen.getByRole('table', { name: 'Окна пары' });
  const row = within(table)
    .getAllByRole('row')
    .find((item) => within(item).queryByRole('rowheader')?.textContent === caption)!;
  return within(row).getAllByRole('cell')[windowMinutes.indexOf(minutes)]!;
}

function windowRoutes(
  windows: ReturnType<typeof windowsOfSol> | null,
  extra: Record<string, FakeRoute> = {},
) {
  return routes([], {
    'GET /api/market/pairs/SOLUSDT': () =>
      json(
        pair('SOLUSDT', {
          price: 238.42,
          change24h: 0.0437,
          turnover24h: 3.1e9,
          fundingRate: 0.000184,
          windows,
        }),
      ),
    ...extra,
  });
}

// Change add-pair-window-stats, task 4.1; change redesign-pair-page, task 4.7: spec pair-windows «Таблица окон на странице
// пары».
describe('the windows of a pair', () => {
  // Scenario «Таблица пары».
  it('shows a table of eleven rows and ten windows, its 24 hours as the header', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT?tab=windows');

    const table = await screen.findByRole('table', { name: 'Окна пары' });
    expect(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => cell.textContent),
    ).toEqual([
      'Окно',
      '5 мин',
      '15 мин',
      '30 мин',
      '1 ч',
      '4 ч',
      '8 ч',
      '12 ч',
      '16 ч',
      '20 ч',
      '24 ч',
    ]);
    expect(
      within(table)
        .getAllByRole('rowheader')
        .map((cell) => cell.textContent),
    ).toEqual([
      'Цена',
      'Оборот, $',
      'Объём, SOL',
      'Доля покупок',
      'Чистые покупки, $',
      'OI',
      'Ликвидации лонгов, $',
      'Ликвидации шортов, $',
      'Лонги, аккаунты',
      'Фандинг, выплаты',
      'Статус',
    ]);
    expect(windowRow('Цена')).toEqual([
      '-0.04 %',
      '+0.12 %',
      '+0.31 %',
      '+0.62 %',
      '+1.85 %',
      '+3.10 %',
      '+2.04 %',
      '+1.12 %',
      '-2.96 %',
      '+4.37 %',
    ]);
    expect(screen.getByLabelText('Цена')).toHaveTextContent('+4.37 % за 24 ч');
    expect(windowRow('Оборот, $')).toEqual([
      '14 млн',
      '41 млн',
      '88 млн',
      '180 млн',
      '620 млн',
      '1.15 млрд',
      '1.62 млрд',
      '2.08 млрд',
      '2.57 млрд',
      '3.10 млрд',
    ]);
    expect(screen.getByLabelText('Оборот 24 ч')).toHaveTextContent('3.10 млрд');
    expect(windowRow('Объём, SOL')).toEqual([
      '60.0 тыс',
      '170 тыс',
      '370 тыс',
      '756 тыс',
      '2.62 млн',
      '4.88 млн',
      '6.90 млн',
      '8.88 млн',
      '10.9 млн',
      '13.2 млн',
    ]);
    expect(windowRow('Доля покупок')).toEqual([
      '47 %',
      '54 %',
      '56 %',
      '58 %',
      '55 %',
      '53 %',
      '49 %',
      '51 %',
      '51 %',
      '52 %',
    ]);
    expect(windowRow('Чистые покупки, $')).toEqual([
      '-0.8 млн',
      '+3.3 млн',
      '+10.6 млн',
      '+28.8 млн',
      '+62 млн',
      '+69 млн',
      '-32 млн',
      '+42 млн',
      '+51 млн',
      '+124 млн',
    ]);
    // Review of the stand: a change that rounds to zero has no sign.
    expect(windowRow('OI')).toEqual([
      '0.0 %',
      '+0.1 %',
      '+0.2 %',
      '+0.4 %',
      '+1.3 %',
      '+2.6 %',
      '+3.5 %',
      '+2.2 %',
      '+1.0 %',
      '-1.2 %',
    ]);
    // Task 5.7: the liquidations of the windows from their own request; the hour has minutes heard not wholly. Task 6.6: the
    // change of the share of longs of the windows, from its own request too.
    await waitFor(() =>
      expect(windowRow('Ликвидации лонгов, $')).toEqual([
        '12 тыс',
        '30 тыс',
        '50 тыс',
        '70 тыс неполные',
        '310 тыс',
        '600 тыс',
        '1.1 млн',
        '2.0 млн',
        '3.0 млн',
        '6.1 млн',
      ]),
    );
    expect(windowRow('Ликвидации шортов, $')).toEqual([
      '0',
      '5 тыс',
      '20 тыс',
      '28 тыс неполные',
      '240 тыс',
      '500 тыс',
      '900 тыс',
      '1.2 млн',
      '2.0 млн',
      '3.9 млн',
    ]);
    expect(windowRow('Лонги, аккаунты')).toEqual(Array<string>(10).fill('+2.1 п.п.'));
    expect(windowRow('Фандинг, выплаты')).toEqual([
      '0',
      '0',
      '0',
      '0',
      '0',
      '+0.0184 %',
      '+0.0184 %',
      '+0.0310 %',
      '+0.0310 %',
      '+0.0412 %',
    ]);
    expect(windowRow('Статус')).toEqual([
      '—',
      'набор лонгов',
      'набор лонгов',
      'набор лонгов',
      'набор лонгов',
      'набор лонгов',
      'набор лонгов',
      'набор лонгов',
      'набор шортов',
      'закрытие шортов',
    ]);
    // The header keeps its own figures: «OI» and «Фандинг» there are the ones of the pair, not rows of the table.
    expect(screen.getByLabelText('Фандинг')).toHaveTextContent('0.0184 %');
  });

  // Defect 2 of the stand: «неполные» stands small on a second line under the number, so the table fits its block.
  it('writes «неполные» on a second line under the number', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT?tab=windows');

    await waitFor(() => expect(windowRow('Ликвидации лонгов, $')[3]).toBe('70 тыс неполные'));
    const note = within(windowCell('Ликвидации лонгов, $', 60)).getByText('неполные');
    expect(note).toHaveClass('block', 'text-[10px]');
    expect(windowCell('Ликвидации лонгов, $', 60)).toHaveClass('align-top');
    // The captions of the rows stand at the top too, on the line of the numbers.
    expect(screen.getByRole('rowheader', { name: 'Цена' })).toHaveClass('align-top');
  });

  // Review of the stand: a change that rounds to zero is written without a sign and without a colour.
  it('writes a change that rounds to zero without a sign and a colour', async () => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 15
          ? { ...window, change: -0.00001, openInterestChange: -0.0001 }
          : window,
      ),
    );
    renderApp('/market/SOLUSDT?tab=windows');

    await screen.findByRole('table', { name: 'Окна пары' });
    expect(windowCell('Цена', 15)).toHaveTextContent('0.00 %');
    expect(windowCell('Цена', 15)).toHaveClass('text-text');
    expect(windowCell('OI', 15)).toHaveTextContent(/^0\.0 %$/);
    expect(windowCell('OI', 15)).toHaveClass('text-text');
    expect(windowCell('OI', 5)).toHaveClass('text-text');
  });

  it('colours the price, the net buys and the open interest by their sign and the share of buys by its side of 50 %', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT?tab=windows');

    await screen.findByRole('table', { name: 'Окна пары' });
    expect(windowCell('Цена', 60)).toHaveClass('text-ok');
    expect(windowCell('Цена', 5)).toHaveClass('text-err');
    expect(windowCell('Чистые покупки, $', 5)).toHaveClass('text-err');
    expect(windowCell('Чистые покупки, $', 240)).toHaveClass('text-ok');
    expect(windowCell('OI', 1440)).toHaveClass('text-err');
    expect(windowCell('Доля покупок', 60)).toHaveClass('text-ok');
    expect(windowCell('Доля покупок', 720)).toHaveClass('text-err');
    expect(windowCell('Фандинг, выплаты', 480)).toHaveClass('text-warn');
    expect(windowCell('Фандинг, выплаты', 60)).toHaveClass('text-faint');
  });

  // Scenario «Цвет статуса»: longs opening green, shorts opening red; a closing by the side of the price.
  it('writes the status in its colour', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT?tab=windows');

    await screen.findByRole('table', { name: 'Окна пары' });
    expect(windowCell('Статус', 60)).toHaveClass('text-ok');
    expect(windowCell('Статус', 1200)).toHaveClass('text-err');
    expect(windowCell('Статус', 1440)).toHaveClass('text-ok');
    expect(windowCell('Статус', 5)).toHaveClass('text-faint');
    expect(screen.getByText(/цена ↑ и OI ↑ — набор лонгов/)).toBeInTheDocument();
  });

  // Scenarios «Прочерк» and «Фандинг без выплат».
  it('puts a dash for an empty value and 0 for a window without payments', async () => {
    const windows = windowsOfSol().map((window) =>
      window.minutes === 60
        ? { ...window, buyShare: null, netBuys: null }
        : Number(window.minutes) >= 480
          ? {
              ...window,
              change: null,
              turnover: null,
              volume: null,
              buyShare: null,
              netBuys: null,
              openInterestChange: null,
              fundingSum: null,
              status: null,
            }
          : window,
    );
    windowRoutes(windows);
    renderApp('/market/SOLUSDT?tab=windows');

    await screen.findByRole('table', { name: 'Окна пары' });
    expect(windowRow('Доля покупок')).toEqual([
      '47 %',
      '54 %',
      '56 %',
      '—',
      '55 %',
      '—',
      '—',
      '—',
      '—',
      '—',
    ]);
    expect(windowRow('Чистые покупки, $').slice(3)).toEqual([
      '—',
      '+62 млн',
      '—',
      '—',
      '—',
      '—',
      '—',
    ]);
    expect(windowRow('Фандинг, выплаты')).toEqual([
      '0',
      '0',
      '0',
      '0',
      '0',
      '—',
      '—',
      '—',
      '—',
      '—',
    ]);
    expect(windowRow('Цена').slice(5)).toEqual(['—', '—', '—', '—', '—']);
    expect(windowRow('Статус').slice(5)).toEqual(['—', '—', '—', '—', '—']);
  });

  // Change redesign-pair-page: the tab «Окна» of a pair whose page failed says that it has no data.
  it('says on «Окна» that there is no data when the page of the pair failed', async () => {
    routes([], { 'GET /api/market/pairs/SOLUSDT': () => json({ status: 500 }, 500) });
    renderApp('/market/SOLUSDT?tab=windows');

    // The page asks the pair once more after a failure (the retry of the queries), a second later; until then it shows that
    // it loads, without the tabs (defect 11 of the stand).
    const panel = await screen.findByRole('tabpanel', { name: 'Окна' }, { timeout: 3000 });
    await waitFor(() => expect(panel).toHaveTextContent('данных нет'), { timeout: 3000 });
    expect(screen.queryByRole('table', { name: 'Окна пары' })).toBeNull();
  });

  it('shows no table while the snapshot has no windows', async () => {
    windowRoutes(null);
    renderApp('/market/SOLUSDT?tab=windows');

    expect(await screen.findByLabelText('Цена')).toHaveTextContent('238.42');
    expect(screen.queryByRole('table', { name: 'Окна пары' })).toBeNull();
  });
});

// Spec market-overview «График пары» (task 14.2).
describe('the chart of a pair', () => {
  // Scenario «Смена таймфрейма».
  it('shows the candles of the timeframe chosen and puts it in the address', async () => {
    const requests = routes([], { 'GET /api/market/pairs/SOLUSDT/chart': chartRoute(15 * 60_000) });
    const { history } = renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    await userEvent.click(screen.getByRole('radio', { name: '15m' }));

    await waitFor(() => expect(chartQueries(requests).at(-1)!.get('timeframe')).toBe('15m'));
    expect(history.location.search).toContain('timeframe=15m');
    expect(FakeEventSource.last().url).toBe('/api/market/pairs/SOLUSDT/live?timeframe=15m');
  });

  // Scenarios «Прокрутка назад» and «Текущие сутки».
  it('loads the earlier candles at the left edge and keeps the part in view', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect((drawn.candles.at(-1) as { time: number }).time).toBe((fourteen - hour) / 1000);

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(drawn.candles).toHaveLength(1000));
    expect(chartQueries(requests).at(-1)!.get('before')).toBe(String(fourteen - 500 * hour));
    await nextFrame();

    expect(drawn.logicalRange).toEqual({ from: 503, to: 620 });
  });

  // Task 20.1: the room to the right of the last candle for the lines of an open idea does not scroll the chart to the
  // newest candles when the page before comes.
  it('keeps the candles in view when the page before comes with the lines of an open idea drawn', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    expect(drawn.rightOffset).toBeGreaterThan(0);

    await scrollChart({ from: 3, to: 120 });
    const shown = candlesInView();
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(drawn.candles).toHaveLength(1000));
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    expect(candlesInView()).toEqual(shown);
  });
});

// Task 18.20: «история загружается» and a failed page of the chart.
describe('the chart while the history loads or fails', () => {
  const loadingChart: FakeRoute = (request) =>
    json({
      symbol: 'SOLUSDT',
      timeframe: new URL(request.url).searchParams.get('timeframe'),
      loading: true,
      candles: [],
      funding: [],
    });

  it('asks again every 5 seconds while the history loads', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let loading = true;
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart': (request) =>
          loading ? loadingChart(request) : chartRoute()(request),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      expect(await screen.findByText('Сервис данных догружает историю пары…')).toBeInTheDocument();

      loading = false;
      await act(() => vi.advanceTimersByTimeAsync(5_100));

      await waitFor(() => expect(drawn.candles).toHaveLength(500));
      expect(chartQueries(requests).length).toBeGreaterThanOrEqual(2);
    } finally {
      vi.useRealTimers();
    }
  });

  // Second round of add-moex-shares, finding 9: the end of the history is what the backend tells, not a short page.
  it('loads the page before a short page that is not the end of the history, and stops at the end', async () => {
    const short = (request: Request, count: number, historyEnd: boolean) => {
      const before = Number(new URL(request.url).searchParams.get('before') ?? fourteen);
      return json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        loading: false,
        candles: candlesBefore(before, hour, count),
        funding: [],
        historyEnd,
      });
    };
    let early = 0;
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': (request) => {
        if (!new URL(request.url).searchParams.has('before')) {
          return short(request, 300, false);
        }

        early++;
        return short(request, 120, true);
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(300));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
    await waitFor(() => expect(drawn.candles).toHaveLength(420));
    await scrollChart({ from: 2, to: 100 });
    act(() => drawn.rangeChange?.({ from: 2, to: 100 }));

    expect(early).toBe(1);
  });

  it('asks no earlier page when the first one is the end of the history', async () => {
    let early = 0;
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': (request) => {
        if (new URL(request.url).searchParams.has('before')) {
          early++;
        }

        return json({ ...chartPage(request), historyEnd: true });
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    expect(early).toBe(0);
  });

  it('goes on loading earlier pages after an early page answered that the history loads', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let early = 0;
      routes([], {
        'GET /api/market/pairs/SOLUSDT/chart': (request) => {
          if (new URL(request.url).searchParams.has('before') && early++ === 0) {
            return loadingChart(request);
          }

          return chartRoute()(request);
        },
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.candles).toHaveLength(500));

      await scrollChart({ from: 3, to: 120 });
      act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
      await waitFor(() => expect(early).toBe(1));
      await act(() => vi.advanceTimersByTimeAsync(5_100));

      await waitFor(() => expect(drawn.candles).toHaveLength(1000));
    } finally {
      vi.useRealTimers();
    }
  });

  // Task 19.12: while an early page waits for its repeat, scrolling asks nothing; one timer, taken off with the page.
  it('asks a loading early page again once in 5 seconds, not on every scroll, and stops with the page', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart': (request) =>
          new URL(request.url).searchParams.has('before')
            ? loadingChart(request)
            : chartRoute()(request),
      });
      const early = () => chartQueries(requests).filter((query) => query.has('before')).length;
      const { unmount } = renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.candles).toHaveLength(500));

      await scrollChart({ from: 3, to: 120 });
      act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
      await waitFor(() => expect(early()).toBe(1));
      expect(await screen.findByText('Сервис данных догружает историю пары…')).toBeInTheDocument();
      for (let scroll = 0; scroll < 5; scroll++) {
        act(() => drawn.rangeChange?.({ from: 2, to: 119 }));
        await act(() => vi.advanceTimersByTimeAsync(500));
      }
      expect(early()).toBe(1);

      await act(() => vi.advanceTimersByTimeAsync(2_700));
      await waitFor(() => expect(early()).toBe(2));
      act(() => drawn.rangeChange?.({ from: 1, to: 118 }));
      await act(() => vi.advanceTimersByTimeAsync(5_100));
      await waitFor(() => expect(early()).toBe(3));

      unmount();
      await act(() => vi.advanceTimersByTimeAsync(20_000));
      expect(early()).toBe(3);
    } finally {
      vi.useRealTimers();
    }
  });

  it('shows a failed early page and asks it again by the button, not by every scroll', async () => {
    let fail = true;
    const requests = routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': (request) =>
        new URL(request.url).searchParams.has('before') && fail
          ? json({ title: 'сервис данных не ответил' }, 502)
          : chartRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
    expect(await screen.findByRole('alert', { name: 'Ранние свечи' })).toBeInTheDocument();
    const asked = chartQueries(requests).length;
    act(() => drawn.rangeChange?.({ from: 2, to: 119 }));
    act(() => drawn.rangeChange?.({ from: 1, to: 118 }));
    expect(chartQueries(requests)).toHaveLength(asked);

    fail = false;
    await userEvent.click(screen.getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(drawn.candles).toHaveLength(1000));
    expect(screen.queryByRole('alert', { name: 'Ранние свечи' })).toBeNull();
  });
});

// Spec market-overview «Живая свеча» (task 14.3).
describe('the live candle', () => {
  const live = (
    openTime: number,
    close: number,
    closed = false,
    updatedAt = Date.UTC(2026, 10, 22, 14, 32, 5),
  ) => ({
    openTime,
    open: 236,
    high: Math.max(237, close),
    low: 235,
    close,
    volume: 12,
    closed,
    updatedAt,
  });

  // Scenario «Цена меняется».
  it('changes the last candle without reading the page again', async () => {
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    const loads = drawn.setData;

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42)));

    await waitFor(() =>
      expect(drawn.updates.at(-1)).toMatchObject({
        time: fourteen / 1000,
        close: 238.42,
        high: 238.42,
      }),
    );
    expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent(
      'Живая свеча · 17:32:05',
    );
    expect(drawn.setData).toBe(loads);
  });

  // Scenario «Граница таймфрейма».
  it('closes the candle of 14:00 at 15:00 and starts the live one of 15:00', async () => {
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));

    await waitFor(() =>
      expect(drawn.updates.at(-1)).toMatchObject({ time: (fourteen + hour) / 1000, close: 238.5 }),
    );
    expect(drawn.candles.at(-1)).toMatchObject({ time: fourteen / 1000, close: 238.42 });
    expect(drawn.candles).toHaveLength(501);
  });

  // Task 20.1: a closed candle while the chart is scrolled back does not move it to the newest candles.
  it('keeps the candles in view when a candle closes while the chart is scrolled back', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 200, to: 317 });
    act(() => drawn.rangeChange?.({ from: 200, to: 317 }));
    const shown = candlesInView();

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));

    await waitFor(() => expect(drawn.candles).toHaveLength(501));
    expect(drawn.updates.at(-1)).toMatchObject({ time: (fourteen + hour) / 1000 });
    expect(candlesInView()).toEqual(shown);
  });

  // Task 21.1: the lines of an idea with a far term end a third of the bars in view past the last candle, so a closed
  // candle moves their end; the series of the lines are kept and the range in view stays.
  it('keeps the candles in view when a candle closes with the lines of a far term cut, the chart scrolled back', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 200, to: 317 });
    act(() => drawn.rangeChange?.({ from: 200, to: 317 }));
    const shown = candlesInView();

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));

    await waitFor(() => expect(drawn.candles).toHaveLength(501));
    const end = (fourteen + 39 * hour) / 1000;
    await waitFor(() =>
      expect(drawn.segments.map((line) => (line.data.at(-1) as { time: number }).time)).toEqual([
        end,
        end,
        end,
      ]),
    );
    await nextFrame();

    expect(drawn.logicalRange).toEqual({ from: 200, to: 317 });
    expect(candlesInView()).toEqual(shown);
  });

  // Task 21.1: zoomed in to three bars, the lines of a far term end one bar past the last candle at the next closed
  // candle instead of fifty; the range in view stays.
  it('keeps the candles in view when a candle closes after the chart was zoomed in with the lines of an idea', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 300, to: 303 });
    act(() => drawn.rangeChange?.({ from: 300, to: 303 }));
    const shown = candlesInView();

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));

    await waitFor(() => expect(drawn.candles).toHaveLength(501));
    const end = (fourteen + hour) / 1000;
    await waitFor(() =>
      expect(drawn.segments.map((line) => (line.data.at(-1) as { time: number }).time)).toEqual([
        end,
        end,
        end,
      ]),
    );
    await nextFrame();

    expect(drawn.logicalRange).toEqual({ from: 300, to: 303 });
    expect(candlesInView()).toEqual(shown);
  });

  // Task 21.1, seen with the library in Chromium: zoomed in on the last candles, which stay in view, the lines shorten
  // from fifty bars to one at the closed candle, and the last bar of the time scale moves left; the chart does not go
  // back. Task 22.1: the last candle in view, the range moves by the candle closed, as without the lines.
  it('follows the closed candle after the chart was zoomed in on the last candles', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 497.5, to: 500.5 });
    act(() => drawn.rangeChange?.({ from: 497.5, to: 500.5 }));

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));

    await waitFor(() => expect(drawn.candles).toHaveLength(501));
    await waitFor(() =>
      expect((drawn.segments[0]!.data.at(-1) as { time: number }).time).toBe(
        (fourteen + hour) / 1000,
      ),
    );
    await nextFrame();
    expect(drawn.logicalRange).toEqual({ from: 498.5, to: 501.5 });
  });

  // Task 22.1, seen live: the lines of a far term cut a third of the bars in view past the last candle, the chart at the
  // right edge; a closed candle lands on a slot that was there, so the library keeps the range, and the chart has to
  // follow the live candle itself: the last candle stays where it was on the screen and the labels stay in the chart.
  it('follows the closed candles at the right edge with the lines of a far term cut', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await nextFrame();
    const start = drawn.logicalRange!;
    const room = drawn.rightOffset!;
    // The last candle opens at 13:00 (index 499); the lines end a third of the bars in view past it.
    const end = () =>
      499 +
      ((drawn.segments[0]!.data.at(-1) as { time: number }).time - (fourteen - hour) / 1000) / 3600;
    expect(start.to - end()).toBe(room);

    for (let candle = 0; candle < 3; candle += 1) {
      act(() =>
        FakeEventSource.last().send('candle', live(fourteen + candle * hour, 238.42, true)),
      );
      act(() => FakeEventSource.last().send('candle', live(fourteen + (candle + 1) * hour, 238.5)));
      await waitFor(() => expect(drawn.candles).toHaveLength(501 + candle));
      await nextFrame();
    }

    const last = 502;
    expect(drawn.logicalRange).toEqual({ from: start.from + 3, to: start.to + 3 });
    expect(drawn.logicalRange!.to - last).toBe(start.to - 499);
    expect(drawn.logicalRange!.to - end()).toBe(room);
  });

  // Task 23.1 (a): in a tab in the background no frame comes while the stream and the effects go on, so the right edge
  // asked for at one closed candle still waits when the next one closes; the range in view the library shows then is not
  // the one it will show. Three candles closed with no frame between them move the right edge by three.
  it('follows the candles closed with no frame between them at the right edge with the lines of a far term', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await nextFrame();
    const start = drawn.logicalRange!;
    const room = drawn.rightOffset!;

    const resume = pauseFrames();
    for (let candle = 0; candle < 3; candle += 1) {
      act(() =>
        FakeEventSource.last().send('candle', live(fourteen + candle * hour, 238.42, true)),
      );
      act(() => FakeEventSource.last().send('candle', live(fourteen + (candle + 1) * hour, 238.5)));
      await waitFor(() => expect(drawn.candles).toHaveLength(501 + candle));
    }
    await resume();

    expect(drawn.logicalRange).toEqual({ from: start.from + 3, to: start.to + 3 });
    expect(drawn.logicalRange!.to - lineEnd()).toBe(room);
  });

  // Task 23.1 (b): the history read again after the stream broke brings sixty candles at once, more than the fifty of a
  // third of the bars in view. The new candles go past the end of the lines, so the library moves the range by ten
  // itself; the right edge stays as far from the last candle as it was, with no empty slots past the room for labels.
  it('follows sixty candles at once at the right edge with the lines of a far term', async () => {
    let now = fourteen;
    const route = chartRoute();
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })], {
      'GET /api/market/pairs/SOLUSDT/chart': (request) => {
        const url = new URL(request.url);
        if (!url.searchParams.has('before')) {
          url.searchParams.set('before', String(now));
        }

        return route(new Request(url));
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await nextFrame();
    const start = drawn.logicalRange!;
    const room = drawn.rightOffset!;
    expect(start.to - start.from).toBe(150);

    now = fourteen + 60 * hour;
    act(() => FakeEventSource.last().fail());
    await waitFor(() => expect(FakeEventSource.opened).toHaveLength(2), { timeout: 4000 });
    act(() => FakeEventSource.last().send('candle', live(now, 238.5)));
    await waitFor(() => expect(drawn.candles).toHaveLength(560));
    await waitFor(() =>
      expect((drawn.segments[0]!.data.at(-1) as { time: number }).time).toBe(
        (now - hour) / 1000 + 50 * 3600,
      ),
    );
    await nextFrame();

    // The last candle opens at 13:00 sixty hours later (index 559).
    expect(drawn.logicalRange!.to - 559).toBe(start.to - 499);
    expect(drawn.logicalRange!.to - lineEnd()).toBe(room);
  });

  // Task 23.1 (c): the right edge between the last candle and the one that closes; the last candle was in view, so the
  // chart follows the closed candle as it does without the lines.
  it('follows the closed candle when the right edge stands between it and the candle before', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 380, to: 499.5 });
    act(() => drawn.rangeChange?.({ from: 380, to: 499.5 }));

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));
    await waitFor(() => expect(drawn.candles).toHaveLength(501));
    await nextFrame();

    expect(drawn.logicalRange).toEqual({ from: 381, to: 500.5 });
  });

  // Task 22.1, seen in Chromium: zoomed in to three bars, a new price narrows the price scale on the frame the range in
  // view is given back on. Given back as a range, it keeps three bars on a wider time scale and the bars move apart (437
  // to 433 pixels live); given back as the right edge, the spacing stays as without the lines.
  it('keeps the spacing of the bars when a closed candle changes the width of the price scale', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    await scrollChart({ from: 300, to: 303 });
    act(() => drawn.rangeChange?.({ from: 300, to: 303 }));
    const spacing = drawn.width / 3;

    act(() => FakeEventSource.last().send('candle', live(fourteen, 238.42, true)));
    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));
    drawn.resize(drawn.width + 10);
    await nextFrame();

    expect(drawn.candles).toHaveLength(501);
    expect(drawn.logicalRange!.to).toBe(303);
    expect(drawn.width / (drawn.logicalRange!.to - drawn.logicalRange!.from)).toBeCloseTo(spacing);
  });

  // Task 21.1: the open idea closed while the chart is scrolled back: its lines go, the range in view stays.
  it('keeps the candles in view when the open idea closes while the chart is scrolled back', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const open = idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour });
      let items: Idea[] = [open];
      routes([], {
        'GET /api/market/pairs/SOLUSDT/ideas': () =>
          json({ items, total: items.length, page: 1, pageSize: 50, filterGone: false }),
      });
      renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
      await waitFor(() => expect(drawn.segments).toHaveLength(3));
      await scrollChart({ from: 200, to: 317 });
      act(() => drawn.rangeChange?.({ from: 200, to: 317 }));
      const shown = candlesInView();

      items = [
        {
          ...open,
          state: 'closed',
          exitTime: Date.UTC(2026, 10, 22, 13, 30),
          exitReason: 'stop',
          result: -0.02,
        },
      ];
      await act(() => vi.advanceTimersByTimeAsync(15_100));

      await waitFor(() => expect(drawn.segments).toHaveLength(0));
      await nextFrame();

      expect(drawn.logicalRange).toEqual({ from: 200, to: 317 });
      expect(candlesInView()).toEqual(shown);
    } finally {
      vi.useRealTimers();
    }
  });

  // Task 22.1: the open idea closed while the last candle is in view and the right edge stands among the slots of its
  // lines. The library applies the range given back on the next frame, so whether the last candle is in view is told by
  // the range before the lines go: the chart goes to the right edge with the room for no labels (task 21.1).
  it('goes to the right edge when the open idea closes with the last candle in view', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const open = idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour });
      let items: Idea[] = [open];
      routes([], {
        'GET /api/market/pairs/SOLUSDT/ideas': () =>
          json({ items, total: items.length, page: 1, pageSize: 50, filterGone: false }),
      });
      renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
      await waitFor(() => expect(drawn.segments).toHaveLength(3));
      await scrollChart({ from: 400, to: 520 });
      act(() => drawn.rangeChange?.({ from: 400, to: 520 }));

      items = [
        {
          ...open,
          state: 'closed',
          exitTime: Date.UTC(2026, 10, 22, 13, 30),
          exitReason: 'stop',
          result: -0.02,
        },
      ];
      await act(() => vi.advanceTimersByTimeAsync(15_100));
      await waitFor(() => expect(drawn.segments).toHaveLength(0));
      await nextFrame();

      // The last candle opens at 13:00 (index 499); the room for no labels is 60 pixels at the spacing of 7.5.
      expect(drawn.logicalRange).toEqual({ from: 387, to: 499 + 8 });
    } finally {
      vi.useRealTimers();
    }
  });

  // Scenario «Поток оборвался».
  it('says the updates stopped and connects again', async () => {
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(FakeEventSource.opened).toHaveLength(1));

    act(() => FakeEventSource.last().fail());

    expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent(
      'Обновление остановилось',
    );
    expect(FakeEventSource.opened[0]!.closed).toBe(true);
    await waitFor(() => expect(FakeEventSource.opened).toHaveLength(2), { timeout: 4000 });
    act(() => FakeEventSource.last().send('candle', live(fourteen, 238)));
    expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent(
      'Живая свеча · 17:32:05',
    );
  });

  // Defect 3c of the stand: the API ends a broken stream with its own event «error» and then the stream closes, so one
  // stream tells two errors; it connects again once, not twice — not more than one connection in 2 seconds.
  it('connects again once in 2 seconds when a broken stream tells its error twice', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      routes();
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(FakeEventSource.opened).toHaveLength(1));

      for (let round = 0; round < 5; round++) {
        const source = FakeEventSource.last();
        act(() => {
          source.send('error', { message: 'Сервис данных не отвечает' });
          source.fail();
        });
        await act(() => vi.advanceTimersByTimeAsync(2_100));
      }

      expect(FakeEventSource.opened).toHaveLength(6);
      // A late error of a stream closed before does not open another.
      act(() => FakeEventSource.opened[0]!.fail());
      await act(() => vi.advanceTimersByTimeAsync(2_100));
      expect(FakeEventSource.opened).toHaveLength(6);
    } finally {
      vi.useRealTimers();
    }
  });

  // Task 18.24: a closed candle missed while the stream was broken comes from the history read again.  // Task 18.24: a closed candle missed while the stream was broken comes from the history read again.
  it('reads the history of the chart again after the stream connected again', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    const asked = chartQueries(requests).length;

    act(() => FakeEventSource.last().fail());
    await waitFor(() => expect(FakeEventSource.opened).toHaveLength(2), { timeout: 4000 });
    act(() => FakeEventSource.last().send('candle', live(fourteen, 238)));

    await waitFor(() => expect(chartQueries(requests).length).toBeGreaterThan(asked));
  });

  // Task 19.11: the first page read again moved right; the candles of the former first page it does not have stay.
  it('keeps the row whole when the first page read again moved right past the earlier pages', async () => {
    let now = fourteen;
    const route = chartRoute();
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': (request) => {
        const url = new URL(request.url);
        if (!url.searchParams.has('before')) {
          url.searchParams.set('before', String(now));
        }

        return route(new Request(url));
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
    await waitFor(() => expect(drawn.candles).toHaveLength(1000));

    now = fourteen + 2 * hour;
    act(() => FakeEventSource.last().send('candle', live(fourteen + 2 * hour, 238)));

    // 500 of the earlier page, 500 of the former first one and the 2 candles the new first page added.
    await waitFor(() => expect(drawn.candles).toHaveLength(1002));
    const times = drawn.candles.map((candle) => (candle as { time: number }).time);
    expect(new Set(times).size).toBe(times.length);
    expect(
      times.every((time, index) => index === 0 || time - times[index - 1]! === hour / 1000),
    ).toBe(true);
  });

  it('reads the history of the chart again when the live candle steps over a candle', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    act(() => FakeEventSource.last().send('candle', live(fourteen, 238)));
    const asked = chartQueries(requests).length;

    act(() => FakeEventSource.last().send('candle', live(fourteen + hour, 238.5)));
    expect(chartQueries(requests)).toHaveLength(asked);
    act(() => FakeEventSource.last().send('candle', live(fourteen + 3 * hour, 239)));

    await waitFor(() => expect(chartQueries(requests).length).toBeGreaterThan(asked));
  });

  // Scenario «Страницу закрыли».
  it('closes the stream with the page', async () => {
    routes();
    const { unmount } = renderApp('/market/SOLUSDT');
    await waitFor(() => expect(FakeEventSource.opened).toHaveLength(1));

    unmount();

    expect(FakeEventSource.last().closed).toBe(true);
  });
});

// Spec market-overview «Идеи на графике» and «OI и фандинг под графиком» (task 14.4).
describe('the ideas, the open interest and the funding on the chart', () => {
  const shortClosed = idea({
    id: 'short-1',
    strategy: 'funding-short',
    version: 4,
    timeframe: '4h',
    side: 'short',
    state: 'closed',
    moment: Date.UTC(2026, 10, 21, 8),
    exitTime: Date.UTC(2026, 10, 21, 12),
    exitReason: 'time',
    result: 0.0041,
  });
  const longOpen = idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) });

  // Scenario «Закрытая идея»: the chosen closed idea alone (change fix-pair-chart-and-local-time).
  it('marks the entry and the exit of the chosen closed idea', async () => {
    routes([longOpen, shortClosed]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=short-1');

    await waitFor(() =>
      expect(drawn.markers).toEqual(
        expect.arrayContaining([
          expect.objectContaining({
            time: Date.UTC(2026, 10, 21, 8) / 1000,
            text: '▼ шорт · funding-short',
          }),
          expect.objectContaining({
            time: Date.UTC(2026, 10, 21, 12) / 1000,
            text: 'выход по сроку +0.41 %',
          }),
        ]),
      ),
    );
  });

  // Scenario «Открытая идея»: the chosen open idea alone (change fix-pair-chart-and-local-time).
  it('marks the entry of the chosen open idea and draws its lines', async () => {
    routes([longOpen, shortClosed]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');

    await waitFor(() =>
      expect(drawn.markers).toEqual(
        expect.arrayContaining([
          expect.objectContaining({
            time: Date.UTC(2026, 10, 22, 13) / 1000,
            text: '▲ лонг · breakout-long',
          }),
        ]),
      ),
    );
    // Task 18.26: from the candle of the entry to the candle of the term, the term marked.
    expect(drawn.segments.map((line) => [line.title, line.data])).toEqual([
      [
        'вход 236.10',
        [
          { time: 13 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 236.1 },
          { time: 17 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 236.1 },
        ],
      ],
      [
        'стоп 231.38',
        [
          { time: 13 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 231.38 },
          { time: 17 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 231.38 },
        ],
      ],
      [
        'цель 245.54',
        [
          { time: 13 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 245.54 },
          { time: 17 * 3600 + Date.UTC(2026, 10, 22) / 1000, value: 245.54 },
        ],
      ],
    ]);
    // Task 19.14: the term is a label at the end of the lines, not a mark on the line.
    expect(drawn.segments.flatMap((line) => line.labels)).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ time: Date.UTC(2026, 10, 22, 17), text: 'срок 20:00' }),
      ]),
    );
    // The ideas draw no price lines: the only one is the mark of 50 % of the panel «Лонги, аккаунты» of the set by default.
    expect(drawn.lines.map((line) => line.price)).toEqual([50]);
    // Task 20.2: the slots after the last candle of 13:00 up to the term are empty points of the time scale.
    expect(drawn.slots).toEqual(
      [14, 15, 16, 17].map((at) => ({ time: Date.UTC(2026, 10, 22, at) / 1000 })),
    );
  });

  // Task 20.2: a term past a third of the bars in view ends the lines on the slot of the third, the labels kept in room.
  it('ends the lines of an idea with a far term on the slot a third of the bars in view away', async () => {
    routes([idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 13) + 200 * hour })]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    const end = Date.UTC(2026, 10, 22, 13) + 50 * hour;
    expect(drawn.slots).toHaveLength(50);
    expect(drawn.slots.at(-1)).toEqual({ time: end / 1000 });
    expect(drawn.segments.map((line) => (line.data.at(-1) as { time: number }).time)).toEqual([
      end / 1000,
      end / 1000,
      end / 1000,
    ]);
    expect(drawn.rightOffset).toBeGreaterThan(0);
  });

  // Task 20.2, seen with the library in Chromium: lines that come after the candles move the last bar of the time scale to
  // the slot of their term; the right edge goes past it by the room for the labels.
  it('leaves room for the labels past the term when the lines come after the candles', async () => {
    let answer: (response: Response) => void = () => undefined;
    routes([], {
      'GET /api/market/pairs/SOLUSDT/ideas': () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await waitFor(() => expect(drawn.logicalRange).not.toBeNull());

    answer(
      json({
        items: [longOpen],
        total: 1,
        page: 1,
        pageSize: 50,
        filterGone: false,
      }),
    );
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    // The last candle opens at 13:00 (index 499); the slot of the term of 17:00 is four bars after it.
    await waitFor(() =>
      expect(drawn.logicalRange!.to - (499 + 4)).toBe(Math.ceil((11 * 7 + 12) / 6)),
    );
  });

  // Task 19.14: the chart against the mockup 09-pair.  // Task 19.14: the chart against the mockup 09-pair.
  it('lays the chart out as the mockup: panels of about 90 pixels, scales with a point and labels right of the lines', async () => {
    putIndicators('volume', 'delta', 'interest', 'funding');
    routes([longOpen]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    expect(drawn.paneFactors).toEqual([4.5, 1, 1, 1, 1]);
    expect(drawn.paneLabels.map((label) => label?.split(' · ')[0])).toEqual([
      undefined,
      'Объём',
      'Покупки − продажи',
      'OI',
      'Фандинг, выплаты',
    ]);
    const margins = { top: 0.25, bottom: 0.15 };
    expect(drawn.scaleMargins).toEqual({
      volume: margins,
      delta: margins,
      interest: margins,
      funding: margins,
    });
    expect(
      (drawn.options.localization as { priceFormatter?: unknown } | undefined)?.priceFormatter,
    ).toBeUndefined();
    const format = (type: string) =>
      (drawn.seriesOptions[type] as { priceFormat: { formatter: (value: number) => string } })
        .priceFormat.formatter;
    expect(format('Candlestick')(236.1)).toBe('236.10');
    expect(format('funding')(0.0003)).toBe('0.0300 %');
    expect(format('interest')(1.15e9)).toBe('1.15 млрд');
    expect(format('volume')(12.345)).toBe('12.3');
    expect(format('delta')(-25_400)).toBe('-25.4 тыс');
    await waitFor(() =>
      expect(drawn.segments.flatMap((line) => line.labels.map((label) => label.text))).toEqual([
        'вход 236.10',
        'срок 20:00',
        'стоп 231.38',
        'цель 245.54',
      ]),
    );
    expect(drawn.segments.map((line) => line.title)).toEqual([
      'вход 236.10',
      'стоп 231.38',
      'цель 245.54',
    ]);
    expect(drawn.rightOffset).toBeGreaterThan(0);
  });

  // Task 19.1: the cleanup of the lines does not touch the chart removed before it.
  it('draws a new chart when the timeframe changes while the lines of an open idea are drawn', async () => {
    const requests = routes([longOpen]);
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));
    const charts = chartQueries(requests).length;

    await userEvent.click(screen.getByRole('radio', { name: '15m' }));

    await waitFor(() => expect(chartQueries(requests).length).toBeGreaterThan(charts));
    expect(history.location.search).toContain('timeframe=15m');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(screen.getByTestId('chart')).toBeInTheDocument();
    expect(screen.queryByText(/Something went wrong/)).toBeNull();
    await waitFor(() => expect(drawn.segments.map((line) => line.title)).toContain('вход 236.10'));
  });

  it('unmounts a chart with the lines of an open idea without an error', async () => {
    routes([longOpen]);
    const { unmount } = renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    expect(() => unmount()).not.toThrow();
  });

  // Scenario «Идея другого таймфрейма».
  it('puts the mark of an idea of 15m on the candle of 1h that its moment falls in', async () => {
    routes([
      idea({
        id: 'squeeze',
        timeframe: '15m',
        moment: Date.UTC(2026, 10, 22, 14, 15),
        state: 'closed',
        exitTime: Date.UTC(2026, 10, 22, 14, 30),
        exitReason: 'target',
        result: 0.01,
      }),
    ]);
    renderApp('/market/SOLUSDT?timeframe=1h&idea=squeeze');

    await waitFor(() =>
      expect(drawn.markers).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ time: fourteen / 1000, text: '▲ лонг · breakout-long' }),
        ]),
      ),
    );
  });

  // Task 18.22, scenario «Идеи на графике»: the chart asks the ideas of its window, apart from the table and its choices.
  it('keeps the lines of an open idea when the table shows the closed ones only', async () => {
    const requests = routes([], {
      'GET /api/market/pairs/SOLUSDT/ideas': (request) => {
        const query = new URL(request.url).searchParams;
        const items = query.get('state') === 'closed' ? [shortClosed] : [longOpen, shortClosed];
        return json({ items, total: items.length, page: 1, pageSize: 50, filterGone: false });
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() => expect(drawn.segments).toHaveLength(3));

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Статус' }), 'closed');
    await waitFor(() =>
      expect(
        within(screen.getByRole('table', { name: 'Идеи пары' })).getAllByRole('row'),
      ).toHaveLength(2),
    );

    expect(drawn.segments).toHaveLength(3);
    const chart = requests
      .map((request) => new URL(request.url))
      .filter(
        (url) => url.pathname === '/api/market/pairs/SOLUSDT/ideas' && url.searchParams.has('from'),
      );
    expect(chart.length).toBeGreaterThan(0);
    expect(chart.every((url) => !url.searchParams.has('state'))).toBe(true);
    expect(Number(chart.at(-1)!.searchParams.get('from'))).toBe(fourteen - 500 * hour);
  });

  // Task 18.22, scenario strategy-ideas «Клик по идее»: the table opens on the page of the idea it was led to.
  it('opens the table on the page of the idea it was led to', async () => {
    const requests = routes([], {
      'GET /api/market/pairs/SOLUSDT/ideas': (request) => {
        const query = new URL(request.url).searchParams;
        const second = query.get('idea') === 'short-1' || query.get('page') === '2';
        const items = second ? [shortClosed] : [longOpen];
        return json({ items, total: 60, page: second ? 2 : 1, pageSize: 50, filterGone: false });
      },
    });
    const { history } = renderApp('/market/SOLUSDT?timeframe=4h&idea=short-1');

    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    expect(await table.findByRole('row', { name: /short-1$/ })).toHaveAttribute(
      'aria-selected',
      'true',
    );
    await waitFor(() => expect(history.location.search).toContain('page=2'));
    expect(
      requests
        .map((request) => new URL(request.url))
        .some(
          (url) =>
            url.pathname === '/api/market/pairs/SOLUSDT/ideas' &&
            url.searchParams.get('idea') === 'short-1',
        ),
    ).toBe(true);
  });

  // Change fix-pair-chart-and-local-time, task 2.2: an idea chosen past the newest ideas of the window of the chart is
  // drawn from the rows of the table.
  it('draws the chosen idea from the table when it is not among the ideas of the window of the chart', async () => {
    const old = idea({
      id: 'old-1',
      strategy: 'old-breakout',
      state: 'closed',
      moment: Date.UTC(2026, 10, 10, 9),
      exitTime: Date.UTC(2026, 10, 10, 11),
      exitReason: 'stop',
      result: -0.02,
    });
    const newest = Array.from({ length: 200 }, (_, index) =>
      idea({ id: `new-${index}`, moment: Date.UTC(2026, 10, 22, 13) - index * hour }),
    );
    routes([], {
      'GET /api/market/pairs/SOLUSDT/ideas': (request) => {
        const query = new URL(request.url).searchParams;
        const items = query.has('from') ? newest : [old];
        return json({ items, total: items.length, page: 1, pageSize: 50, filterGone: false });
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1h&idea=old-1');

    await waitFor(() =>
      expect(drawn.markers).toEqual([
        expect.objectContaining({
          time: Date.UTC(2026, 10, 10, 9) / 1000,
          text: '▲ лонг · old-breakout',
        }),
        expect.objectContaining({
          time: Date.UTC(2026, 10, 10, 11) / 1000,
          text: 'выход по стопу -2.00 %',
        }),
      ]),
    );
  });

  // Scenario «Снять выбор» (task 2.3).
  it('takes the choice off when the chosen row is clicked again, and draws no ideas', async () => {
    routes([longOpen, shortClosed]);
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h&idea=short-1');
    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    await waitFor(() => expect(drawn.markers).toHaveLength(2));

    await userEvent.click(table.getByRole('row', { name: /short-1$/ }));

    await waitFor(() => expect(history.location.search).not.toContain('idea='));
    expect(table.getByRole('row', { name: /short-1$/ })).not.toHaveAttribute(
      'aria-selected',
      'true',
    );
    await waitFor(() => expect(drawn.markers).toHaveLength(0));
    expect(drawn.segments).toHaveLength(0);
  });

  // Scenario «Снять выбор» by the mark (task 2.3); a click on a candle without a mark keeps the choice.
  it('takes the choice off by a click on the mark of the chosen idea, not by a click on a candle', async () => {
    routes([longOpen, shortClosed]);
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h&idea=short-1');
    await waitFor(() => expect(drawn.markers).toHaveLength(2));

    act(() => drawn.click?.({ time: Date.UTC(2026, 10, 22, 9) / 1000 }));
    await nextFrame();
    expect(history.location.search).toContain('idea=short-1');

    act(() => drawn.click?.({ time: Date.UTC(2026, 10, 21, 12) / 1000 }));

    await waitFor(() => expect(history.location.search).not.toContain('idea='));
    await waitFor(() => expect(drawn.markers).toHaveLength(0));
  });

  // Scenarios «Панели под графиком» and «Отрицательная выплата».
  it('draws the open interest in USDT and the payments, a negative one red and downwards', async () => {
    putIndicators('volume', 'interest', 'funding');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(drawn.series.interest!.at(-1)).toEqual({
      time: (fourteen - hour) / 1000,
      value: 24_000 * 236,
    });
    expect(drawn.series.funding).toEqual([
      { time: (fourteen - 16 * hour) / 1000, value: 0.0001, color: '#3FB37F' },
      { time: (fourteen - 8 * hour) / 1000, value: -0.00004, color: '#E5484D' },
    ]);
    expect(drawn.paneLabels.slice(2)).toEqual(['OI · 5.66 млн', 'Фандинг, выплаты · -0.0040 %']);
  });

  // Task 19.7: the open interest comes by its own request; the candles and the payments do not wait for it.
  it('draws the candles and the payments before the open interest comes', async () => {
    putIndicators('volume', 'interest', 'funding');
    let answer: (response: Response) => void = () => undefined;
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
        new Promise<Response>((resolve) => {
          answer = (response) => resolve(response);
          void request;
        }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(drawn.series.funding).toHaveLength(2);
    expect(drawn.series.interest ?? []).toHaveLength(0);

    answer(interestRoute()(new Request('http://x/?timeframe=1h')) as Response);
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
  });

  it('keeps the chart when the open interest fails, says so and asks it again by the button', async () => {
    let fail = true;
    const requests = routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : interestRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    // The query is asked once more before it fails (`retry: 1`).
    expect(
      await screen.findByRole('alert', { name: 'OI графика' }, { timeout: 3_000 }),
    ).toHaveTextContent('Стенд не отдал OI');
    expect(drawn.candles).toHaveLength(500);
    expect(screen.queryByText(/Стенд не отдал свечи/)).toBeNull();

    fail = false;
    await userEvent.click(
      within(screen.getByRole('alert', { name: 'OI графика' })).getByRole('button', {
        name: 'Повторить',
      }),
    );
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(screen.queryByRole('alert', { name: 'OI графика' })).toBeNull();
    expect(
      requests.filter((request) => new URL(request.url).pathname.endsWith('/open-interest')).length,
    ).toBeGreaterThanOrEqual(2);
  });

  it('asks the open interest of an earlier page with the same end', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(drawn.series.interest).toHaveLength(1000));
    const before = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/open-interest'))
      .map((url) => url.searchParams.get('before'));
    expect(before).toContain(String(fourteen - 500 * hour));
  });

  // Task 20.6: the open interest of an earlier page that answers «loading» is asked again by the timer of the candles.
  it('asks the open interest of an earlier page again in 5 seconds while it loads', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let early = 0;
      routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) => {
          if (new URL(request.url).searchParams.has('before') && early++ === 0) {
            return json({ symbol: 'SOLUSDT', timeframe: '1h', loading: true, openInterest: [] });
          }

          return interestRoute()(request);
        },
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.series.interest).toHaveLength(500));

      await scrollChart({ from: 3, to: 120 });
      act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
      await waitFor(() => expect(drawn.candles).toHaveLength(1000));
      await waitFor(() => expect(early).toBe(1));
      expect(drawn.series.interest).toHaveLength(500);

      await act(() => vi.advanceTimersByTimeAsync(5_100));

      await waitFor(() => expect(drawn.series.interest).toHaveLength(1000));
      expect(early).toBe(2);
    } finally {
      vi.useRealTimers();
    }
  });

  // Task 20.6: «Повторить» asks again the open interest of an earlier page that failed, not only of the first.
  it('asks the open interest of an earlier page that failed again by the button', async () => {
    let fail = true;
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
        new URL(request.url).searchParams.has('before') && fail
          ? json({ title: 'сервис данных не ответил' }, 502)
          : interestRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
    const alert = await screen.findByRole('alert', { name: 'OI графика' });
    // The alert and the earlier candles come in one render, and the chart is given its candles by an effect after it:
    // at the moment the alert appears the chart still has the first 500.
    await waitFor(() => expect(drawn.candles).toHaveLength(1000));

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(drawn.series.interest).toHaveLength(1000));
    expect(screen.queryByRole('alert', { name: 'OI графика' })).toBeNull();
  });
});

// Task 18.25, confirmed in the browser: a point of a panel at a time no candle has puts an empty slot into the row of
// candles of the common time scale; the payments and the points of OI stand on the time of their candle.
describe('the rows of the panels under the chart', () => {
  const day = 24 * hour;
  const midnight = Date.UTC(2026, 10, 22);

  it('puts the payments of a day on its candle of 1d, summed, and every point on the time of a candle', async () => {
    putIndicators('volume', 'interest', 'funding');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': () =>
        json({
          symbol: 'SOLUSDT',
          timeframe: '1d',
          loading: false,
          openInterest: candlesBefore(midnight, day, 3).map((candle) => ({
            time: candle.openTime,
            value: 24_000,
          })),
        }),
      'GET /api/market/pairs/SOLUSDT/chart': () => {
        const candles = candlesBefore(midnight, day, 3);
        return json({
          symbol: 'SOLUSDT',
          timeframe: '1d',
          loading: false,
          candles,
          funding: [
            { time: midnight - 2 * day + 8 * hour, value: 0.0001 },
            { time: midnight - 2 * day + 16 * hour, value: 0.0002 },
            { time: midnight - day, value: -0.0001 },
            { time: midnight - day + 8 * hour, value: 0.00005 },
          ],
          historyEnd: true,
        });
      },
    });
    renderApp('/market/SOLUSDT?timeframe=1d');

    await waitFor(() => expect(drawn.series.funding).toHaveLength(2));
    const candleTimes = new Set(drawn.candles.map((candle) => (candle as { time: number }).time));
    const histogram = drawn.series.funding as { time: number; value: number }[];
    expect(histogram.map((bar) => bar.time)).toEqual([
      (midnight - 2 * day) / 1000,
      (midnight - day) / 1000,
    ]);
    expect(histogram[0]!.value).toBeCloseTo(0.0003, 12);
    expect(histogram[1]!.value).toBeCloseTo(-0.00005, 12);
    expect(histogram.every((bar) => candleTimes.has(bar.time))).toBe(true);
    expect(
      (drawn.series.interest as { time: number }[]).every((point) => candleTimes.has(point.time)),
    ).toBe(true);
    // The label tells the last bar of the panel: the payments of the last day summed.
    expect(drawn.paneLabels.at(-1)).toBe('Фандинг, выплаты · -0.0050 %');
  });
});

// Spec market-overview «Идеи пары» (task 14.5).
describe('the ideas of a pair', () => {
  // Change add-idea-score, task 3.5: spec idea-score «Балл в разделе «Идеи»» — the table of the ideas of a pair has the score.
  it('shows the score of an idea with its sign and tone', async () => {
    routes([idea({ id: 'long-1', score: -2 })]);
    renderApp('/market/SOLUSDT');

    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    const heads = table.getAllByRole('columnheader').map((head) => head.textContent);
    const cells = within(table.getByRole('row', { name: /long-1$/ })).getAllByRole('cell');
    const score = cells[heads.findIndex((head) => head?.startsWith('Балл'))]!;

    expect(within(score).getByText('-2')).toHaveClass('text-err');
  });

  // Scenario «Открытая и закрытые».
  it('has a row for each idea, the open one with «открыта» and the time left', async () => {
    routes([
      longOpen(),
      ...[1, 2, 3].map((day) =>
        idea({
          id: `closed-${day}`,
          state: 'closed',
          moment: Date.UTC(2026, 10, 22 - day, 8),
          exitTime: Date.UTC(2026, 10, 22 - day, 9),
          exitReason: 'time',
          result: 0.001,
        }),
      ),
    ]);
    renderApp('/market/SOLUSDT');

    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    expect(table.getAllByRole('row')).toHaveLength(5);
    expect(table.getByRole('row', { name: /long-1$/ })).toHaveTextContent(
      /открыта · \d+ ч \d+ мин/,
    );
    expect(screen.getByRole('tab', { name: /^Идеи/ })).toHaveTextContent('4');
  });

  // Task 20.8: «Вход, UTC+3», «Выход» and «Итог» stay on one line; the strategy gives way.
  it('keeps the times and the results of the ideas of a pair on one line', async () => {
    routes([longOpen()]);
    renderApp('/market/SOLUSDT');

    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    const heads = table.getAllByRole('columnheader').map((head) => head.textContent);
    const cells = within(table.getByRole('row', { name: /long-1$/ })).getAllByRole('cell');
    const cell = (title: string) => cells[heads.findIndex((head) => head?.startsWith(title))]!;

    expect(cell('Стратегия')).toHaveClass('w-full', 'max-w-0');
    for (const title of ['Вход, UTC+3', 'Выход', 'Итог']) {
      expect(cell(title)).toHaveClass('whitespace-nowrap');
    }
  });

  // Task 21.3 and scenario «Три метки»: the table of the ideas of a pair has room for the name and keeps two labels and «+N».
  it('shows two labels and «+N» in the table of the ideas of a pair', async () => {
    routes([idea({ id: 'long-1', labels: ['⚡ всплеск', '↓ BTC', '↓ пара'] })]);
    renderApp('/market/SOLUSDT');

    const table = within(await screen.findByRole('table', { name: 'Идеи пары' }));
    const heads = table.getAllByRole('columnheader').map((head) => head.textContent);
    const cells = within(table.getByRole('row', { name: /long-1$/ })).getAllByRole('cell');
    const labels = within(cells[heads.findIndex((head) => head?.startsWith('Метки'))]!);

    expect(labels.getByText('⚡ всплеск')).toBeInTheDocument();
    expect(labels.getByText('↓ BTC')).toBeInTheDocument();
    expect(labels.queryByText('↓ пара')).toBeNull();
    expect(labels.getByText('+1')).toBeInTheDocument();
    expect(cells[heads.findIndex((head) => head?.startsWith('Стратегия'))]).not.toHaveClass(
      'font-mono',
    );
  });

  // Scenario «Состояние».
  it('asks only the open ideas of the pair when «открытые» is chosen', async () => {
    const requests = routes([longOpen()]);
    renderApp('/market/SOLUSDT');
    await screen.findByRole('table', { name: 'Идеи пары' });

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Статус' }), 'open');

    await waitFor(() =>
      expect(
        requests
          .map((request) => new URL(request.url))
          .filter(
            (url) =>
              url.pathname === '/api/market/pairs/SOLUSDT/ideas' && !url.searchParams.has('from'),
          )
          .at(-1)!
          .searchParams.get('state'),
      ).toBe('open'),
    );
  });

  // Scenario «Идей нет».
  it('says there were no ideas on the pair yet', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    expect(await screen.findByText('Идей по этой паре ещё не было.')).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Идеи пары' })).toBeNull();
  });

  function longOpen() {
    return idea({ id: 'long-1' });
  }
});

// Change add-pump-events, task 7.1: spec pump-events «Отметка пампа на графике» on the page of a pair.
describe('the marks of the pump on the page of a pair', () => {
  const ten = Date.UTC(2026, 10, 22, 10);
  const longOpen = idea({ id: 'long-1', until: Date.UTC(2026, 10, 22, 17) });
  const pumps = () => json([{ moment: ten, price: 230.5, rise: 0.34, turnover: 2_100_000 }]);
  const pumpMarks = () =>
    drawn.markers.filter((mark) => (mark as { text?: string }).text?.startsWith('памп'));

  it('reads the events of the pair and marks the candle of the event', async () => {
    const requests = routes([], { 'GET /api/market/pairs/SOLUSDT/pumps': pumps });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() =>
      expect(pumpMarks()).toEqual([
        expect.objectContaining({ time: Date.UTC(2026, 10, 22, 9) / 1000, text: 'памп +34 %' }),
      ]),
    );
    expect(
      requests.some(
        (request) => new URL(request.url).pathname === '/api/market/pairs/SOLUSDT/pumps',
      ),
    ).toBe(true);
  });

  // Scenarios «Выбрана идея» and «Выбор снят».
  it('takes the mark off while an idea is chosen and puts it back when the choice is taken off', async () => {
    routes([longOpen], { 'GET /api/market/pairs/SOLUSDT/pumps': pumps });
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h&idea=long-1');
    await waitFor(() =>
      expect(drawn.markers).toEqual([expect.objectContaining({ text: '▲ лонг · breakout-long' })]),
    );
    expect(pumpMarks()).toEqual([]);

    act(() => drawn.click?.({ time: Date.UTC(2026, 10, 22, 13) / 1000 }));

    await waitFor(() => expect(history.location.search).not.toContain('idea='));
    await waitFor(() => expect(pumpMarks()).toHaveLength(1));
  });

  it('chooses no idea when the mark of the pump is clicked', async () => {
    routes([longOpen], { 'GET /api/market/pairs/SOLUSDT/pumps': pumps });
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(pumpMarks()).toHaveLength(1));
    const id = (pumpMarks()[0] as { id: string }).id;

    act(() => drawn.click?.({ time: Date.UTC(2026, 10, 22, 9) / 1000, hoveredObjectId: id }));
    await nextFrame();

    expect(history.location.search).not.toContain('idea=');
  });

  it('has no mark on the page of a share of MOEX, whose events come empty', async () => {
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/strategies': () => json([]),
      'GET /api/market/pairs/SBER': () =>
        json(share('SBER', 'Сбер Банк', { trading: { open: true, nextOpen: null } })),
      'GET /api/market/pairs/SBER/chart': (request) =>
        json({ ...chartPage(request), symbol: 'SBER' }),
      'GET /api/market/pairs/SBER/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
      'GET /api/market/pairs/SBER/pumps': () => json([]),
    });
    renderApp('/market/SBER?timeframe=1h');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await waitFor(() =>
      expect(
        requests.some(
          (request) => new URL(request.url).pathname === '/api/market/pairs/SBER/pumps',
        ),
      ).toBe(true),
    );
    expect(pumpMarks()).toEqual([]);
  });
});

// Change add-manual-trades, task 6.3: spec manual-trades «Кнопки „Лонг“ и „Шорт“».
describe('the entry by hand on the page of a pair', () => {
  const main = {
    id: 'a1',
    name: 'Основной',
    exchange: 'bybit',
    uid: 1,
    apiKey: 'k',
    brokerAccount: null,
    brokerAccountName: null,
    marginMode: 'ISOLATED_MARGIN',
    tariff: null,
    createdAt: '2026-11-27T11:20:00Z',
  };

  function manualRoutes(state: Partial<RiskState> = {}, held: readonly Trade[] = []) {
    return routes([], {
      'GET /api/market/pairs/SOLUSDT/pumps': () => json([]),
      'GET /api/risk/bybit/state': () => json(riskState(state)),
      'GET /api/accounts': () => json([main]),
      'GET /api/trades': tradePage(held),
      'POST /api/trades/manual/preview': () =>
        json(preview({ price: 238.42, ideaEntry: null, ideaTarget: null, until: null })),
    });
  }

  const button = (name: 'Лонг' | 'Шорт') => screen.findByRole('button', { name });

  // Scenario «Можно войти».
  it('has «Лонг» and «Шорт», and «Лонг» opens the window of a long of the pair', async () => {
    manualRoutes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    const long = await button('Лонг');
    await waitFor(() => expect(long).toBeEnabled());
    expect(await button('Шорт')).toBeEnabled();
    await userEvent.click(long);

    const dialog = within(await screen.findByRole('dialog', { name: 'Вход в сделку' }));
    expect(dialog.getByText('SOLUSDT')).toBeInTheDocument();
    expect(dialog.getByText('лонг')).toBeInTheDocument();
    expect(
      await dialog.findByText(/без идеи · по рынку · цена сейчас 238\.42/),
    ).toBeInTheDocument();
  });

  // Scenario «По паре уже есть сделка».
  it('marks the pair «в сделке» with a link to the window of the trade and keeps the buttons', async () => {
    manualRoutes({}, [trade({ id: 'trade-sol' })]);
    const { history } = renderApp('/market/SOLUSDT?timeframe=1h');

    const mark = await screen.findByRole('link', { name: 'Сделка SOLUSDT' });
    expect(mark).toHaveTextContent('в сделке');
    await waitFor(async () => expect(await button('Лонг')).toBeEnabled());
    await userEvent.click(mark);

    await waitFor(() => expect(history.location.pathname).toBe('/trades'));
    expect(history.location.search).toContain('trade=trade-sol');
  });

  // Scenarios «Стоп-кран», «Аккаунтов нет», «Пределы не заданы».
  it.each<[Partial<RiskState>, string]>([
    [
      {
        halt: {
          haltedAt: Date.UTC(2026, 11, 3),
          loss: 52,
          limit: 50,
          notClosed: [],
          liftedAt: null,
        },
      },
      'вход запрещён стоп-краном',
    ],
    [{ accounts: 0, bybitAccounts: 0 }, 'добавьте аккаунт в «Аккаунтах»'],
    [{ limitsSet: false }, 'задайте пределы в разделе «Риск»'],
  ])('disables both buttons with the reason in the hint', async (state, reason) => {
    manualRoutes(state);
    renderApp('/market/SOLUSDT?timeframe=1h');

    const long = await button('Лонг');
    await waitFor(() => expect(long).toHaveAttribute('title', reason));
    expect(long).toBeDisabled();
    expect(await button('Шорт')).toBeDisabled();
    expect(await button('Шорт')).toHaveAttribute('title', reason);
  });

  // Scenario manual-trades «Пара Т-Инвест».
  it('has no «Лонг» and «Шорт» on the page of a share of MOEX', async () => {
    fakeApi({
      ...baseRoutes(),
      'GET /api/strategies': () => json([]),
      'GET /api/market/pairs/SBER': () =>
        json(share('SBER', 'Сбер Банк', { trading: { open: true, nextOpen: null } })),
      'GET /api/market/pairs/SBER/chart': (request) =>
        json({ ...chartPage(request), symbol: 'SBER' }),
      'GET /api/market/pairs/SBER/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
      'GET /api/market/pairs/SBER/pumps': () => json([]),
      'GET /api/risk/bybit/state': () => json(riskState()),
    });
    renderApp('/market/SBER?timeframe=1h');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(screen.queryByRole('button', { name: 'Лонг' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Шорт' })).toBeNull();
  });
});

// Change redesign-pair-page, task 2.7: spec pair-indicators «Окно каталога», «Подпись и снятие панели», «Набор помнится в
// браузере»; spec market-overview «OI и фандинг под графиком».
describe('the catalog of indicators on the page of a pair', () => {
  // Scenario «Первый вход».
  it('draws «Объём», «Покупки − продажи», «OI», «Ликвидации» and «Лонги, аккаунты» in a browser where the set was never changed', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(panelNames()).toEqual([
      'Объём',
      'Покупки − продажи',
      'OI',
      'Ликвидации',
      'Лонги, аккаунты',
    ]);
  });

  // Scenario «Испорченная запись».
  it('draws the set by default when the record of the set cannot be read', async () => {
    localStorage.setItem('profit-fox.pair-indicators', '{broken');
    routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(panelNames()).toEqual([
      'Объём',
      'Покупки − продажи',
      'OI',
      'Ликвидации',
      'Лонги, аккаунты',
    ]);
  });

  // Scenario «Добавить панель».
  it('puts the panel «CVD» under the chart by «Добавить», the catalog staying open', async () => {
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    const charts = vi.mocked(createChart).mock.calls.length;

    const catalog = await openCatalog();
    await userEvent.click(
      within(within(catalog).getByRole('listitem', { name: 'CVD' })).getByRole('button', {
        name: 'Добавить',
      }),
    );

    expect(panelNames()).toEqual([
      'Объём',
      'Покупки − продажи',
      'OI',
      'Ликвидации',
      'Лонги, аккаунты',
      'CVD',
    ]);
    expect(drawn.series.cvd).toHaveLength(500);
    expect(within(catalog).getByRole('listitem', { name: 'CVD' })).toHaveTextContent('включён');
    expect(screen.getByRole('dialog', { name: 'Индикаторы' })).toBeInTheDocument();
    expect(screen.getByRole('toolbar', { name: 'Управление графиком' })).toHaveTextContent(
      'Индикаторы · 6',
    );
    expect(vi.mocked(createChart).mock.calls.length).toBe(charts);
  });

  // Scenarios «Панели под графиком» and «Отрицательная выплата» by the catalog.
  it('draws the line of OI and the bars of the payments put on in the catalog, a negative one red', async () => {
    putIndicators('volume');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    const catalog = await openCatalog();
    for (const name of ['OI', 'Фандинг, выплаты']) {
      await userEvent.click(
        within(within(catalog).getByRole('listitem', { name })).getByRole('button', {
          name: 'Добавить',
        }),
      );
    }

    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(drawn.series.funding).toEqual([
      { time: (fourteen - 16 * hour) / 1000, value: 0.0001, color: '#3FB37F' },
      { time: (fourteen - 8 * hour) / 1000, value: -0.00004, color: '#E5484D' },
    ]);
    expect(panelNames()).toEqual(['Объём', 'OI', 'Фандинг, выплаты']);
  });

  // Scenario «Панель выключена» and «Убрать индикатор».
  it('takes the bars of the payments off by the catalog, the other panels staying', async () => {
    putIndicators('volume', 'funding', 'interest');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.series.funding).toHaveLength(2));

    const catalog = await openCatalog();
    await userEvent.click(
      within(within(catalog).getByRole('listitem', { name: 'Фандинг, выплаты' })).getByRole(
        'button',
        { name: 'Убрать «Фандинг, выплаты»' },
      ),
    );

    expect(drawn.series.funding).toBeUndefined();
    expect(panelNames()).toEqual(['Объём', 'OI']);
    expect(drawn.series.interest).toHaveLength(500);
  });

  // Scenario «Убрать с панели».
  it('takes «CVD» off by the button of its panel, and the catalog offers it again', async () => {
    putIndicators('volume', 'cvd');
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.series.cvd).toHaveLength(500));

    await userEvent.click(screen.getByRole('button', { name: 'Убрать панель «CVD»' }));

    expect(panelNames()).toEqual(['Объём']);
    const catalog = await openCatalog();
    expect(
      within(within(catalog).getByRole('listitem', { name: 'CVD' })).getByRole('button', {
        name: 'Добавить',
      }),
    ).toBeInTheDocument();
  });

  // Scenario «Другая пара», with «CVD» for RSI, which comes with the technical indicators (task 3.4).
  it('draws the panel put on for one pair on the chart of another', async () => {
    routes([], {
      'GET /api/market/pairs/ETHUSDT': () => json(pair('ETHUSDT')),
      'GET /api/market/pairs/ETHUSDT/chart': chartRoute(),
      'GET /api/market/pairs/ETHUSDT/chart/open-interest': interestRoute(),
      'GET /api/market/pairs/ETHUSDT/chart/long-short': longShortChartRoute(),
      'GET /api/market/pairs/ETHUSDT/long-short': () => json(longShortOf(4)),
      'GET /api/market/pairs/ETHUSDT/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    });
    const { unmount } = renderApp('/market/SOLUSDT');
    const catalog = await openCatalog();
    await userEvent.click(
      within(within(catalog).getByRole('listitem', { name: 'CVD' })).getByRole('button', {
        name: 'Добавить',
      }),
    );
    unmount();
    resetDrawn();

    renderApp('/market/ETHUSDT');

    await waitFor(() => expect(drawn.series.cvd).toHaveLength(500));
    expect(panelNames()).toEqual([
      'Объём',
      'Покупки − продажи',
      'OI',
      'Ликвидации',
      'Лонги, аккаунты',
      'CVD',
    ]);
  });

  // Scenario «Применить шаблон» on the page.
  it('puts the panels of «Поток заявок» in place of the set', async () => {
    putIndicators('volume', 'funding');
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    const catalog = await openCatalog();
    await userEvent.click(
      within(within(catalog).getByRole('region', { name: 'Шаблоны' })).getByRole('button', {
        name: /^Поток заявок/,
      }),
    );

    expect(panelNames()).toEqual(['Объём', 'Покупки − продажи', 'CVD', 'OI']);
    expect(drawn.series.funding).toBeUndefined();
  });

  // Change redesign-pair-page, task 2.8: spec pair-indicators «Панель без данных», scenario «Ликвидации не пришли» on the
  // panel «OI» whose request fails.
  it('keeps the panel «OI» in its place with the failure and «Повторить», the candles and the other panels drawn', async () => {
    let fail = true;
    putIndicators('volume', 'interest', 'cvd');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : interestRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «OI»' });
    const alert = await within(panel).findByRole(
      'alert',
      { name: 'OI графика' },
      { timeout: 3_000 },
    );
    expect(alert).toHaveTextContent('Стенд не отдал OI: сервис данных не ответил');
    expect(panelNames()).toEqual(['Объём', 'OI', 'CVD']);
    expect(drawn.candles).toHaveLength(500);
    expect(drawn.series.volume).toHaveLength(500);
    expect(drawn.series.cvd).toHaveLength(500);

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });

  it('tells nothing of the failed open interest while its panel is off', async () => {
    putIndicators('volume');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': () =>
        json({ title: 'сервис данных не ответил' }, 502),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    await new Promise((resolve) => setTimeout(resolve, 1_200));
    expect(screen.queryByRole('alert', { name: 'OI графика' })).toBeNull();
    expect(panelNames()).toEqual(['Объём']);
  });

  // Change redesign-pair-page, task 3.5: scenario «Период RSI» on the page.
  it('counts RSI again with the period 7 given in the catalog, its panel «RSI 7»', async () => {
    putIndicators('volume', 'rsi');
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.series['RSI 14']).toHaveLength(486));

    const catalog = await openCatalog();
    const period = within(within(catalog).getByRole('group', { name: 'RSI 14' })).getByRole(
      'spinbutton',
      { name: 'Период' },
    );
    await userEvent.clear(period);
    await userEvent.type(period, '7{Enter}');

    expect(panelNames()).toEqual(['Объём', 'RSI 7']);
    expect(drawn.series['RSI 7']).toHaveLength(493);
  });

  // Change redesign-pair-page, task 3.5: scenario «Две средние» on the page.
  it('draws two lines «SMA 50» and «SMA 200» put on in the catalog', async () => {
    putIndicators('volume');
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    const catalog = await openCatalog();
    for (const period of ['50', '200']) {
      await userEvent.click(
        within(within(catalog).getByRole('listitem', { name: 'SMA' })).getByRole('button', {
          name: 'Добавить',
        }),
      );
      const field = within(within(catalog).getByRole('group', { name: 'SMA 20' })).getByRole(
        'spinbutton',
        { name: 'Период' },
      );
      await userEvent.clear(field);
      await userEvent.type(field, `${period}{Enter}`);
    }

    expect(drawn.series['SMA 50']).toHaveLength(451);
    expect(drawn.series['SMA 200']).toHaveLength(301);
    expect(panelNames()).toEqual(['Объём']);
  });

  // Change redesign-pair-page, task 3.6: the template «Теханализ» on the page.
  it('draws SMA 50, SMA 200 and Bollinger over the candles and «Объём», RSI and MACD under them by «Теханализ»', async () => {
    routes();
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    const catalog = await openCatalog();
    await userEvent.click(
      within(within(catalog).getByRole('region', { name: 'Шаблоны' })).getByRole('button', {
        name: /^Теханализ/,
      }),
    );

    expect(panelNames()).toEqual(['Объём', 'RSI 14', 'MACD 12 26 9']);
    expect(drawn.series['SMA 50']).toHaveLength(451);
    expect(drawn.series['SMA 200']).toHaveLength(301);
    expect(drawn.series['Боллинджер 20 2']).toHaveLength(481);
    expect(drawn.series.interest).toBeUndefined();
    expect(screen.getByRole('toolbar', { name: 'Управление графиком' })).toHaveTextContent(
      'Индикаторы · 6',
    );
  });

  it('closes the catalog by Escape', async () => {
    routes();
    renderApp('/market/SOLUSDT');
    await openCatalog();

    await userEvent.keyboard('{Escape}');

    expect(screen.queryByRole('dialog', { name: 'Индикаторы' })).toBeNull();
  });
});

// Change redesign-pair-page, task 4.9: spec pair-summary «Сводка за 24 часа».
describe('the summary of 24 hours of a pair', () => {
  const summary = () =>
    within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
      name: 'Сводка за 24 ч',
    });
  const rows = () =>
    within(summary())
      .getAllByRole('term')
      .map((term) => [term.textContent, term.nextElementSibling?.textContent]);

  // Scenario «Полная сводка»: the liquidations and the share of longs of the accounts from their own requests (5.7, 6.6).
  it('shows the status of 24 hours and the rows of the price, the open interest, the net buys, the liquidations, the longs and the funding', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(rows()).toEqual([
        ['Цена', '+4.37 %'],
        ['OI', '-1.2 %'],
        ['Чистые покупки', '+124 млн $'],
        ['Ликвидации', '10.0 млн $'],
        ['Лонги', '58 %'],
        ['Фандинг, выплаты', '+0.0412 %'],
      ]),
    );
    expect(within(summary()).getByLabelText('Статус за 24 ч')).toHaveTextContent('закрытие шортов');
  });

  // Scenario «Ликвидации не пришли».
  it('has no row of the liquidations when they did not come, the other rows and the status shown', async () => {
    windowRoutes(windowsOfSol(), {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json({ title: 'сервис данных не ответил' }, 502),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(rows().map((row) => row[0])).toContain('Лонги'));
    expect(rows().map((row) => row[0])).toEqual([
      'Цена',
      'OI',
      'Чистые покупки',
      'Лонги',
      'Фандинг, выплаты',
    ]);
    expect(within(summary()).getByLabelText('Статус за 24 ч')).toHaveTextContent('закрытие шортов');
  });

  it('writes «неполные» in the row of the liquidations of a day with minutes heard not wholly', async () => {
    windowRoutes(windowsOfSol(), {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json(liquidationsOf({ windows: { 1440: [6_100_000, 3_900_000, true] } })),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(rows()).toContainEqual(['Ликвидации', '10.0 млн $']));
  });

  // Scenario «Статуса нет».
  it('says «без явного движения» in place of the status, the rows with numbers shown', async () => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 1440 ? { ...window, change: 0.0005, status: null } : window,
      ),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(within(summary()).queryAllByRole('term')).not.toHaveLength(0));
    expect(within(summary()).getByLabelText('Статус за 24 ч')).toHaveTextContent(
      'без явного движения',
    );
    expect(rows()[0]).toEqual(['Цена', '+0.05 %']);
  });

  it('shows no row whose value is empty', async () => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 1440
          ? { ...window, openInterestChange: null, netBuys: null, status: null }
          : window,
      ),
      // A pair the exchange tells no ratio of: no row of the longs either.
      {
        'GET /api/market/pairs/SOLUSDT/long-short': () =>
          json(longShortOf(null, Array<number | null>(10).fill(null))),
      },
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(within(summary()).queryAllByRole('term')).not.toHaveLength(0));
    expect(rows().map(([term]) => term)).toEqual(['Цена', 'Фандинг, выплаты']);
  });

  it('says that it has no data while the snapshot has no windows', async () => {
    windowRoutes(null);
    renderApp('/market/SOLUSDT');

    expect(await screen.findByLabelText('Цена')).toHaveTextContent('238.42');
    expect(summary()).toHaveTextContent('данных нет');
  });

  // Change redesign-pair-page, task 11.1: the explanations under the rows (spec pair-summary «Пояснения цены, лонгов и
  // фандинга в сводке», «Пояснения покупок и ликвидаций в сводке», mockup 34).
  const notes = () =>
    Object.fromEntries(
      within(summary())
        .getAllByRole('term')
        .map((term) => [
          term.textContent,
          term.parentElement?.querySelector('[aria-label="Пояснение"]')?.textContent ?? null,
        ]),
    );

  // Scenarios «Шорты закрывают», «Лонги сутки назад», «Покупок чуть больше», «Доли ликвидаций».
  it('explains the price by the status, the net buys by the share of buys, the liquidations by their shares and the longs by the day before', async () => {
    windowRoutes(windowsOfSol());
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(notes()).toEqual({
        Цена: 'шорты закрывают позиции',
        OI: null,
        'Чистые покупки': 'покупки 52 % оборота · покупок чуть больше продаж',
        Ликвидации: 'лонги 61 %, шорты 39 %',
        Лонги: 'аккаунтов в лонге, сутки назад 56 %',
        'Фандинг, выплаты': 'лонги платят шортам',
      }),
    );
  });

  it.each([
    ['longsOpening', 'лонги набирают позиции'],
    ['shortsOpening', 'шорты набирают позиции'],
    ['shortsClosing', 'шорты закрывают позиции'],
    ['longsClosing', 'лонги закрывают позиции'],
  ])('explains the price of the status %s as «%s»', async (status, words) => {
    windowRoutes(
      windowsOfSol().map((window) => (window.minutes === 1440 ? { ...window, status } : window)),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Цена']).toBe(words));
  });

  // Scenario «Цена без статуса».
  it('has no explanation of the price without a status', async () => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 1440 ? { ...window, change: 0.0005, status: null } : window,
      ),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Чистые покупки']).not.toBeUndefined());
    expect(notes()['Цена']).toBeNull();
  });

  // Scenarios «Поровну», «Продаж заметно больше» and the bounds of the words: by the whole percent shown.
  it.each([
    [0.55, 'покупки 55 % оборота · покупок заметно больше'],
    [0.546, 'покупки 55 % оборота · покупок заметно больше'],
    [0.544, 'покупки 54 % оборота · покупок чуть больше продаж'],
    [0.496, 'покупки 50 % оборота · поровну'],
    [0.49, 'покупки 49 % оборота · продаж чуть больше покупок'],
    [0.46, 'покупки 46 % оборота · продаж чуть больше покупок'],
    [0.45, 'покупки 45 % оборота · продаж заметно больше'],
    [0.3, 'покупки 30 % оборота · продаж заметно больше'],
  ])('explains a share of buys of %s as «%s»', async (buyShare, words) => {
    windowRoutes(
      windowsOfSol().map((window) => (window.minutes === 1440 ? { ...window, buyShare } : window)),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Чистые покупки']).toBe(words));
  });

  it('has no explanation of the net buys without the share of buys', async () => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 1440 ? { ...window, buyShare: null } : window,
      ),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Цена']).toBe('шорты закрывают позиции'));
    expect(notes()['Чистые покупки']).toBeNull();
  });

  // Review of group 11, scenario «Ноль неполных ликвидаций»: a zero heard not wholly keeps «неполные».
  it('writes «неполные» after the shares of the liquidations of a day heard not wholly, and under a zero heard so', async () => {
    let windows: Record<number, LiquidationWindow> = { 1440: [6_100_000, 3_900_000, true] };
    windowRoutes(windowsOfSol(), {
      'GET /api/market/pairs/SOLUSDT/liquidations': () => json(liquidationsOf({ windows })),
    });
    const { unmount } = renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Ликвидации']).toBe('лонги 61 %, шорты 39 % · неполные'));
    unmount();

    windows = { 1440: [0, 0, true] };
    const second = renderApp('/market/SOLUSDT');
    await waitFor(() => expect(rows()).toContainEqual(['Ликвидации', '0']));
    expect(notes()['Ликвидации']).toBe('неполные');
    second.unmount();

    windows = { 1440: [0, 0] };
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(rows()).toContainEqual(['Ликвидации', '0']));
    expect(notes()['Ликвидации']).toBeNull();
  });

  // Scenario «Шорты платят»; a sum of zero has no explanation.
  it.each([
    [-0.0001, 'шорты платят лонгам'],
    [0, null],
  ])('explains a funding of %s as %s', async (fundingSum, words) => {
    windowRoutes(
      windowsOfSol().map((window) =>
        window.minutes === 1440 ? { ...window, fundingSum } : window,
      ),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Цена']).toBe('шорты закрывают позиции'));
    expect(notes()['Фандинг, выплаты']).toBe(words);
  });

  it('explains the longs without the day before when the change of a day is unknown', async () => {
    windowRoutes(windowsOfSol(), {
      'GET /api/market/pairs/SOLUSDT/long-short': () =>
        json(longShortOf(1, Array<number | null>(10).fill(null))),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(notes()['Лонги']).toBe('аккаунтов в лонге'));
    expect(rows()).toContainEqual(['Лонги', '58 %']);
  });

  // Spec pair-summary «Сводка за 24 часа»: the block is renewed with the header, from the same answer.
  it('is renewed with the header', async () => {
    let change = 0.0437;
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(
          pair('SOLUSDT', {
            price: 238.42,
            change24h: change,
            windows: windowsOfSol().map((window) =>
              window.minutes === 1440 ? { ...window, change } : window,
            ),
          }),
        ),
    });
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      renderApp('/market/SOLUSDT');
      await waitFor(() => expect(rows()[0]).toEqual(['Цена', '+4.37 %']));

      change = 0.051;
      await act(() => vi.advanceTimersByTimeAsync(60_000));

      await waitFor(() => expect(rows()[0]).toEqual(['Цена', '+5.10 %']));
      expect(screen.getByLabelText('Цена')).toHaveTextContent('+5.10 % за 24 ч');
    } finally {
      vi.useRealTimers();
    }
  });
});

// Change redesign-pair-page, task 6.5: spec pair-long-short «Плитка «Лонги / шорты»», «Источник доли лонгов», «Доля лонгов
// по свечам», «Пара без доли лонгов»; the row of the windows and of the summary.
describe('the long/short ratio of a pair', () => {
  const tile = () =>
    within(screen.getByLabelText('Шапка пары'))
      .getAllByRole('group')
      .find((group) => group.firstElementChild?.textContent === 'Лонги / шорты')!;

  // Scenario «Перевес лонгов».
  it('shows 58 / 42 % in its tile and a bar whose green part is 58 % of it', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('58 / 42 %'),
    );
    expect(within(tile()).getByTestId('long-bar')).toHaveStyle({ width: '58.12%' });
  });

  // Scenario «Подсказка».
  it('says in the tip of the tile that it counts the accounts of Bybit, not the size of their positions', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('58 / 42 %'),
    );
    expect(tile()).toHaveAccessibleDescription(
      'Доля аккаунтов Bybit с позицией в лонге и в шорте, без учёта размера позиций',
    );
  });

  // Scenario «Точка устарела».
  it('puts a dash in the tile when the last point came 40 minutes ago', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { price: 238.42, windows: windowsOfSol() })),
      'GET /api/market/pairs/SOLUSDT/long-short': () => json(longShortOf(40)),
    });
    renderApp('/market/SOLUSDT?tab=windows');

    // The answer of the ratio came: the row of its windows shows it. Before it the tile has a dash too.
    await screen.findByRole('table', { name: 'Окна пары' });
    await waitFor(() => expect(windowRow('Лонги, аккаунты')[0]).toBe('+2.1 п.п.'));
    expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('—');
  });

  // Scenario «Плитки шапки»: seven tiles, «Ликвидации 24 ч» before «Лонги / шорты».
  it('shows the tile after «Ликвидации 24 ч», the seventh of the header', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await screen.findByLabelText('Цена');
    expect(
      within(screen.getByLabelText('Шапка пары'))
        .getAllByRole('group')
        .map((group) => group.firstElementChild?.textContent),
    ).toEqual([
      'Цена',
      'Оборот 24 ч',
      'OI',
      'Фандинг',
      'До выплаты',
      'Ликвидации 24 ч',
      'Лонги / шорты',
    ]);
  });

  // Scenario «Час» of «Доля лонгов по свечам», and the mark of 50 %.
  it('draws the panel «Лонги, аккаунты» in percent with a mark of 50 %', async () => {
    putIndicators('volume', 'longs');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.series.longs).toHaveLength(500));
    expect((drawn.series.longs as { value: number }[]).at(-1)!.value).toBeCloseTo(57.31, 9);
    expect(drawn.paneLabels[2]).toBe('Лонги, аккаунты · 57.3 %');
    expect(drawn.lines.map((line) => line.price)).toEqual([50]);
  });

  // Review of group 7 (a fix of the hook of group 6): the first page read again moved with the time keeps the points of the
  // candles it no longer has, as the liquidations do.
  it('keeps the points of the candles the first page read again no longer has', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let end = fourteen;
      putIndicators('volume', 'longs');
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/long-short': longShortChartRoute(hour, () => end),
      });
      const firstPages = () =>
        requests
          .map((request) => new URL(request.url))
          .filter(
            (url) => url.pathname.endsWith('/chart/long-short') && !url.searchParams.has('before'),
          ).length;
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.series.longs).toHaveLength(500));
      const oldest = (fourteen - 500 * hour) / 1000;

      end = fourteen + 2 * hour;
      const asked = firstPages();
      await act(() => vi.advanceTimersByTimeAsync(15_100));
      await waitFor(() => expect(firstPages()).toBeGreaterThan(asked));
      await act(() => vi.advanceTimersByTimeAsync(100));

      const times = (drawn.series.longs as { time: number }[]).map((point) => point.time);
      expect(times).toContain(oldest);
    } finally {
      vi.useRealTimers();
    }
  });

  // Scenario «Ранние страницы» for the panel of the ratio.
  it('reads the ratio of an earlier page of candles with the same end', async () => {
    putIndicators('volume', 'longs');
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.series.longs).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(drawn.series.longs).toHaveLength(1000));
    const before = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/chart/long-short'))
      .map((url) => url.searchParams.get('before'));
    expect(before).toContain(String(fourteen - 500 * hour));
  });

  // Scenario «Контракт на акцию» of «Пара без доли лонгов».
  it('says in the panel that the exchange does not tell the ratio of a pair without points, and puts dashes', async () => {
    putIndicators('volume', 'longs');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/long-short': () =>
        json(longShortOf(null, Array<number | null>(10).fill(null))),
      'GET /api/market/pairs/SOLUSDT/chart/long-short': (request) =>
        json({
          symbol: 'SOLUSDT',
          timeframe: new URL(request.url).searchParams.get('timeframe'),
          loading: false,
          points: [],
        }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «Лонги, аккаунты»' });
    await waitFor(() =>
      expect(panel).toHaveTextContent('Биржа не сообщает долю лонгов по этой паре'),
    );
    expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('—');
  });

  // Change redesign-pair-page, review of group 6: a feed of the pair silent for more than a day gives no last point, but the
  // history of the chart has points — the panel draws them and says nothing of the exchange.
  it('says nothing of the exchange when the chart has points of the ratio and the last day has none', async () => {
    putIndicators('volume', 'longs');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/long-short': () =>
        json(longShortOf(null, Array<number | null>(10).fill(null))),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.series.longs).toHaveLength(500));
    const panel = screen.getByRole('group', { name: 'Панель «Лонги, аккаунты»' });
    await waitFor(() => expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('—'));
    expect(panel).not.toHaveTextContent('Биржа не сообщает');
  });

  // Spec pair-indicators «Панель без данных» for the panel of the ratio.
  it('keeps the panel in its place with the failure and «Повторить» when the ratio of the chart fails', async () => {
    let fail = true;
    putIndicators('volume', 'longs');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/long-short': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : longShortChartRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «Лонги, аккаунты»' });
    const alert = await within(panel).findByRole('alert', {}, { timeout: 3_000 });
    expect(alert).toHaveTextContent('Стенд не отдал долю лонгов');
    expect(drawn.candles).toHaveLength(500);

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(drawn.series.longs).toHaveLength(500));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });

  // The row of the windows: the change of the share of longs in percentage points.
  it('shows the change of the share of longs of every window in points', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { price: 238.42, windows: windowsOfSol() })),
      'GET /api/market/pairs/SOLUSDT/long-short': () =>
        json(longShortOf(4, [0, 0.001, -0.002, 0.004, 0.013, 0.021, null, 0.03, -0.011, 0.021])),
    });
    renderApp('/market/SOLUSDT?tab=windows');

    await screen.findByRole('table', { name: 'Окна пары' });
    await waitFor(() =>
      expect(windowRow('Лонги, аккаунты')).toEqual([
        '0.0 п.п.',
        '+0.1 п.п.',
        '-0.2 п.п.',
        '+0.4 п.п.',
        '+1.3 п.п.',
        '+2.1 п.п.',
        '—',
        '+3.0 п.п.',
        '-1.1 п.п.',
        '+2.1 п.п.',
      ]),
    );
  });

  // Spec pair-summary «Сводка за 24 часа»: the share of longs of the accounts with its change of the day.
  it('shows the share of longs with its change of a day in the summary', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { price: 238.42, windows: windowsOfSol() })),
    });
    renderApp('/market/SOLUSDT');

    const summary = () =>
      within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
        name: 'Сводка за 24 ч',
      });
    await waitFor(() =>
      expect(
        within(summary())
          .getAllByRole('term')
          .map((term) => [term.textContent, term.nextElementSibling?.textContent]),
      ).toEqual([
        ['Цена', '+4.37 %'],
        ['OI', '-1.2 %'],
        ['Чистые покупки', '+124 млн $'],
        ['Ликвидации', '10.0 млн $'],
        ['Лонги', '58 %'],
        ['Фандинг, выплаты', '+0.0412 %'],
      ]),
    );
  });

  it('shows no row of the longs in the summary when the last point is stale', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT': () =>
        json(pair('SOLUSDT', { price: 238.42, windows: windowsOfSol() })),
      'GET /api/market/pairs/SOLUSDT/long-short': () => json(longShortOf(40)),
    });
    renderApp('/market/SOLUSDT?tab=windows');

    const summary = () =>
      within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
        name: 'Сводка за 24 ч',
      });
    // The answer of the ratio came: the row of its windows shows it.
    await screen.findByRole('table', { name: 'Окна пары' });
    await waitFor(() => expect(windowRow('Лонги, аккаунты')[0]).toBe('+2.1 п.п.'));
    await waitFor(() => expect(within(summary()).queryAllByRole('term')).not.toHaveLength(0));
    expect(
      within(summary())
        .getAllByRole('term')
        .map((term) => term.textContent),
    ).not.toContain('Лонги');
  });
});

// Change redesign-pair-page, review of group 6: spec pair-page-layout «Сбой одного источника» — a panel whose read failed is
// asked again by the next renewal of the page, as the other blocks; «Повторить» stays.
describe('the panels of data after a failure', () => {
  it('draws the ratio of the chart on the next renewal after a failure, without «Повторить»', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = true;
      putIndicators('volume', 'longs');
      routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/long-short': (request) =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : longShortChartRoute()(request),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      const panel = await screen.findByRole('group', { name: 'Панель «Лонги, аккаунты»' });
      await act(() => vi.advanceTimersByTimeAsync(1_500));
      expect(within(panel).getByRole('alert')).toHaveTextContent('Стенд не отдал долю лонгов');

      fail = false;
      await act(() => vi.advanceTimersByTimeAsync(15_000));

      await waitFor(() => expect(drawn.series.longs).toHaveLength(500));
      expect(within(panel).queryByRole('alert')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('draws the open interest on the next renewal after a failure, without «Повторить»', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = true;
      routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : interestRoute()(request),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await screen.findByRole('group', { name: 'Панель «OI»' });
      await act(() => vi.advanceTimersByTimeAsync(1_500));
      expect(screen.getByRole('alert', { name: 'OI графика' })).toBeInTheDocument();

      fail = false;
      await act(() => vi.advanceTimersByTimeAsync(15_000));

      await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
      expect(screen.queryByRole('alert', { name: 'OI графика' })).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('asks the open interest of an earlier page that failed again on the next renewal', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = true;
      routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
          new URL(request.url).searchParams.has('before') && fail
            ? json({ title: 'сервис данных не ответил' }, 502)
            : interestRoute()(request),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.series.interest).toHaveLength(500));

      await scrollChart({ from: 3, to: 120 });
      act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
      await screen.findByRole('alert', { name: 'OI графика' });

      fail = false;
      await act(() => vi.advanceTimersByTimeAsync(15_000));

      await waitFor(() => expect(drawn.series.interest).toHaveLength(1000));
      expect(screen.queryByRole('alert', { name: 'OI графика' })).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});

// Change redesign-pair-page, review of group 6: the repeat of the open interest of an earlier page that failed keeps one
// timer a page — «Повторить» pressed during a failure adds no chain of requests, and none is asked after the page went.
describe('the repeats of the open interest of an earlier page', () => {
  it('asks one request a renewal after three presses of «Повторить» during a failure, and none after the page went', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
          new URL(request.url).searchParams.has('before')
            ? json({ title: 'сервис данных не ответил' }, 502)
            : interestRoute()(request),
      });
      const early = () =>
        requests.filter(
          (request) =>
            new URL(request.url).pathname === '/api/market/pairs/SOLUSDT/chart/open-interest' &&
            new URL(request.url).searchParams.has('before'),
        ).length;
      const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
      await scrollChart({ from: 3, to: 120 });
      act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

      for (let press = 0; press < 3; press++) {
        const alert = await screen.findByRole('alert', { name: 'OI графика' });
        const asked = early();
        await act(() => within(alert).getByRole('button', { name: 'Повторить' }).click());
        await waitFor(() => expect(early()).toBe(asked + 1));
      }
      await screen.findByRole('alert', { name: 'OI графика' });

      const before = early();
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(100));
      expect(early()).toBe(before + 1);

      act(() => history.push('/market'));
      const gone = early();
      await act(() => vi.advanceTimersByTimeAsync(45_000));
      expect(early()).toBe(gone);
    } finally {
      vi.useRealTimers();
    }
  });
});

// Change redesign-pair-page, review of group 6: spec pair-page-layout «Сбой одного источника» — a ratio of the pair that
// failed shows nothing of before.
describe('the long/short ratio of a pair that failed', () => {
  it('puts dashes in the tile and the row of the windows and no row in the summary, the rest of the page as before', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = false;
      routes([], {
        'GET /api/market/pairs/SOLUSDT': () =>
          json(pair('SOLUSDT', { price: 238.42, windows: windowsOfSol() })),
        'GET /api/market/pairs/SOLUSDT/long-short': () =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : json(longShortOf(4)),
      });
      renderApp('/market/SOLUSDT?timeframe=1h&tab=windows');
      const summaryRows = () =>
        within(
          within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
            name: 'Сводка за 24 ч',
          }),
        )
          .getAllByRole('term')
          .map((term) => term.textContent);
      await waitFor(() =>
        expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('58 / 42 %'),
      );
      await waitFor(() => expect(summaryRows()).toContain('Лонги'));
      expect(windowRow('Лонги, аккаунты')[0]).toBe('+2.1 п.п.');

      fail = true;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));

      await waitFor(() => expect(screen.getByLabelText('Лонги / шорты')).toHaveTextContent('—'));
      expect(summaryRows()).not.toContain('Лонги');
      expect(summaryRows()).toContain('Цена');
      expect(windowRow('Лонги, аккаунты')).toEqual(Array<string>(10).fill('—'));
      expect(windowRow('Цена')[9]).toBe('+4.37 %');
      expect(drawn.candles).toHaveLength(500);
    } finally {
      vi.useRealTimers();
    }
  });
});

/**
 * The answer of the indicators of SOLUSDT at 238.42 (change redesign-pair-page, spec pair-summary): the six levels of
 * scenario «Шесть уровней», RSI of four timeframes, the averages of scenario «Восходящий порядок», the pair against BTC
 * of scenario «Сильнее BTC» and the place of its open interest of scenario «Высокий OI».
 */
function indicatorsOf(overrides: Record<string, unknown> = {}) {
  const level = (price: number, side: string, ...days: number[]) => ({
    price,
    distance: price / 238.42 - 1,
    marks: days.map((term) => ({ side, days: term })),
  });
  return {
    symbol: 'SOLUSDT',
    loading: false,
    price: 238.42,
    levels: [
      level(264, 'high', 30),
      level(252.8, 'high', 7),
      level(241.1, 'high', 1),
      level(229.3, 'low', 1),
      level(221.75, 'low', 7),
      level(198.4, 'low', 30),
    ],
    rsi: [
      { timeframe: '1h', value: 74.2 },
      { timeframe: '4h', value: 51.24 },
      { timeframe: '1d', value: 28.4 },
      { timeframe: '1w', value: 54.6 },
    ],
    sma50: { value: 221, distance: 238.42 / 221 - 1 },
    sma200: { value: 187.5, distance: 238.42 / 187.5 - 1 },
    order: 'rising',
    againstBtc: { change7d: 0.065, change30d: -0.038, correlation: 0.81, beta: 1.34 },
    // A rate of a year (change redesign-pair-page, task 11.13): a deviation of 3.87 % a day, and that of BTC.
    volatility: 0.7394,
    btcVolatility: 0.41,
    rsiPlace: { share: 340 / 365, days: 365, year: 365, percent: 93 },
    yearDays: 365,
    interestPlace: 0.94,
    ...overrides,
  };
}

describe('the key levels and the indicators now of a pair', () => {
  const block = (name: string) =>
    within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
      name,
    });
  const levelRows = () =>
    within(block('Ключевые уровни'))
      .getAllByRole('listitem')
      .map((item) => [...item.children].map((cell) => cell.textContent));
  const indicatorRows = () =>
    within(block('Индикаторы сейчас'))
      .getAllByRole('term')
      .map((term) => [
        term.textContent,
        term.nextElementSibling?.textContent,
        term.nextElementSibling?.nextElementSibling?.textContent,
      ]);
  const row = (caption: string) => indicatorRows().find((item) => item[0] === caption);
  const withIndicators = (answer: unknown, extra: Record<string, FakeRoute> = {}) =>
    routes([], { 'GET /api/market/pairs/SOLUSDT/indicators': () => json(answer), ...extra });

  // Scenario «Шесть уровней».
  it('stands the six levels from the highest down with the price now between them and their distance from it', async () => {
    withIndicators(indicatorsOf());
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(levelRows()).toEqual([
        ['+10.7 %', 'макс 30 д', '264.00'],
        ['+6.0 %', 'макс 7 д', '252.80'],
        ['+1.1 %', 'макс 24 ч', '241.10'],
        ['сейчас', 'Текущая цена', '238.42'],
        ['-3.8 %', 'мин 24 ч', '229.30'],
        ['-7.0 %', 'мин 7 д', '221.75'],
        ['-16.8 %', 'мин 30 д', '198.40'],
      ]),
    );
  });

  // Scenario «Один максимум на два срока».
  it('names one price that is the high of 7 and 30 days «макс 7 д · 30 д»', async () => {
    const answer = indicatorsOf();
    withIndicators({
      ...answer,
      levels: [
        {
          price: 264,
          distance: 264 / 238.42 - 1,
          marks: [
            { side: 'high', days: 7 },
            { side: 'high', days: 30 },
          ],
        },
        ...answer.levels.slice(2),
      ],
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(levelRows()[0]).toEqual(['+10.7 %', 'макс 7 д · 30 д', '264.00']));
  });

  // Scenario «Перекуплен на часе», and the other marks of RSI.
  it('marks RSI of 70 and more «перекуплен», of 30 and less «перепродан», and between them «нейтрально»', async () => {
    withIndicators(indicatorsOf());
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('RSI 1h')).toEqual(['RSI 1h', '74.2', 'перекуплен']));
    expect(row('RSI 4h')).toEqual(['RSI 4h', '51.2', 'нейтрально']);
    expect(row('RSI 1D')).toEqual(['RSI 1D', '28.4', 'перепродан · выше 93 % значений за год']);
    expect(row('RSI 1W')).toEqual(['RSI 1W', '54.6', 'нейтрально']);
  });

  // Scenario «Восходящий порядок».
  it('shows the distance of the price from SMA 50 and SMA 200 and the order «восходящий»', async () => {
    withIndicators(indicatorsOf());
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('SMA 50')?.[1]).toBe('+7.9 %'));
    expect(row('SMA 200')?.[1]).toBe('+27.2 %');
    expect(row('Порядок')?.[1]).toBe('восходящий');
  });

  // Defect 5 of the stand: the averages are written as the price of the pair, as in the header and the levels.
  it('writes the values of SMA 50 and SMA 200 as the price of the pair', async () => {
    withIndicators(
      indicatorsOf({
        sma50: { value: 67805.822, distance: 0.01 },
        sma200: { value: 187.5, distance: 238.42 / 187.5 - 1 },
      }),
    );
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('SMA 50')?.[2]).toBe('SMA 50: 67\u00a0805.8'));
    expect(row('SMA 200')?.[2]).toBe('SMA 200: 187.50');
  });

  // Scenario «Истории мало».
  it('puts a dash in the rows of SMA 200 and of the order with 120 daily candles', async () => {
    withIndicators(indicatorsOf({ sma200: null, order: null }));
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('SMA 50')?.[1]).toBe('+7.9 %'));
    expect(row('SMA 200')?.[1]).toBe('—');
    expect(row('Порядок')?.[1]).toBe('—');
  });

  // Scenarios «Сильнее BTC» and «Бета».
  it('shows the pair against BTC in points, its correlation and its beta', async () => {
    withIndicators(indicatorsOf());
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(row('К BTC за 7 д')).toEqual(['К BTC за 7 д', '+6.5 п.п.', 'сильнее BTC']),
    );
    expect(row('К BTC за 30 д')).toEqual(['К BTC за 30 д', '-3.8 п.п.', 'слабее BTC']);
    expect(row('Корреляция, 30 д')).toEqual(['Корреляция, 30 д', '0.81', 'бета 1.34']);
    // Scenario «Волатильность годовых».
    expect(row('30 дней, годовых')).toEqual(['30 дней, годовых', '74 %', 'BTC 41 %']);
  });

  // Scenarios «RSI за неполный год» and «RSI меньше месяца»: the place of the daily RSI by the days it is counted over.
  it('writes over how many days the place of the daily RSI is counted, and nothing without it', async () => {
    withIndicators(indicatorsOf({ rsiPlace: { share: 0.8, days: 120, year: 365, percent: 80 } }));
    const { unmount } = renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(row('RSI 1D')).toEqual(['RSI 1D', '28.4', 'перепродан · выше 80 % значений за 120 д']),
    );
    expect(row('RSI 1h')).toEqual(['RSI 1h', '74.2', 'перекуплен']);
    unmount();

    withIndicators(
      indicatorsOf({
        rsiPlace: null,
        rsi: [
          { timeframe: '1h', value: 74.2 },
          { timeframe: '4h', value: 51.24 },
          { timeframe: '1d', value: 55 },
          { timeframe: '1w', value: 54.6 },
        ],
      }),
    );
    renderApp('/market/SOLUSDT');
    await waitFor(() => expect(row('RSI 1D')).toEqual(['RSI 1D', '55.0', 'нейтрально']));
  });

  // Review of group 11, scenario «Максимум года»: over all the days before, under none, and the percent rounded down.
  // Closing review of group 11: the whole percent comes from the server — 29 of 100 is 29, which the double of the browser
  // floored to 28.
  it.each([
    [1, 100, 'перепродан · максимум за год'],
    [0, 0, 'перепродан · минимум за год'],
    [0.29, 29, 'перепродан · выше 29 % значений за год'],
  ])('writes the place %s of the daily RSI as «%s»', async (place, percent, words) => {
    withIndicators(indicatorsOf({ rsiPlace: { share: place, days: 365, year: 365, percent } }));
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('RSI 1D')).toEqual(['RSI 1D', '28.4', words]));
  });

  // Closing review of group 11: the caption of the volatility comes from the answer of the indicators, not from that of the
  // pair, which may still load.
  it('captions the volatility by the days of a year of the answer of the indicators', async () => {
    withIndicators(indicatorsOf({ yearDays: 252, btcVolatility: null }));
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(row('30 торговых дней, годовых')).toEqual(['30 торговых дней, годовых', '74 %', '']),
    );
  });

  // Scenario «Страница BTC».
  it('has no rows against BTC on the page of BTCUSDT and has its volatility', async () => {
    withIndicators(indicatorsOf({ againstBtc: null, btcVolatility: null }));
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('30 дней, годовых')).toEqual(['30 дней, годовых', '74 %', '']));
    expect(indicatorRows().map((item) => item[0])).not.toContain('К BTC за 7 д');
    expect(indicatorRows().map((item) => item[0])).not.toContain('Корреляция, 30 д');
    expect(within(block('Индикаторы сейчас')).queryByText('К биткоину')).not.toBeInTheDocument();
  });

  // Scenario «Высокий OI».
  it('writes «выше 94 % за год» under the open interest in the header', async () => {
    withIndicators(indicatorsOf());
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(screen.getByLabelText('Место OI за год')).toHaveTextContent('выше 94 % за год'),
    );
  });

  // Scenario «Молодая пара».
  it('has no line under the open interest without its place', async () => {
    withIndicators(indicatorsOf({ interestPlace: null }));
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(row('RSI 1h')?.[1]).toBe('74.2'));
    expect(screen.queryByLabelText('Место OI за год')).not.toBeInTheDocument();
  });

  // Spec «Обновление и ответ «Индикаторов сейчас»»: a share has the levels, RSI, the averages and the volatility, and no
  // rows against BTC.
  it('shows the blocks of a share without the rows against BTC', async () => {
    routes([], {
      'GET /api/market/pairs/SBER': () =>
        json(
          share('SBER', 'Сбер Банк', { price: 238.42, trading: { open: true, nextOpen: null } }),
        ),
      'GET /api/market/pairs/SBER/chart': (request) =>
        json({ ...chartPage(request), symbol: 'SBER' }),
      'GET /api/market/pairs/SBER/ideas': () =>
        json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
      'GET /api/market/pairs/SBER/pumps': () => json([]),
      'GET /api/market/pairs/SBER/indicators': () =>
        json(
          indicatorsOf({
            symbol: 'SBER',
            againstBtc: null,
            interestPlace: null,
            btcVolatility: null,
            rsiPlace: { share: 0.5, days: 252, year: 252, percent: 50 },
            yearDays: 252,
          }),
        ),
    });
    renderApp('/market/SBER');

    await waitFor(() => expect(levelRows()).toHaveLength(7));
    expect(row('RSI 1h')?.[1]).toBe('74.2');
    expect(row('SMA 50')?.[1]).toBe('+7.9 %');
    // Review of group 11, scenarios «Волатильность акции» and «Год акции»: 30 trading days, a year of 252 of them.
    expect(row('30 торговых дней, годовых')).toEqual(['30 торговых дней, годовых', '74 %', '']);
    expect(row('RSI 1D')?.[2]).toBe('перепродан · выше 50 % значений за год');
    expect(indicatorRows().map((item) => item[0])).not.toContain('К BTC за 7 д');
  });

  // Spec pair-page-layout «Сбой одного источника».
  // Review of group 8: the blocks show their figures first, so that «данных нет» after the failure is that of the failure.
  it('says that the two blocks have no data when their request fails, and the summary stays', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = false;
      windowRoutes(windowsOfSol(), {
        'GET /api/market/pairs/SOLUSDT/indicators': () =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : json(indicatorsOf()),
      });
      renderApp('/market/SOLUSDT');
      await waitFor(() => expect(levelRows()).toHaveLength(7));
      expect(row('RSI 1h')?.[1]).toBe('74.2');

      fail = true;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));

      await waitFor(() => expect(block('Ключевые уровни')).toHaveTextContent('данных нет'));
      expect(within(block('Ключевые уровни')).queryAllByRole('listitem')).toHaveLength(0);
      expect(block('Индикаторы сейчас')).toHaveTextContent('данных нет');
      expect(within(block('Индикаторы сейчас')).queryAllByRole('term')).toHaveLength(0);
      expect(block('Сводка за 24 ч')).toHaveTextContent('+4.37 %');
    } finally {
      vi.useRealTimers();
    }
  });

  // The common rule of the panels: a request that failed is asked again at the next renewal.
  it('asks again after a failure and shows the blocks when the request answers', async () => {
    let fail = true;
    withIndicators(undefined, {
      'GET /api/market/pairs/SOLUSDT/indicators': () =>
        fail ? json({ status: 502 }, 502) : json(indicatorsOf()),
    });
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      renderApp('/market/SOLUSDT');
      await waitFor(() => expect(block('Ключевые уровни')).toHaveTextContent('данных нет'));
      fail = false;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));
      await waitFor(() => expect(levelRows()).toHaveLength(7));
    } finally {
      vi.useRealTimers();
    }
  });

  it('shows no figures of before when the request fails after an answer', async () => {
    let fail = false;
    withIndicators(undefined, {
      'GET /api/market/pairs/SOLUSDT/indicators': () =>
        fail ? json({ status: 502 }, 502) : json(indicatorsOf()),
    });
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      renderApp('/market/SOLUSDT');
      await waitFor(() => expect(levelRows()).toHaveLength(7));
      fail = true;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));
      await waitFor(() => expect(block('Ключевые уровни')).toHaveTextContent('данных нет'));
      expect(block('Индикаторы сейчас')).toHaveTextContent('данных нет');
    } finally {
      vi.useRealTimers();
    }
  });
});

/**
 * The answer of the spot of SOLUSDT (change redesign-pair-page, spec pair-spot): the basis of scenario «Фьючерс дороже»,
 * the turnovers of scenario «Фьючерс в восемь раз больше», the net buys of 1, 4 and 24 hours — «Рост на фьючерсе» over 4
 * hours, «Спот ровный» over the hour — and the open interest of scenario «Два контракта».
 */
function spotOf(overrides: Record<string, unknown> = {}) {
  return {
    symbol: 'SOLUSDT',
    loading: false,
    spotSymbol: 'SOLUSDT',
    coin: 'SOL',
    basis: 238.42 / 238.2 - 1,
    basisMinute: Date.UTC(2026, 10, 22, 14, 36),
    contractTurnover: 3.1e9,
    spotTurnover: 380e6,
    // The eleven periods of mockup 42 with their changes (change redesign-pair-page, task 11.18).
    periods: (
      [
        [5, -0.8e6, -0.63, 0.1e6, 0.12, 'spotBuysFuturesSells'],
        [15, 3.3e6, 3.36, 0.4e6, 1.43, 'bothBuy'],
        [60, 28.8e6, 0.84, 3e3, 0.35, null],
        [240, 18e6, 0.77, -4e6, -1.07, 'futuresBuySpotSells'],
        [720, -32e6, -2.51, -3.1e6, -2.22, 'bothSell'],
        [1440, 60e6, 0.34, 8e6, 0.08, 'bothBuy'],
        [4320, 210e6, 0.8, -9.2e6, -7.4, 'futuresBuySpotSells'],
        [10080, -56e6, -0.17, 8e6, 6.52, 'spotBuysFuturesSells'],
        [43200, -235e6, -0.15, 0.7e6, 1.02, 'spotBuysFuturesSells'],
        [129600, -690e6, -0.15, -44e6, -9.99, 'bothSell'],
        [525600, -2.5e9, -0.89, -93e6, null, 'bothSell'],
      ] as const
    ).map(([minutes, contractNetBuys, contractChange, spotNetBuys, spotChange, leader]) => ({
      minutes,
      contractNetBuys,
      contractChange,
      spotNetBuys,
      spotChange,
      leader,
    })),
    interest: [
      {
        symbol: 'SOLUSDT',
        quote: 'USDT',
        coins: 4_784_000,
        usd: 4_784_000 * 238.42,
        share: 4_784_000 / 5_196_000,
      },
      {
        symbol: 'SOLPERP',
        quote: 'USDC',
        coins: 412_000,
        usd: 412_000 * 238.42,
        share: 412_000 / 5_196_000,
      },
    ],
    ...overrides,
  };
}

// Change redesign-pair-page, task 9.5: the tab «Спот и монета» (spec pair-spot, mockup 42 without the spread and the
// depth of the spot).
describe('the tab «Спот и монета» of a pair', () => {
  const panel = () => screen.getByRole('tabpanel', { name: 'Спот и монета' });
  const tile = (name: string) => within(panel()).getByRole('group', { name });
  const tableRows = () =>
    within(within(panel()).getByRole('table', { name: 'Чистые покупки: фьючерс и спот' }))
      .getAllByRole('row')
      .slice(1)
      .map((row) =>
        within(row)
          .getAllByRole('cell')
          .map((cell) => cell.textContent),
      );
  const interestRows = () =>
    within(within(panel()).getByRole('table', { name: 'OI монеты' }))
      .getAllByRole('row')
      .slice(1)
      .map((row) =>
        within(row)
          .getAllByRole('cell')
          .map((cell) => cell.textContent),
      );
  const withSpot = (answer: unknown) =>
    routes([], { 'GET /api/market/pairs/SOLUSDT/spot': () => json(answer) });

  // Scenario «Фьючерс дороже».
  it('shows the basis with «фьючерс дороже»', async () => {
    withSpot(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tile('Базис, фьючерс − спот')).toHaveTextContent('+0.09 %'));
    expect(tile('Базис, фьючерс − спот')).toHaveTextContent('фьючерс дороже');
  });

  it('says «фьючерс дешевле» of a basis below zero', async () => {
    withSpot(spotOf({ basis: -0.00021 }));
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tile('Базис, фьючерс − спот')).toHaveTextContent('-0.02 %'));
    expect(tile('Базис, фьючерс − спот')).toHaveTextContent('фьючерс дешевле');
  });

  // Scenario «Спот молчит».
  it('puts a dash in the tile of the basis without one', async () => {
    withSpot(spotOf({ basis: null, basisMinute: null }));
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tile('Оборот, фьючерс / спот')).toHaveTextContent('×8.2'));
    expect(within(tile('Базис, фьючерс − спот')).getByLabelText('Базис')).toHaveTextContent('—');
    expect(tile('Базис, фьючерс − спот')).not.toHaveTextContent(/фьючерс (дороже|дешевле)/);
  });

  // Review of group 9: a basis of exactly zero is neither dearer nor cheaper.
  it('shows a basis of zero as 0.00 % without a word and without a colour', async () => {
    withSpot(spotOf({ basis: 0 }));
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() =>
      expect(within(tile('Базис, фьючерс − спот')).getByLabelText('Базис')).toHaveTextContent(
        /^0\.00 %$/,
      ),
    );
    expect(tile('Базис, фьючерс − спот')).not.toHaveTextContent(/фьючерс (дороже|дешевле)/);
    expect(within(tile('Базис, фьючерс − спот')).getByLabelText('Базис')).toHaveClass('text-text');
  });

  // Review of group 9: an amount under a thousand is written as it is, as the net buys are.
  it('writes an amount under a thousand as it is, not as 0 тыс', async () => {
    withSpot(
      spotOf({
        interest: [{ symbol: 'SOLUSDT', quote: 'USDT', coins: 2, usd: 476.84, share: null }],
      }),
    );
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(interestRows()).toEqual([['SOLUSDT · USDT', '2 SOL', '477 $', '']]));
  });

  // Review of group 9: the amounts of coins are in the coin the answer names — PEPE for a contract of 1000 PEPE.
  it('writes the amounts of coins in the coin the answer names', async () => {
    const answer = spotOf();
    withSpot({ ...answer, coin: 'PEPE', interest: [{ ...answer.interest[0], share: null }] });
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(interestRows()[0]?.[1]).toBe('4.78 млн PEPE'));
  });

  // Scenario «Фьючерс в восемь раз больше».
  it('shows the turnovers of the contract and of the spot and their ratio', async () => {
    withSpot(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tile('Оборот, фьючерс / спот')).toHaveTextContent('×8.2'));
    expect(tile('Оборот, фьючерс / спот')).toHaveTextContent('3.1 млрд $ · 380 млн $');
  });

  // Scenarios «Сутки», «Рост на фьючерсе», «Спот ровный», «Одиннадцать периодов», «Час к прошлому часу» and «Прошлый
  // период пуст».
  it('shows the net buys of the contract and of the spot over eleven periods with their changes and the word of who leads the price', async () => {
    withSpot(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tableRows()).toHaveLength(11));
    expect(
      within(within(panel()).getByRole('table', { name: 'Чистые покупки: фьючерс и спот' }))
        .getAllByRole('columnheader')
        .map((header) => header.textContent),
    ).toEqual(['Период', 'Фьючерс, $', 'Изменение', 'Спот, $', 'Изменение', 'Что происходит']);
    expect(tableRows()).toEqual([
      ['5 минут', '-0.8 млн $', '-63 %', '+0.1 млн $', '+12 %', 'покупает спот, фьючерс продаёт'],
      ['15 минут', '+3.3 млн $', '+336 %', '+0.4 млн $', '+143 %', 'покупают оба рынка'],
      ['1 час', '+28.8 млн $', '+84 %', '+3 тыс $', '+35 %', ''],
      ['4 часа', '+18 млн $', '+77 %', '-4 млн $', '-107 %', 'покупает фьючерс, спот продаёт'],
      ['12 часов', '-32 млн $', '-251 %', '-3.1 млн $', '-222 %', 'продают оба рынка'],
      ['24 часа', '+60 млн $', '+34 %', '+8 млн $', '+8 %', 'покупают оба рынка'],
      ['3 дня', '+210 млн $', '+80 %', '-9.2 млн $', '-740 %', 'покупает фьючерс, спот продаёт'],
      ['7 дней', '-56 млн $', '-17 %', '+8 млн $', '+652 %', 'покупает спот, фьючерс продаёт'],
      ['30 дней', '-235 млн $', '-15 %', '+0.7 млн $', '+102 %', 'покупает спот, фьючерс продаёт'],
      ['3 месяца', '-690 млн $', '-15 %', '-44 млн $', '-999 %', 'продают оба рынка'],
      ['Год', '-2.50 млрд $', '-89 %', '-93 млн $', '—', 'продают оба рынка'],
    ]);
    expect(panel()).toHaveTextContent('изменение — к прошлому такому же периоду');
  });

  // Review of group 11, scenario «Больше 999 процентов»: a change past 999 % by its size is written ±999 %, as mockup 42.
  it('writes a change past 999 % as +999 % or -999 %', async () => {
    const answer = spotOf();
    withSpot({
      ...answer,
      periods: answer.periods.map((period) =>
        period.minutes === 60
          ? { ...period, contractChange: 12.5, spotChange: -15 }
          : period.minutes === 240
            ? { ...period, contractChange: 9.99 }
            : period,
      ),
    });
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tableRows()[2]?.[2]).toBe('+999 %'));
    expect(tableRows()[2]?.[4]).toBe('-999 %');
    expect(tableRows()[3]?.[2]).toBe('+999 %');
  });

  it('writes a change that rounds to zero as 0 % without a sign', async () => {
    const answer = spotOf();
    withSpot({
      ...answer,
      periods: answer.periods.map((period) =>
        period.minutes === 60 ? { ...period, contractChange: -0.004 } : period,
      ),
    });
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() => expect(tableRows()[2]?.[2]).toBe('0 %'));
  });

  // Scenario «Покупки неизвестны».
  it('puts a dash where the net buys are unknown', async () => {
    const answer = spotOf();
    withSpot({
      ...answer,
      periods: answer.periods.map((period) =>
        period.minutes === 1440
          ? { ...period, spotNetBuys: null, spotChange: null, leader: null }
          : period,
      ),
    });
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() =>
      expect(tableRows()[5]).toEqual(['24 часа', '+60 млн $', '+34 %', '—', '—', '']),
    );
  });

  // Scenario «Два контракта».
  it('shows the open interest of the coin over its contracts in USDT and USDC with their shares and the sum', async () => {
    withSpot(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() =>
      expect(interestRows()).toEqual([
        ['SOLUSDT · USDT', '4.78 млн SOL', '1.14 млрд $', '92 %'],
        ['SOLPERP · USDC', '412 тыс SOL', '98 млн $', '8 %'],
        ['Всего', '5.2 млн SOL', '1.24 млрд $', ''],
      ]),
    );
    expect(within(panel()).getByText('Инверсные контракты не учтены')).toBeInTheDocument();
    expect(tile('OI по монете, Bybit')).toHaveTextContent('1.24 млрд $');
  });

  // Scenario «Контракта USDC нет».
  it('shows one row of the USDT contract and no shares without a USDC perpetual', async () => {
    const answer = spotOf();
    withSpot({ ...answer, interest: [{ ...answer.interest[0], share: null }] });
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() =>
      expect(interestRows()).toEqual([['SOLUSDT · USDT', '4.78 млн SOL', '1.14 млрд $', '']]),
    );
  });

  // Scenario «Спота нет».
  it('says that the coin has no spot on Bybit and shows the open interest of the coin only', async () => {
    withSpot(
      spotOf({
        spotSymbol: null,
        basis: null,
        basisMinute: null,
        spotTurnover: null,
        periods: spotOf().periods.map((period) => ({
          ...period,
          contractNetBuys: null,
          contractChange: null,
          spotNetBuys: null,
          spotChange: null,
          leader: null,
        })),
      }),
    );
    renderApp('/market/SOLUSDT?tab=spot');

    await waitFor(() =>
      expect(within(panel()).getByText('У монеты нет спота на Bybit')).toBeInTheDocument(),
    );
    expect(interestRows()).toHaveLength(3);
    expect(
      within(panel()).queryByRole('table', { name: 'Чистые покупки: фьючерс и спот' }),
    ).toBeNull();
    expect(within(panel()).queryByRole('group', { name: 'Базис, фьючерс − спот' })).toBeNull();
  });

  // Design.md, decision 11: the content of a tab is asked only while it is open.
  it('asks nothing of the spot while another tab is open', async () => {
    const requests = withSpot(spotOf());
    renderApp('/market/SOLUSDT');

    await screen.findByLabelText('Цена');
    await act(() => new Promise((resolve) => setTimeout(resolve, 50)));
    expect(requests.some((request) => new URL(request.url).pathname.endsWith('/spot'))).toBe(false);
  });

  // Spec pair-page-layout «Сбой одного источника»: the tab says it has no data, after showing its figures.
  it('says that it has no data when its request fails after an answer', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = false;
      routes([], {
        'GET /api/market/pairs/SOLUSDT/spot': () =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : json(spotOf()),
      });
      renderApp('/market/SOLUSDT?tab=spot');
      await waitFor(() => expect(tableRows()).toHaveLength(11));

      fail = true;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));

      await waitFor(() => expect(panel()).toHaveTextContent('данных нет'));
      expect(within(panel()).queryByRole('table')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});

// Change redesign-pair-page, task 5.6: spec pair-liquidations «Плитка «Ликвидации 24 ч»», «Неполные минуты».
describe('the tile of the liquidations of 24 hours', () => {
  const tile = () =>
    within(screen.getByLabelText('Шапка пары'))
      .getAllByRole('group')
      .find((group) => group.firstElementChild?.textContent === 'Ликвидации 24 ч')!;

  // Scenario «Лонгов больше».
  it('shows the sum of the day and under it the share of longs', async () => {
    routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(screen.getByLabelText('Ликвидации 24 ч')).toHaveTextContent('10.0 млн $'),
    );
    expect(within(tile()).getByLabelText('Доля лонгов в ликвидациях')).toHaveTextContent(
      'лонги 61 %',
    );
  });

  // Scenario «Ликвидаций не было».
  it('shows 0 without the share of longs for a day without liquidations', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json(liquidationsOf({ windows: { 1440: [0, 0] } })),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(screen.getByLabelText('Ликвидации 24 ч')).toHaveTextContent(/^0$/));
    expect(within(tile()).queryByLabelText('Доля лонгов в ликвидациях')).toBeNull();
  });

  // Scenario «Простой сервиса данных» on the tile.
  it('writes «неполные» under a day with minutes heard not wholly', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json(liquidationsOf({ windows: { 1440: [6_100_000, 3_900_000, true] } })),
    });
    renderApp('/market/SOLUSDT');

    await waitFor(() =>
      expect(within(tile()).getByLabelText('Доля лонгов в ликвидациях')).toHaveTextContent(
        'лонги 61 % · неполные',
      ),
    );
  });

  it('puts a dash in the tile until the liquidations answer', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json({ ...liquidationsOf(), loading: true }),
    });
    renderApp('/market/SOLUSDT');

    await screen.findByLabelText('Цена');
    await waitFor(() => expect(screen.getByLabelText('Ликвидации 24 ч')).toHaveTextContent('—'));
  });
});

// Change redesign-pair-page, task 5.6: spec pair-page-layout «Сбой одного источника», scenario «Сервис данных не отдал
// ликвидации»; spec pair-windows «Ликвидации не пришли».
describe('the liquidations of a pair that failed', () => {
  it('puts a dash in the tile and the rows of the windows, the chart and «Идеи» working, and asks again in 15 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let fail = true;
      const requests = windowRoutes(windowsOfSol(), {
        'GET /api/market/pairs/SOLUSDT/liquidations': () =>
          fail ? json({ title: 'сервис данных не ответил' }, 502) : json(liquidationsOf()),
      });
      const asked = () =>
        requests.filter(
          (request) => new URL(request.url).pathname === '/api/market/pairs/SOLUSDT/liquidations',
        ).length;
      const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
      await screen.findByLabelText('Цена');
      await act(() => vi.advanceTimersByTimeAsync(1_500));

      expect(screen.getByLabelText('Ликвидации 24 ч')).toHaveTextContent('—');
      await waitFor(() => expect(drawn.candles).toHaveLength(500));
      expect(screen.getByRole('tabpanel', { name: 'Идеи' })).toBeInTheDocument();
      act(() => history.push('/market/SOLUSDT?timeframe=1h&tab=windows'));
      await screen.findByRole('table', { name: 'Окна пары' });
      expect(windowRow('Ликвидации лонгов, $')).toEqual(Array<string>(10).fill('—'));
      expect(windowRow('Ликвидации шортов, $')).toEqual(Array<string>(10).fill('—'));
      expect(windowRow('Цена')[9]).toBe('+4.37 %');

      const before = asked();
      fail = false;
      await act(() => vi.advanceTimersByTimeAsync(15_000));
      await act(() => vi.advanceTimersByTimeAsync(1_500));

      expect(asked()).toBeGreaterThan(before);
      await waitFor(() =>
        expect(screen.getByLabelText('Ликвидации 24 ч')).toHaveTextContent('10.0 млн $'),
      );
    } finally {
      vi.useRealTimers();
    }
  });
});

// Change redesign-pair-page, task 5.6: spec pair-liquidations «Панель «Ликвидации»», «Ликвидации по свечам»; spec
// pair-indicators «Панель без данных», scenario «Ликвидации не пришли», and «Ранние страницы».
describe('the panel of the liquidations', () => {
  const values = (key: string) => (drawn.series[key] as { time: number; value: number }[]) ?? [];
  const times = () => values('liquidations').map((point) => point.time);
  // The requests of the first page of the liquidations of the chart: those without an end.
  const firstPages = (requests: readonly Request[]) =>
    requests
      .map((request) => new URL(request.url))
      .filter(
        (url) => url.pathname.endsWith('/chart/liquidations') && !url.searchParams.has('before'),
      ).length;
  // The live candle of 14:00: the bars of the current candle stand on the chart with it, not before it.
  const sendLive = () =>
    act(() =>
      FakeEventSource.last().send('candle', {
        openTime: fourteen,
        open: 236,
        high: 237,
        low: 235,
        close: 236.5,
        volume: 12,
        closed: false,
        updatedAt: fourteen + 60_000,
      }),
    );
  const colors = (key: string) => (drawn.series[key] as { color?: string }[]) ?? [];

  // Scenario «Каскад лонгов»: the shorts up in green, the longs down in red, the sums of the last candle in the caption.
  it('draws the shorts of a candle up and its longs down, with the sums of the last candle in its caption', async () => {
    putIndicators('volume', 'liquidations');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    sendLive();

    await waitFor(() => expect(values('liquidations')).toHaveLength(251));
    expect(values('liquidations').at(-1)).toMatchObject({ time: fourteen / 1000, value: 300_000 });
    expect(values('liquidations#2').at(-1)).toMatchObject({
      time: fourteen / 1000,
      value: -4_200_000,
    });
    expect(colors('liquidations').at(-1)!.color).toBe(liquidationColors.shorts);
    expect(colors('liquidations#2').at(-1)!.color).toBe(liquidationColors.longs);
    expect(drawn.paneLabels[2]).toBe('Ликвидации · лонги 4.2 млн · шорты 300 тыс');
  });

  // Defect 4 of the stand: an amount under a thousand is a number on the scale, not «0.0069 тыс»; the scales of «Объём» and
  // «Покупки − продажи» too.
  it('writes amounts under a thousand on its scale as numbers, as «Объём» and «Покупки − продажи» do', async () => {
    putIndicators('volume', 'delta', 'liquidations');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    const formatter = (key: string) =>
      (drawn.seriesOptions[key]?.priceFormat as { formatter: (value: number) => string }).formatter;
    expect(formatter('liquidations')(6.9)).toBe('7');
    expect(formatter('liquidations#2')(-6.9)).toBe('7');
    expect(formatter('liquidations')(1360)).toBe('1.36 тыс');
    expect(formatter('volume')(6.9)).toBe('6.9');
    expect(formatter('delta')(-6.9)).toBe('-6.9');
  });

  // Spec «Ликвидации по свечам»: a candle without liquidations has no value.
  it('has no bars for the candles without liquidations', async () => {
    putIndicators('volume', 'liquidations');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    const times = new Set(values('liquidations').map((point) => point.time));
    expect(times.has((fourteen - 500 * hour) / 1000)).toBe(false);
    expect(times.has((fourteen - 499 * hour) / 1000)).toBe(true);
  });

  // Spec «Панель «Ликвидации»»: the bars of a candle with minutes heard not wholly are paler.
  it('draws the bars of a candle with minutes heard not wholly paler', async () => {
    putIndicators('volume', 'liquidations');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    expect(colors('liquidations').at(-1)!.color).toBe(liquidationColors.paleShorts);
    expect(colors('liquidations#2').at(-1)!.color).toBe(liquidationColors.paleLongs);
    expect(colors('liquidations').at(-2)!.color).toBe(liquidationColors.shorts);
    expect(liquidationColors.paleShorts).not.toBe(liquidationColors.shorts);
  });

  // Scenario «Текущая свеча».
  it('grows the bar of the current candle without reloading the page not later than in 15 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let longs = 4_200_000;
      putIndicators('volume', 'liquidations');
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/liquidations': liquidationsChartRoute(
          hour,
          () => longs,
        ),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(values('liquidations')).toHaveLength(250));
      sendLive();
      await waitFor(() => expect(values('liquidations#2').at(-1)?.value).toBe(-4_200_000));

      const asked = firstPages(requests);
      longs = 5_000_000;
      // Asked again in 5 seconds: with the answer kept 10 seconds on the server the bar grows in 15 at the latest.
      await act(() => vi.advanceTimersByTimeAsync(5_100));

      expect(firstPages(requests)).toBeGreaterThan(asked);
      await waitFor(() => expect(values('liquidations#2').at(-1)?.value).toBe(-5_000_000));
      expect(drawn.candles).toHaveLength(500);
    } finally {
      vi.useRealTimers();
    }
  });

  // Design.md, decision 6, and scenario «Текущая свеча»: the server keeps the answer 10 seconds (GetPairLiquidationsQueryHandler
  // .Keep), so the first page asked every 5 seconds shows a liquidation in 15 at the latest.
  it('asks the first page again every 5 seconds, so that with the 10 seconds of the server a liquidation shows in 15', () => {
    const serverKeepMs = 10_000;

    expect(currentRefreshMs).toBe(5_000);
    expect(currentRefreshMs + serverKeepMs).toBeLessThanOrEqual(15_000);
  });

  // Review of group 5: the first page read again moved with the time keeps the bars of the candles it no longer has, as the
  // candles of the chart do; another timeframe starts from nothing.
  it('keeps the bars of the candles the first page read again no longer has, and not on another timeframe', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let end = fourteen;
      putIndicators('volume', 'liquidations');
      const route = liquidationsChartRoute(
        hour,
        () => 4_200_000,
        () => end,
      );
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/liquidations': (request) =>
          new URL(request.url).searchParams.get('timeframe') === '4h'
            ? liquidationsChartRoute(
                4 * hour,
                () => null,
                () => end,
              )(request)
            : route(request),
      });
      const { history } = renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(values('liquidations')).toHaveLength(250));
      const oldest = (fourteen - 499 * hour) / 1000;
      expect(times()).toContain(oldest);

      // Two hours later the window of the first page starts two candles later: the candle of `oldest` is out of it.
      end = fourteen + 2 * hour;
      const asked = firstPages(requests);
      await act(() => vi.advanceTimersByTimeAsync(5_100));
      await waitFor(() => expect(firstPages(requests)).toBeGreaterThan(asked));
      await act(() => vi.advanceTimersByTimeAsync(100));

      expect(times()).toContain(oldest);
      expect(values('liquidations')).toHaveLength(250);

      act(() => history.push('/market/SOLUSDT?timeframe=4h'));
      await waitFor(() => expect(times()).toContain((fourteen - 2 * hour) / 1000));
      expect(times()).not.toContain(oldest);
    } finally {
      vi.useRealTimers();
    }
  });

  // Spec «Панель «Ликвидации»»: the caption has the sums of the last candle of the chart, 0 for one without liquidations.
  it('writes in its caption the sums of the last candle of the chart, and 0 when that candle has none', async () => {
    putIndicators('volume', 'liquidations');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/liquidations': liquidationsChartRoute(hour, () => null),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    // Without the live candle the last candle is the closed one of 13:00, which has liquidations.
    expect(drawn.paneLabels[2]).toBe('Ликвидации · лонги 100 тыс · шорты 50 тыс');

    // The live candle of 14:00 has none: the liquidations of 13:00 are not those of the last candle.
    sendLive();

    await waitFor(() => expect(drawn.paneLabels[2]).toBe('Ликвидации · лонги 0 · шорты 0'));
  });

  // Scenario «До начала сбора».
  it('has no bars for the candles before the start of the collection', async () => {
    const since = fourteen - 100 * hour;
    putIndicators('volume', 'liquidations');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/liquidations': liquidationsChartRoute(
        hour,
        () => 4_200_000,
        () => fourteen,
        since,
      ),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values('liquidations')).toHaveLength(50));
    expect(drawn.candles).toHaveLength(500);
    expect(Math.min(...times())).toBeGreaterThanOrEqual(since / 1000);
  });

  // Scenario «Прокрутка» of spec pair-indicators: the panels «OI» and «Ликвидации» go back with the candles.
  it('moves back with the candles together with the panel «OI»', async () => {
    putIndicators('volume', 'interest', 'liquidations');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(drawn.candles).toHaveLength(1000));
    await waitFor(() => expect(drawn.series.interest).toHaveLength(1000));
    await waitFor(() => expect(values('liquidations')).toHaveLength(500));
    expect(Math.min(...times())).toBe((fourteen - 999 * hour) / 1000);
  });

  // Scenario «Ранние страницы» for the panel of the liquidations.
  it('reads the liquidations of an earlier page of candles with the same end', async () => {
    putIndicators('volume', 'liquidations');
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(values('liquidations')).toHaveLength(250));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(values('liquidations')).toHaveLength(500));
    const before = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/chart/liquidations'))
      .map((url) => url.searchParams.get('before'));
    expect(before).toContain(String(fourteen - 500 * hour));
  });

  // Scenario «Ликвидации не пришли» of «Панель без данных».
  it('keeps the panel in its place with the failure and «Повторить», the open interest and the candles drawn', async () => {
    let fail = true;
    putIndicators('volume', 'interest', 'liquidations');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/liquidations': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : liquidationsChartRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «Ликвидации»' });
    const alert = await within(panel).findByRole(
      'alert',
      { name: 'Ликвидации графика' },
      { timeout: 3_000 },
    );
    expect(alert).toHaveTextContent('Стенд не отдал ликвидации: сервис данных не ответил');
    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect(drawn.candles).toHaveLength(500);

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(values('liquidations')).toHaveLength(250));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });

  it('asks nothing of the liquidations of the chart while the panel is off', async () => {
    putIndicators('volume');
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(
      requests.filter((request) => new URL(request.url).pathname.endsWith('/chart/liquidations')),
    ).toHaveLength(0);
  });
});

// Change redesign-pair-page, task 5.6: spec pair-liquidations «Вкладка «Ликвидации»», «Неполные минуты»; mockup 36
// without the map by price.
describe('the tab «Ликвидации»', () => {
  const tab = () => screen.getByRole('tabpanel', { name: 'Ликвидации' });
  const period = (title: string) => within(tab()).getByRole('group', { name: title });
  const minuteRows = () =>
    within(within(tab()).getByRole('table', { name: 'Крупнейшие минуты за 24 ч' }))
      .getAllByRole('row')
      .slice(1)
      .map((row) =>
        within(row)
          .getAllByRole('cell')
          .map((cell) => cell.textContent),
      );

  // Defect 1 of the stand: four tiles in a row from 1200 pixels — no breakpoint of Tailwind that comes after it.
  it('lays its four tiles in a row from 1200 pixels', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(within(tab()).getAllByRole('group')).toHaveLength(4));
    const grid = within(tab()).getAllByRole('group')[0]!.parentElement!;
    expect(grid).toHaveClass('min-[1200px]:grid-cols-4');
    expect(grid.className).not.toMatch(/(^|\s)(sm|md|lg|xl):grid-cols/);
  });

  it('shows the longs, the shorts and their sum of 1, 4, 12 and 24 hours', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(within(tab()).getAllByRole('group')).toHaveLength(4));
    expect(
      within(tab())
        .getAllByRole('group')
        .map((group) => group.getAttribute('aria-label')),
    ).toEqual([
      'Ликвидации за 1 ч',
      'Ликвидации за 4 ч',
      'Ликвидации за 12 ч',
      'Ликвидации за 24 ч',
    ]);
    expect(within(period('Ликвидации за 24 ч')).getByLabelText('Сумма')).toHaveTextContent(
      '10.0 млн $',
    );
    expect(within(period('Ликвидации за 24 ч')).getByLabelText('Лонги')).toHaveTextContent(
      '6.1 млн $',
    );
    expect(within(period('Ликвидации за 24 ч')).getByLabelText('Шорты')).toHaveTextContent(
      '3.9 млн $',
    );
    expect(within(period('Ликвидации за 4 ч')).getByLabelText('Сумма')).toHaveTextContent(
      '550 тыс $',
    );
    // The hour has minutes heard not wholly (scenario «Простой сервиса данных»).
    expect(period('Ликвидации за 1 ч')).toHaveTextContent('неполные');
    expect(period('Ликвидации за 4 ч')).not.toHaveTextContent('неполные');
  });

  // Scenario «Крупнейшая минута».
  it('puts the largest minute of the day first with its longs, its shorts and its number of liquidations', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(minuteRows()).toHaveLength(2));
    expect(minuteRows()[0]).toEqual(['22.11 09:14', '2.4 млн', '0', '37']);
    expect(minuteRows()[1]).toEqual(['22.11 06:14', '0', '540 тыс неполные', '12']);
  });

  // Scenario «Меньше двадцати минут».
  it('has six rows for a day with liquidations in six minutes', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json(
          liquidationsOf({
            largest: Array.from({ length: 6 }, (_, index) => ({
              time: nineFourteen - index * 60_000,
              longs: 60_000 - index * 1_000,
              shorts: 0,
              count: 2,
              incomplete: false,
            })),
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(minuteRows()).toHaveLength(6));
  });

  // Scenario «Ликвидаций не было».
  it('says there were no liquidations in the day in place of the table', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json(liquidationsOf({ windows: { 1440: [0, 0] }, largest: [] })),
    });
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(tab()).toHaveTextContent('За сутки ликвидаций не было'));
    expect(within(tab()).queryByRole('table')).toBeNull();
  });

  it('says that the liquidations are known only from the start of their collection', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=liquidations');

    await waitFor(() => expect(within(tab()).getAllByRole('group')).toHaveLength(4));
    expect(tab()).toHaveTextContent('Ликвидации есть только с начала их сбора');
  });

  // Spec pair-page-layout «Сбой одного источника»: the tab says it has no data.
  it('says it has no data when the liquidations failed', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/liquidations': () =>
        json({ title: 'сервис данных не ответил' }, 502),
    });
    renderApp('/market/SOLUSDT?tab=liquidations');

    await screen.findByLabelText('Цена');
    await waitFor(() => expect(tab()).toHaveTextContent('данных нет'));
  });
});

// Change redesign-pair-page, task 7.4: spec pair-indicators «OI свечами».
describe('the panel «OI свечами»', () => {
  // The page of candles whose last candle opens at `open` and closes at `close`.
  const chartWithLast =
    (open: number, close: number): FakeRoute =>
    (request) => {
      const page = chartPage(request);
      const last = page.candles.at(-1)!;
      return json({
        ...page,
        candles: [
          ...page.candles.slice(0, -1),
          { ...last, open, close, high: Math.max(open, close) + 1, low: Math.min(open, close) - 1 },
        ],
      });
    };
  // The open interest of the page in coins: 1000 on every candle, `last` on the last one; the candle before the last has
  // no point inside, so it has no candle of open interest.
  const interestWithLast =
    (last: { value: number; open: number; high: number; low: number }): FakeRoute =>
    (request) => {
      const before = Number(new URL(request.url).searchParams.get('before') ?? fourteen);
      const candles = candlesBefore(before, hour, 500);
      return json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        loading: false,
        openInterest: candles
          .filter((_, index) => index !== candles.length - 2)
          .map((candle, index, all) => ({
            time: candle.openTime,
            ...(index === all.length - 1
              ? last
              : { value: 1000, open: 1000, high: 1000, low: 1000 }),
          })),
      });
    };
  const oiCandles = () =>
    drawn.series['interest-candles'] as {
      time: number;
      open: number;
      high: number;
      low: number;
      close: number;
    }[];

  // Review of group 7: the open in USDT is the coins of the open times the open of the candle, the close the coins of the
  // close times its close — 1000 coins through a candle from 100 to 110 grow from 100 000 to 110 000 $.
  it('opens a candle of open interest on the open of its candle and closes it on the close', async () => {
    putIndicators('volume', 'interest-candles');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': chartWithLast(100, 110),
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestWithLast({
        value: 1000,
        open: 1000,
        high: 1000,
        low: 1000,
      }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(oiCandles()).toHaveLength(499));
    expect(oiCandles().at(-1)).toEqual({
      time: (fourteen - hour) / 1000,
      open: 100_000,
      high: 110_000,
      low: 100_000,
      close: 110_000,
    });
    expect(oiCandles().map((point) => point.time)).not.toContain((fourteen - 2 * hour) / 1000);
    expect(drawn.candles).toHaveLength(500);
  });

  // Half a percent fewer coins while the price grows 1.7 %: the open interest in USDT grows, the candle is green.
  it('draws a candle of open interest green when fewer coins are worth more', async () => {
    putIndicators('volume', 'interest-candles');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': chartWithLast(100, 101.7),
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestWithLast({
        value: 995,
        open: 1000,
        high: 1000,
        low: 995,
      }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(oiCandles()).toHaveLength(499));
    const last = oiCandles().at(-1)!;
    expect(last.open).toBeCloseTo(100_000, 6);
    expect(last.close).toBeCloseTo(995 * 101.7, 6);
    expect(last.high).toBeCloseTo(1000 * 101.7, 6);
    expect(last.low).toBeCloseTo(100_000, 6);
    expect(last.close).toBeGreaterThan(last.open);
  });

  // Scenario «Ранние страницы» for «OI свечами»: the open, the high and the low of an earlier page come through.
  it('draws the candles of open interest of an earlier page', async () => {
    putIndicators('volume', 'interest-candles');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(oiCandles()).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(oiCandles()).toHaveLength(1000));
    expect(oiCandles()[0]).toEqual({
      time: (fourteen - 1000 * hour) / 1000,
      open: 24_000 * 235,
      high: 24_000 * 236,
      low: 24_000 * 235,
      close: 24_000 * 236,
    });
  });

  // Spec pair-indicators «Панель без данных» for «OI свечами».
  it('keeps the panel in its place with the failure and «Повторить»', async () => {
    let fail = true;
    putIndicators('volume', 'interest-candles');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : interestRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «OI свечами»' });
    const alert = await within(panel).findByRole(
      'alert',
      { name: 'OI свечами графика' },
      { timeout: 3_000 },
    );
    expect(alert).toHaveTextContent('Стенд не отдал OI: сервис данных не ответил');

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(oiCandles()).toHaveLength(500));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });

  // Change redesign-pair-page, task 11.9: the caption of «OI свечами» — the close of the last candle and its change.
  it('writes the close of the last candle of open interest and its change in its caption', async () => {
    putIndicators('volume', 'interest-candles');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': chartWithLast(100, 100),
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestWithLast({
        value: 11_400_000,
        open: 11_350_000,
        high: 11_400_000,
        low: 11_350_000,
      }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(oiCandles()).toHaveLength(499));
    expect(drawn.paneLabels[2]).toBe('OI свечами · 1.14 млрд $ · изменение за свечу +0.4 %');
  });

  // Scenarios «Рост за свечу» and «Падение за свечу» of «Изменение OI»: the close over the open of a candle of OI.
  it('draws the change of the open interest of every candle as a bar, green up and red down', async () => {
    putIndicators('volume', 'interest-change');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': chartWithLast(100, 100),
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestWithLast({
        value: 11_400_000,
        open: 11_000_000,
        high: 11_600_000,
        low: 10_800_000,
      }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const bars = () =>
      (drawn.series['interest-change'] as { time: number; value: number; color: string }[]) ?? [];
    await waitFor(() => expect(bars()).toHaveLength(499));
    const last = bars().at(-1)!;
    expect(last.time).toBe((fourteen - hour) / 1000);
    expect(last.value).toBeCloseTo(3.636, 2);
    expect(last.color).toBe(chartColors.up);
    expect(bars().map((bar) => bar.time)).not.toContain((fourteen - 2 * hour) / 1000);
    expect(drawn.paneLabels[2]).toBe('Изменение OI · +3.6 %');
    expect(panelNames()).toEqual(['Объём', 'Изменение OI']);
  });

  it('draws a fall of the open interest red', async () => {
    putIndicators('volume', 'interest-change');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart': chartWithLast(100, 100),
      'GET /api/market/pairs/SOLUSDT/chart/open-interest': interestWithLast({
        value: 11_200_000,
        open: 11_400_000,
        high: 11_400_000,
        low: 11_200_000,
      }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const bars = () =>
      (drawn.series['interest-change'] as { value: number; color: string }[]) ?? [];
    await waitFor(() => expect(bars()).toHaveLength(499));
    expect(bars().at(-1)!.value).toBeCloseTo(-1.754, 2);
    expect(bars().at(-1)!.color).toBe(chartColors.down);
    expect(drawn.paneLabels[2]).toBe('Изменение OI · -1.8 %');
  });

  // Spec «Изменение OI»: the panel counts in the limit of eight.
  it('counts «Изменение OI» in the limit of eight panels', async () => {
    putIndicators(
      'volume',
      'delta',
      'cvd',
      'interest',
      'interest-candles',
      'funding',
      'longs',
      'liquidations',
    );
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await userEvent.click(await screen.findByRole('button', { name: /^Индикаторы/ }));
    const dialog = screen.getByRole('dialog', { name: 'Индикаторы' });
    await userEvent.click(
      within(within(dialog).getByRole('listitem', { name: 'Изменение OI' })).getByRole('button', {
        name: 'Добавить',
      }),
    );

    expect(dialog).toHaveTextContent('не больше восьми');
  });

  // Spec market-overview «OI и фандинг под графиком»: the line of OI draws the close, as before.
  it('leaves the line «OI» drawn from the closes', async () => {
    putIndicators('volume', 'interest', 'interest-candles');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(drawn.series.interest).toHaveLength(500));
    expect((drawn.series.interest as { value: number }[]).at(-1)!.value).toBe(24_000 * 236);
    expect(panelNames()).toEqual(['Объём', 'OI', 'OI свечами']);
  });
});

// Change redesign-pair-page, task 7.4: spec pair-indicators «Прогнозная ставка фандинга», «Ранние страницы», «Панель без
// данных».
describe('the panel «Прогнозная ставка фандинга»', () => {
  const values = () => (drawn.series['funding-rate'] as { time: number; value: number }[]) ?? [];
  const firstPages = (requests: readonly Request[]) =>
    requests
      .map((request) => new URL(request.url))
      .filter(
        (url) => url.pathname.endsWith('/chart/funding-rate') && !url.searchParams.has('before'),
      ).length;

  // Scenario «Ставка растёт к выплате», with the line of zero.
  it('draws the last rate of every candle as a line with a line at zero', async () => {
    putIndicators('volume', 'funding-rate');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values()).toHaveLength(500));
    expect(values().slice(-2)).toEqual([
      { time: (fourteen - 2 * hour) / 1000, value: 0.00005 },
      { time: (fourteen - hour) / 1000, value: 0.000081 },
    ]);
    expect(drawn.lines.map((line) => line.price)).toEqual([0]);
    expect(drawn.paneLabels[2]).toBe('Прогнозная ставка фандинга · +0.0081 % · точки — выплаты');
  });

  // Change redesign-pair-page, task 11.9: scenario «Точка выплаты» — dots on the line at the candles of the payments.
  it('puts dots on the line at the candles a payment fell in', async () => {
    putIndicators('volume', 'funding-rate');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values()).toHaveLength(500));
    const dots = drawn.series['funding-rate#2'] as { time: number; value: number }[];
    expect(dots).toHaveLength(Math.ceil((500 - 2) / 8));
    expect(dots.at(-1)).toEqual({ time: (fourteen - 2 * hour) / 1000, value: 0.00005 });
    expect(drawn.seriesOptions['funding-rate#2']).toMatchObject({
      lineVisible: false,
      pointMarkersVisible: true,
    });
  });

  // Review of group 7: the scale of rates near 0.0001 has its labels, as that of the payments.
  it('gives its scale a step of a millionth', async () => {
    putIndicators('volume', 'funding-rate');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(values()).toHaveLength(500));
    expect(drawn.seriesOptions['funding-rate']?.priceFormat).toMatchObject({ minMove: 0.000001 });
  });

  it('draws the rate of the current candle with the live candle', async () => {
    putIndicators('volume', 'funding-rate');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(values()).toHaveLength(500));

    act(() =>
      FakeEventSource.last().send('candle', {
        openTime: fourteen,
        open: 236,
        high: 237,
        low: 235,
        close: 236.5,
        volume: 12,
        closed: false,
        updatedAt: fourteen + 60_000,
      }),
    );

    await waitFor(() => expect(values().at(-1)).toEqual({ time: fourteen / 1000, value: 0.0001 }));
  });

  // Review of group 5: the first page read again moved with the time keeps the rates of the candles it no longer has.
  it('keeps the rates of the candles the first page read again no longer has', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let end = fourteen;
      putIndicators('volume', 'funding-rate');
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/chart/funding-rate': fundingRateRoute(hour, () => end),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(values()).toHaveLength(500));
      const oldest = (fourteen - 500 * hour) / 1000;

      end = fourteen + 2 * hour;
      const asked = firstPages(requests);
      await act(() => vi.advanceTimersByTimeAsync(15_100));
      await waitFor(() => expect(firstPages(requests)).toBeGreaterThan(asked));
      await act(() => vi.advanceTimersByTimeAsync(100));

      expect(values().map((point) => point.time)).toContain(oldest);
      expect(values()).toHaveLength(500);
    } finally {
      vi.useRealTimers();
    }
  });

  // Scenario «Ранние страницы».
  it('reads the rate of an earlier page of candles with the same end', async () => {
    putIndicators('volume', 'funding-rate');
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(values()).toHaveLength(500));

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));

    await waitFor(() => expect(values()).toHaveLength(1000));
    const before = requests
      .map((request) => new URL(request.url))
      .filter((url) => url.pathname.endsWith('/chart/funding-rate'))
      .map((url) => url.searchParams.get('before'));
    expect(before).toContain(String(fourteen - 500 * hour));
  });

  it('keeps the panel in its place with the failure and «Повторить»', async () => {
    let fail = true;
    putIndicators('volume', 'funding-rate');
    routes([], {
      'GET /api/market/pairs/SOLUSDT/chart/funding-rate': (request) =>
        fail ? json({ title: 'сервис данных не ответил' }, 502) : fundingRateRoute()(request),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const panel = await screen.findByRole('group', { name: 'Панель «Прогнозная ставка фандинга»' });
    const alert = await within(panel).findByRole(
      'alert',
      { name: 'Ставка фандинга графика' },
      { timeout: 3_000 },
    );
    expect(alert).toHaveTextContent('Стенд не отдал ставку фандинга: сервис данных не ответил');
    expect(drawn.candles).toHaveLength(500);

    fail = false;
    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));

    await waitFor(() => expect(values()).toHaveLength(500));
    expect(within(panel).queryByRole('alert')).toBeNull();
  });
});

// Change redesign-pair-page, task 7.4: spec pair-funding-costs; mockup 38.
describe('the tab «Фандинг»', () => {
  const tab = () => screen.getByRole('tabpanel', { name: 'Фандинг' });
  const tile = (title: string) => within(tab()).getByRole('group', { name: title });
  const costRow = (term: string) => {
    const row = within(within(tab()).getByRole('table', { name: 'Цена удержания позиции' }))
      .getAllByRole('row')
      .find((item) => within(item).queryByRole('rowheader')?.textContent?.startsWith(term))!;
    return within(row).getAllByRole('cell');
  };
  const costTexts = (term: string) => costRow(term).map((cell) => cell.textContent);
  const paymentRows = () =>
    within(within(tab()).getByRole('table', { name: 'Выплаты' }))
      .getAllByRole('row')
      .slice(1);

  // Scenario «Три выплаты за сутки», and the other periods.
  // Defects 1 and 7 of the stand: five tiles in a row from 1200 pixels; the table of the cost as high as its rows, not
  // stretched to the payments beside it.
  it('lays its five tiles in a row and the table of the cost at the height of its rows', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Текущая ставка')).getByLabelText('Ставка')).toBeInTheDocument(),
    );
    const grid = tile('Текущая ставка').parentElement!;
    expect(grid).toHaveClass('min-[1200px]:grid-cols-5');
    expect(grid.className).not.toMatch(/(^|\s)(sm|md|lg|xl):grid-cols/);
    const cost = within(tab())
      .getByRole('table', { name: 'Цена удержания позиции' })
      .closest('section')!;
    expect(cost.parentElement).toHaveClass('items-start');
  });

  it('shows the sums of 24 hours, 7, 30 and 365 days with the number of payments', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Накоплено за 24 ч')).getByLabelText('Сумма')).toHaveTextContent(
        '+0.0412 %',
      ),
    );
    expect(tile('Накоплено за 24 ч')).toHaveTextContent('3 выплаты');
    expect(within(tile('За 7 дней')).getByLabelText('Сумма')).toHaveTextContent('+0.2100 %');
    expect(tile('За 7 дней')).toHaveTextContent('21 выплата');
    expect(within(tile('За 30 дней')).getByLabelText('Сумма')).toHaveTextContent('+0.9000 %');
  });

  // Scenario «Пара моложе года».
  it('writes over how many days the sum of a year is counted for a pair younger than a year', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(tile('За год')).toHaveTextContent('за 80 д'));
    expect(tile('За 30 дней')).not.toHaveTextContent('за 30 д');
  });

  // Scenario «Выплат не было».
  it('shows 0 and «0 выплат» for a day without payments', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          fundingOf({
            periods: [
              { days: 1, sum: 0, count: 0, coveredDays: 1 },
              { days: 7, sum: 0.0021, count: 21, coveredDays: 7 },
              { days: 30, sum: 0.009, count: 90, coveredDays: 30 },
              { days: 365, sum: 0.05, count: 240, coveredDays: 80 },
            ],
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Накоплено за 24 ч')).getByLabelText('Сумма')).toHaveTextContent(/^0$/),
    );
    expect(tile('Накоплено за 24 ч')).toHaveTextContent('0 выплат');
  });

  // Scenario «Шаг восемь часов».
  it('shows the rate of the next payment, its step and the time to it', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Текущая ставка')).getByLabelText('Ставка')).toHaveTextContent(
        '+0.0100 %',
      ),
    );
    expect(tile('Текущая ставка')).toHaveTextContent('раз в 8 ч');
    expect(within(tile('Текущая ставка')).getByLabelText('До выплаты')).toHaveTextContent(
      /^02:27:5\d$/,
    );
  });

  // Scenario «Одна выплата и время в снимке»: the step is a dash, the time to the payment that of the snapshot.
  it('puts a dash for the step and the time of the snapshot to the payment with one payment known', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () => json(fundingOf({ stepHours: null })),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Текущая ставка')).getByLabelText('Шаг')).toHaveTextContent('—'),
    );
    expect(within(tile('Текущая ставка')).getByLabelText('До выплаты')).toHaveTextContent(
      /^02:27:5\d$/,
    );
  });

  // Scenario «Ни снимка, ни шага».
  it('puts dashes for the step and the time to the payment with one payment known', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(fundingOf({ stepHours: null, nextPayment: null })),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('Текущая ставка')).getByLabelText('Шаг')).toHaveTextContent('—'),
    );
    expect(within(tile('Текущая ставка')).getByLabelText('До выплаты')).toHaveTextContent('—');
  });

  // Change redesign-pair-page, task 11.5: the periods of mockup 38 (spec «Годовая ставка», «Текущая ставка и шаг выплат»).
  const mockup = (overrides: Record<string, unknown> = {}) =>
    fundingOf({
      rate: 0.000184,
      periods: [
        { days: 1, sum: -0.0005, count: 3, coveredDays: 1 },
        { days: 7, sum: 0.00214, count: 21, coveredDays: 7 },
        { days: 30, sum: 0.00552, count: 90, coveredDays: 30 },
        { days: 365, sum: -0.0128, count: 1095, coveredDays: 365 },
      ],
      ...overrides,
    });

  // Scenarios «Шаг восемь часов», «Тридцать дней», «Семь дней», «Шорты платили за год».
  it('writes the rates of a year of the current rate, 7 and 30 days, and who paid over the year', async () => {
    routes([], { 'GET /api/market/pairs/SOLUSDT/funding': () => json(mockup()) });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(tile('Текущая ставка')).toHaveTextContent('раз в 8 ч · 20.1 % годовых'),
    );
    expect(tile('За 7 дней')).toHaveTextContent('21 выплата · 11.2 % годовых');
    expect(tile('За 30 дней')).toHaveTextContent('90 выплат · 6.7 % годовых');
    expect(within(tile('За год')).getByLabelText('Кто платил')).toHaveTextContent(
      'шорты платили лонгам',
    );
    expect(tile('Накоплено за 24 ч')).not.toHaveTextContent('годовых');
    expect(tile('За год')).not.toHaveTextContent('годовых');
    expect(within(tab()).queryByLabelText('Годовая ставка')).toBeNull();
  });

  it('writes «лонги платили шортам» for a positive year and a negative rate of a year with a minus', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          mockup({
            periods: [
              { days: 1, sum: 0.0004, count: 3, coveredDays: 1 },
              { days: 7, sum: -0.00214, count: 21, coveredDays: 7 },
              { days: 30, sum: 0.00552, count: 90, coveredDays: 30 },
              { days: 365, sum: 0.05, count: 1095, coveredDays: 365 },
            ],
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() =>
      expect(within(tile('За год')).getByLabelText('Кто платил')).toHaveTextContent(
        'лонги платили шортам',
      ),
    );
    expect(tile('За 7 дней')).toHaveTextContent('-11.2 % годовых');
  });

  // Scenario «Короткая история»: no rate of a year in a tile whose period the history does not cover.
  it('has no rate of a year in a tile of a period longer than the history, nor in the current one without a step', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          mockup({
            stepHours: null,
            periods: [
              { days: 1, sum: 0.0004, count: 3, coveredDays: 1 },
              { days: 7, sum: 0.00214, count: 21, coveredDays: 7 },
              { days: 30, sum: 0.0036, count: 36, coveredDays: 12 },
              { days: 365, sum: 0.0036, count: 36, coveredDays: 12 },
            ],
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(tile('За 7 дней')).toHaveTextContent('11.2 % годовых'));
    expect(tile('За 30 дней')).toHaveTextContent('36 выплат · за 12 д');
    expect(tile('За 30 дней')).not.toHaveTextContent('годовых');
    expect(tile('Текущая ставка')).not.toHaveTextContent('годовых');
  });

  // Scenarios «Сумма по умолчанию», «Лонг платит», «Отрицательный фандинг», «Другая сумма», «Год короче года».
  it('shows what a long and a short of the chosen sum pay or get over 24 hours, 7 and 30 days and a year', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          mockup({
            periods: [
              { days: 1, sum: -0.0005, count: 3, coveredDays: 1 },
              { days: 7, sum: 0.00214, count: 21, coveredDays: 7 },
              { days: 30, sum: 0.00552, count: 90, coveredDays: 30 },
              { days: 365, sum: 0, count: 240, coveredDays: 80 },
            ],
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(costRow('7 дней')).toHaveLength(3));
    const sizes = within(tab()).getByRole('group', { name: 'Сумма позиции' });
    expect(within(sizes).getByRole('button', { name: '10 000 $' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    expect(tab()).toHaveTextContent('Лонг на 10 000 $');
    expect(costTexts('24 часа')).toEqual(['получает 5.00 $', 'платит 5.00 $', '-0.0500 %']);
    expect(costTexts('7 дней')).toEqual(['платит 21.40 $', 'получает 21.40 $', '+0.2140 %']);
    expect(costRow('7 дней')[0]).toHaveClass('text-err');
    expect(costRow('7 дней')[1]).toHaveClass('text-ok');
    expect(costTexts('30 дней')).toEqual(['платит 55.20 $', 'получает 55.20 $', '+0.5520 %']);
    expect(costTexts('Год')).toEqual(['0.00 $', '0.00 $', '0']);
    expect(
      within(within(tab()).getByRole('table', { name: 'Цена удержания позиции' }))
        .getAllByRole('rowheader')
        .map((header) => header.textContent),
    ).toEqual(['24 часа', '7 дней', '30 дней', 'Год · за 80 д']);

    await userEvent.click(within(sizes).getByRole('button', { name: '1 000 $' }));

    expect(costTexts('7 дней')).toEqual(['платит 2.14 $', 'получает 2.14 $', '+0.2140 %']);
    expect(tab()).toHaveTextContent('Лонг на 1 000 $');
    await userEvent.click(within(sizes).getByRole('button', { name: '100 000 $' }));
    expect(costTexts('24 часа')).toEqual(['получает 50.00 $', 'платит 50.00 $', '-0.0500 %']);
  });

  // Scenarios «Первая страница» and «Высокая ставка» of «Таблица выплат».
  it('shows the payments 50 a page, the newest first, a high rate lit and a negative one red', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(paymentRows()).toHaveLength(50));
    expect(
      within(paymentRows()[0]!)
        .getAllByRole('cell')
        .map((cell) => cell.textContent),
    ).toEqual(['22.11 09:00', '+0.0100 %', '20.1 %', '+0.2140 %', '237.10']);
    expect(
      within(within(tab()).getByRole('table', { name: 'Выплаты' }))
        .getAllByRole('columnheader')
        .map((header) => header.textContent),
    ).toEqual([expect.stringMatching(/^Время, /), 'Ставка', 'Годовых', 'Накоплено за 7 д', 'Цена']);
    expect(within(paymentRows()[1]!).getAllByRole('cell')[1]).toHaveTextContent('+0.0450 %');
    expect(within(paymentRows()[2]!).getAllByRole('cell')[2]).toHaveTextContent('-4.4 %');
    expect(within(paymentRows()[2]!).getAllByRole('cell')[2]).toHaveClass('text-err');
    expect(within(paymentRows()[1]!).getAllByRole('cell')[2]).toHaveClass('font-semibold');
    // Scenario «Свечи нет».
    expect(within(paymentRows()[3]!).getAllByRole('cell')[4]).toHaveTextContent('—');
    expect(within(paymentRows()[1]!).getAllByRole('cell')[1]).toHaveClass('font-semibold');
    expect(within(paymentRows()[2]!).getAllByRole('cell')[1]).toHaveClass('text-err');
    expect(within(paymentRows()[0]!).getAllByRole('cell')[1]).not.toHaveClass('font-semibold');

    await userEvent.click(within(tab()).getByRole('button', { name: 'Дальше' }));

    await waitFor(() =>
      expect(within(paymentRows()[0]!).getAllByRole('cell')[0]).toHaveTextContent('05.11 17:00'),
    );
    expect(
      requests
        .map((request) => new URL(request.url))
        .filter((url) => url.pathname.endsWith('/funding/payments'))
        .map((url) => url.searchParams.get('page')),
    ).toContain('2');
  });

  // Design.md, decision 11: the content of a tab is asked only while it is open.
  it('asks the funding of the tab only while it is open', async () => {
    const requests = routes();
    renderApp('/market/SOLUSDT');

    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    expect(
      requests.filter((request) => new URL(request.url).pathname.includes('/funding')),
    ).toHaveLength(0);
  });

  // Spec pair-page-layout «Сбой одного источника».
  it('says it has no data when the funding failed', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json({ title: 'сервис данных не ответил' }, 502),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await screen.findByLabelText('Цена');
    await waitFor(() => expect(tab()).toHaveTextContent('данных нет'));
  });

  // Review of group 7: payments the service still loads are told so and asked again in 5 seconds.
  it('says the payments load and asks them again in 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let loading = true;
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/funding/payments': (request) =>
          loading
            ? json({
                symbol: 'SOLUSDT',
                loading: true,
                page: 1,
                pageSize: 50,
                items: [],
                hasMore: false,
              })
            : paymentsRoute()(request),
      });
      const asked = () =>
        requests.filter((request) => new URL(request.url).pathname.endsWith('/funding/payments'))
          .length;
      renderApp('/market/SOLUSDT?tab=funding');
      await waitFor(() => expect(tab()).toHaveTextContent('Сервис данных догружает выплаты'));
      expect(within(tab()).queryByRole('button', { name: 'Дальше' })).toBeNull();

      const before = asked();
      loading = false;
      await act(() => vi.advanceTimersByTimeAsync(5_100));

      expect(asked()).toBeGreaterThan(before);
      await waitFor(() => expect(paymentRows()).toHaveLength(50));
    } finally {
      vi.useRealTimers();
    }
  });

  it('writes a rate of a year that rounds to zero as 0.0 %', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          mockup({
            periods: [
              { days: 1, sum: 0.0004, count: 3, coveredDays: 1 },
              { days: 7, sum: -0.0000001, count: 21, coveredDays: 7 },
              { days: 30, sum: 0.00552, count: 90, coveredDays: 30 },
              { days: 365, sum: 0.05, count: 1095, coveredDays: 365 },
            ],
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(tile('За 7 дней')).toHaveTextContent('21 выплата · 0.0 % годовых'));
  });

  // Review of group 7: a pair without a single payment covers no day: «0 выплат» without «за 0 д».
  it('writes «0 выплат» without «за 0 д» for a pair without payments', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          fundingOf({
            periods: [1, 7, 30, 365].map((days) => ({ days, sum: 0, count: 0, coveredDays: 0 })),
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(tile('За год')).toHaveTextContent('0 выплат'));
    expect(tile('За год')).not.toHaveTextContent('за 0 д');
  });

  // Review of the stand: a pair younger than a day covers no whole day, yet its sums are not those of a year.
  it('writes «меньше суток» under the sums of a pair younger than a day', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          fundingOf({
            periods: [1, 7, 30, 365].map((days) => ({
              days,
              sum: 0.0002,
              count: 2,
              coveredDays: 0,
            })),
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(tile('За год')).toHaveTextContent('2 выплаты · меньше суток'));
    expect(tile('Накоплено за 24 ч')).toHaveTextContent('меньше суток');
  });

  // Review of the stand: the funding the service still loads is asked again in 5 seconds, as the table of payments is.
  it('asks the funding that loads again in 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      let loading = true;
      const requests = routes([], {
        'GET /api/market/pairs/SOLUSDT/funding': () =>
          json(loading ? { ...fundingOf(), loading: true, periods: [] } : fundingOf()),
      });
      const asked = () =>
        requests.filter(
          (request) => new URL(request.url).pathname === '/api/market/pairs/SOLUSDT/funding',
        ).length;
      renderApp('/market/SOLUSDT?tab=funding');
      await waitFor(() => expect(tab()).toHaveTextContent('Сервис данных догружает выплаты'));

      const before = asked();
      loading = false;
      await act(() => vi.advanceTimersByTimeAsync(5_100));

      expect(asked()).toBeGreaterThan(before);
      await waitFor(() => expect(tile('Накоплено за 24 ч')).toHaveTextContent('+0.0412 %'));
    } finally {
      vi.useRealTimers();
    }
  });

  // Scenarios «График за 30 дней» and «Высокая выплата ярче».
  it('switches the payments to a chart of 30 days: bars by sign, the high ones brighter, and the line of 7 days', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(paymentRows()).toHaveLength(50));
    const view = within(tab()).getByRole('group', { name: 'Вид выплат' });
    expect(within(view).getByRole('button', { name: 'Таблица' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    expect(within(tab()).queryByRole('img', { name: 'График выплат' })).toBeNull();

    await userEvent.click(within(view).getByRole('button', { name: 'График' }));

    const chart = within(tab()).getByRole('img', { name: 'График выплат' });
    expect(within(tab()).queryByRole('table', { name: 'Выплаты' })).toBeNull();
    const bars = chart.querySelectorAll('[data-payment]');
    expect(bars).toHaveLength(90);
    expect(bars[0]).toHaveClass('fill-ok');
    expect(bars[0]).not.toHaveAttribute('data-bright');
    expect(bars[10]).toHaveClass('fill-err');
    expect(bars[10]).toHaveAttribute('data-bright');
    expect(bars[20]).not.toHaveAttribute('data-bright');
    const line = chart.querySelector('[data-line="accumulated"]')!;
    expect(line.getAttribute('points')!.trim().split(/\s+/)).toHaveLength(90);
    expect(tab()).toHaveTextContent('накоплено за 7 д');

    await userEvent.click(within(view).getByRole('button', { name: 'Таблица' }));
    expect(within(tab()).getByRole('table', { name: 'Выплаты' })).toBeInTheDocument();
  });

  // Review of group 11, scenario «Шкала накопленного»: the line of the sum of 7 days has its own scale on the right — its
  // maximum, zero and minimum in its color — and its zero dashed.
  it('writes the scale of the line of 7 days on the right and dashes its zero', async () => {
    routes([], {
      'GET /api/market/pairs/SOLUSDT/funding': () =>
        json(
          fundingOf({
            recent: [-0.000237, 0.0001, 0.000848].map((accumulated7d, index) => ({
              time: fourteen - (3 - index) * 8 * hour,
              rate: 0.0001,
              accumulated7d,
            })),
          }),
        ),
    });
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(paymentRows()).toHaveLength(50));
    await userEvent.click(
      within(within(tab()).getByRole('group', { name: 'Вид выплат' })).getByRole('button', {
        name: 'График',
      }),
    );

    const scale = within(tab()).getByLabelText('Шкала накопленного');
    expect([...scale.querySelectorAll('text')].map((label) => label.textContent)).toEqual([
      '+0.0848 %',
      '0',
      '-0.0237 %',
    ]);
    expect(scale.querySelector('text')).toHaveClass('fill-warn');
    const zero = within(tab())
      .getByRole('img', { name: 'График выплат' })
      .querySelector('[data-line="accumulated-zero"]')!;
    expect(zero).toHaveAttribute('stroke-dasharray');
  });

  // Review of group 11: no page of the table is asked while the chart is chosen.
  it('asks no page of the table while the chart is chosen', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const requests = routes();
      const asked = () =>
        requests.filter((request) => new URL(request.url).pathname.endsWith('/funding/payments'))
          .length;
      renderApp('/market/SOLUSDT?tab=funding');
      await waitFor(() => expect(paymentRows()).toHaveLength(50));

      await userEvent.click(
        within(within(tab()).getByRole('group', { name: 'Вид выплат' })).getByRole('button', {
          name: 'График',
        }),
      );
      const before = asked();
      await act(() => vi.advanceTimersByTimeAsync(31_000));

      expect(asked()).toBe(before);
    } finally {
      vi.useRealTimers();
    }
  });

  it('says that the past payments do not tell the future ones', async () => {
    routes();
    renderApp('/market/SOLUSDT?tab=funding');

    await waitFor(() => expect(paymentRows()).toHaveLength(50));
    expect(tab()).toHaveTextContent('По прошлым выплатам Bybit; будущие ставки будут другими');
  });
});
