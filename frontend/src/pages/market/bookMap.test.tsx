import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { UTCTimestamp } from 'lightweight-charts';

import type { ChartCandle, MapColumn } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';
import { drawn, resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { putIndicators } from '@/test/indicators';
import { pair } from '@/test/market';
import { bookNow, endedWall, orderBookOf, wallsPageOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

import { type MapCell, mapCells, mapNote, paintCells, rowPrice } from './pair/bookMapCells';
import { wallColor } from './pair/wallSegments';

const hour = 3_600_000;

function candlesBefore(before: number, count: number, step = hour): ChartCandle[] {
  return Array.from({ length: count }, (_, index) => ({
    openTime: before - (count - index) * step,
    open: 237,
    high: 239,
    low: 236,
    close: 238,
    volume: 10,
    buyVolume: 6,
  }));
}

/** The row of a price: the floor of its logarithm on the base 1.001. */
const rowOf = (price: number) => Math.floor(Math.log(price) / Math.log(1.001));

/** A column of the map at `time`: 0.6 million in each of five rows of bids under 238 and asks over it. */
function column(time: number, overrides: Partial<MapColumn> = {}): MapColumn {
  return {
    time,
    bidFrom: rowOf(238) - 5,
    bids: [600_000, 600_000, 600_000, 600_000, 600_000],
    askFrom: rowOf(238) + 1,
    asks: [600_000, 600_000, 600_000, 600_000, 600_000],
    ...overrides,
  };
}

function routes(map: FakeRoute) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': (request) => {
      const query = new URL(request.url).searchParams;
      return json({
        symbol: 'SOLUSDT',
        timeframe: query.get('timeframe'),
        loading: false,
        candles: candlesBefore(Number(query.get('before') ?? bookNow), 500),
        funding: [],
        historyEnd: false,
      });
    },
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/order-book': () => json(orderBookOf()),
    'GET /api/market/pairs/SOLUSDT/order-book/walls': () => json(wallsPageOf([])),
    'GET /api/market/pairs/SOLUSDT/chart/book-map': map,
  });
}

/** The columns the primitive of the map was given last. */
const givenColumns = () =>
  (
    Object.values(drawn.primitives).find(
      (primitive) => (primitive as { columns?: unknown }).columns !== undefined,
    ) as { columns: readonly MapColumn[] } | undefined
  )?.columns ?? [];

const x = (time: UTCTimestamp) => ((Number(time) * 1000 - bookNow) / hour) * 2 + 800;
const y = (price: number) => (300 - price) * 10;

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Change add-pair-order-book, task 7.3: spec pair-indicators «Карта стакана на графике».
describe('the cells of the map of the book', () => {
  // Scenario «Стена на карте».
  it('draws a cell of 2.4 million brightest when the 95th percentile of the screen is 0.6 million', () => {
    const ten = bookNow - 4 * hour;
    const columns = [
      column(ten - hour),
      column(ten, { asks: [600_000, 2_400_000, 600_000, 600_000, 600_000] }),
      column(ten + hour),
    ];

    const cells = mapCells(columns, 0.001, { x, y, width: 900 }, 1);

    const wall = cells.find((cell) => cell.value === 2_400_000)!;
    expect(wall.alpha).toBe(1);
    expect(Math.max(...cells.map((cell) => cell.alpha))).toBe(1);
    expect(cells.filter((cell) => cell.value === 600_000).every((cell) => cell.alpha === 1)).toBe(
      true,
    );
    expect(wall.y1).toBeCloseTo(y(rowPrice(rowOf(238) + 2, 0.001)), 6);
    expect(wall.y2).toBeCloseTo(y(rowPrice(rowOf(238) + 3, 0.001)), 6);
  });

  it('draws a cell by its share of the 95th percentile, no brighter than the brightest', () => {
    const cells = mapCells(
      [column(bookNow - hour, { bids: [100_000, 600_000, 600_000, 600_000, 600_000] })],
      0.001,
      { x, y, width: 900 },
      1,
    );

    expect(cells.find((cell) => cell.value === 100_000)?.alpha).toBeCloseTo(1 / 6, 6);
  });

  // Scenario «Сбор начался недавно».
  it('has cells over the candles with columns only', () => {
    const columns = [column(bookNow - 2 * hour), column(bookNow - hour)];

    const cells = mapCells(columns, 0.001, { x, y, width: 900 });

    expect(new Set(cells.map((cell) => cell.x))).toEqual(
      new Set(columns.map((item) => x((Number(item.time) / 1000) as UTCTimestamp) - 1)),
    );
  });

  // Scenario «Плотная пара».
  it('draws the map of a book seen to 0.21 % as a narrow band at the price', () => {
    const bid = rowOf(100_000);
    const cells = mapCells(
      [column(bookNow - hour, { bidFrom: bid - 1, bids: [5], askFrom: bid + 1, asks: [5, 5] })],
      0.001,
      { x, y: (price) => 100_000 - price, width: 900 },
      1,
    );

    const prices = cells.flatMap((cell) => [100_000 - cell.y1, 100_000 - cell.y2]);
    expect(Math.min(...prices) / 100_000).toBeGreaterThan(1 - 0.0021);
    expect(Math.max(...prices) / 100_000).toBeLessThan(1 + 0.0041);
  });

  // Task 7.5: a frame of 300 candles of 200 rows was longer than 16 ms, so a cell holds two rows, their values summed.
  it('joins the rows by two from an even row, their values summed', () => {
    const from = rowOf(238) - 5;
    const even = from % 2 === 0 ? from : from - 1;
    const cells = mapCells(
      [
        column(bookNow - hour, {
          bidFrom: even,
          bids: [100, 200, 300],
          askFrom: even + 10,
          asks: [],
        }),
      ],
      0.001,
      { x, y, width: 900 },
    );

    expect(cells.map((cell) => cell.value)).toEqual([300, 300]);
    expect(cells[0]?.y1).toBeCloseTo(y(rowPrice(even, 0.001)), 6);
    expect(cells[0]?.y2).toBeCloseTo(y(rowPrice(even + 2, 0.001)), 6);
  });

  it('leaves out the columns past the screen', () => {
    expect(mapCells([column(bookNow + 100 * hour)], 0.001, { x, y, width: 900 })).toEqual([]);
  });

  // Scenario «Глубже срока»: the words at the left edge of the map.
  it('writes how long the map of a timeframe is kept', () => {
    expect(mapNote('5m', 10)).toBe('карта на 5m хранится 10 дней');
    expect(mapNote('1h', 90)).toBe('карта на 1h хранится 90 дней');
    expect(mapNote('1d', 730)).toBe('карта на 1d хранится 730 дней');
  });
});

describe('the map of the book on the chart of a pair', () => {
  it('gives the columns of the chart to the map and writes how long they are kept when the chart reaches past them', async () => {
    putIndicators('book-map');
    routes(() =>
      json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        step: 0.001,
        keptDays: 90,
        columns: [column(bookNow - 2 * hour), column(bookNow - hour)],
      }),
    );
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(givenColumns()).toHaveLength(2));
    const primitive = Object.values(drawn.primitives).find(
      (item) => (item as { columns?: unknown }).columns !== undefined,
    ) as { note: string | null };
    expect(primitive.note).toBeNull();
  });

  // Scenario «Глубже срока» on the chart.
  it('writes «карта на 5m хранится 10 дней» once the candles reach past what is kept', async () => {
    putIndicators('book-map');
    routes((request) =>
      json({
        symbol: 'SOLUSDT',
        timeframe: '5m',
        step: 0.001,
        keptDays: 10,
        columns: new URL(request.url).searchParams.has('before')
          ? []
          : [column(bookNow - 5 * 60_000)],
      }),
    );
    // The fake answers 500 candles an hour apart: 20.8 days, past the 10 days the map of 5m is kept.
    renderApp('/market/SOLUSDT?timeframe=5m');

    await waitFor(() => expect(givenColumns()).toHaveLength(1));
    const primitive = Object.values(drawn.primitives).find(
      (item) => (item as { columns?: unknown }).columns !== undefined,
    ) as { note: string | null; keptDays: number };
    expect(primitive.keptDays).toBe(10);
    expect(primitive.note).toBe('карта на 5m хранится 10 дней');
  });

  // Scenario «Применить шаблон» (MODIFIED): the map of the book behind the candles.
  it('puts the map behind the candles with the panels of «Поток заявок»', async () => {
    putIndicators('volume', 'atr');
    routes(() =>
      json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        step: 0.001,
        keptDays: 90,
        columns: [column(bookNow - hour)],
      }),
    );
    renderApp('/market/SOLUSDT?timeframe=1h');
    const controls = await screen.findByRole('toolbar', { name: 'Управление графиком' });

    await userEvent.click(within(controls).getByRole('button', { name: 'Шаблон' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Поток заявок' }));

    await waitFor(() => expect(givenColumns()).toHaveLength(1));
    expect(drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0])).toEqual([
      'Объём',
      'Покупки − продажи',
      'CVD',
      'OI',
    ]);
  });

  it('puts the map on from the row «На графике» and from the tab «Стакан»', async () => {
    putIndicators('walls');
    routes(() =>
      json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        step: 0.001,
        keptDays: 90,
        columns: [column(bookNow - hour)],
      }),
    );
    renderApp('/market/SOLUSDT?timeframe=1h&tab=book');
    const row = await screen.findByRole('group', { name: 'На графике' });

    await userEvent.click(within(row).getByRole('button', { name: 'Карта стакана' }));

    await waitFor(() => expect(givenColumns()).toHaveLength(1));
    const tab = await screen.findByRole('group', { name: 'Стакан на графике' });
    expect(within(tab).getByRole('button', { name: 'Карта стакана' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    await userEvent.click(within(tab).getByRole('button', { name: 'Карта стакана' }));
    await waitFor(() =>
      expect(within(row).getByRole('button', { name: 'Карта стакана' })).toHaveAttribute(
        'aria-pressed',
        'false',
      ),
    );
  });
});

// Second review of the main session.
describe('the review of the map of the book', () => {
  // Finding F: a column is as wide as a candle, not to the next column — a candle without a column has no map.
  it('draws a column before a gap one candle wide', () => {
    const ten = bookNow - 6 * hour;
    const cells = mapCells([column(ten), column(ten + 4 * hour)], 0.001, {
      x,
      y,
      width: 900,
      barWidth: 2,
    });

    expect(new Set(cells.map((cell) => cell.width))).toEqual(new Set([2]));
    expect(new Set(cells.map((cell) => cell.x))).toEqual(
      new Set([
        x((ten / 1000) as UTCTimestamp) - 1,
        x(((ten + 4 * hour) / 1000) as UTCTimestamp) - 1,
      ]),
    );
  });

  // Finding G: the 95th percentile of the cells on the screen, not of those over or under it.
  it('counts the 95th percentile of the cells in the prices on the screen only', () => {
    const near = column(bookNow - hour);
    const far = column(bookNow - hour, {
      bidFrom: rowOf(200),
      bids: Array.from({ length: 50 }, () => 10_000_000),
      askFrom: rowOf(280),
      asks: [],
    });
    const columns = [
      { ...near, bids: [...near.bids], bidFrom: near.bidFrom },
      { ...far, time: bookNow - 2 * hour },
    ];

    const cells = mapCells(columns, 0.001, { x, y, width: 900, height: y(225) }, 1);

    expect(cells.every((cell) => cell.value === 600_000)).toBe(true);
    expect(cells.every((cell) => cell.alpha === 1)).toBe(true);
  });

  // Tightening: «Стена на карте» on the rows joined by two, as the chart draws them.
  it('draws the wall brightest with the rows joined by two', () => {
    const ten = bookNow - 4 * hour;
    const cells = mapCells(
      [
        column(ten - hour),
        column(ten, { asks: [600_000, 2_400_000, 600_000, 600_000, 600_000] }),
        column(ten + hour),
      ],
      0.001,
      { x, y, width: 900 },
    );

    const brightest = Math.max(...cells.map((cell) => cell.value));
    expect(cells.find((cell) => cell.value === brightest)?.alpha).toBe(1);
    expect(brightest).toBeGreaterThanOrEqual(2_400_000);
  });
});

// Stand of group 8, owner's word «да» 2026-12-13: the cancelled walls are yellow (requirement «Вид отрезка стены»), so
// the map is not — a yellow wall over yellow cells was lost.
describe('the colour of the map', () => {
  /** The styles the map paints with, from the dimmest step to the brightest. */
  const stylesOf = (cells: readonly MapCell[]) => {
    const styles: string[] = [];
    const context = {
      set fillStyle(style: string) {
        styles.push(style);
      },
      fillRect: () => undefined,
    } as unknown as CanvasRenderingContext2D;
    paintCells(context, cells);
    return styles.map((style) => style.match(/[\d.]+/g)!.map(Number));
  };
  const rgbOf = (hex: string) => [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16));
  const cell = (alpha: number): MapCell => ({ x: 0, width: 4, y1: 0, y2: 4, value: alpha, alpha });
  /** The contrast of a colour laid with `alpha` over the background of the chart, as WCAG counts it. */
  const contrast = ([red, green, blue, alpha]: number[]) => {
    const light = (channel: number) => {
      const value = channel / 255;
      return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
    };
    const luminance = (rgb: number[]) =>
      0.2126 * light(rgb[0]!) + 0.7152 * light(rgb[1]!) + 0.0722 * light(rgb[2]!);
    const background = rgbOf(chartColors.background);
    const laid = [red!, green!, blue!].map(
      (channel, index) => alpha! * channel + (1 - alpha!) * background[index]!,
    );
    return (luminance(laid) + 0.05) / (luminance(background) + 0.05);
  };

  it('is not the colour of a cancelled wall, nor of the sides', () => {
    const [style] = stylesOf([cell(1)]);
    const cancelled = wallColor(endedWall('ask', 240, 900_000, 60, 30, 'cancelled'));

    expect(style!.slice(0, 3)).not.toEqual(rgbOf(cancelled));
    expect(style!.slice(0, 3)).not.toEqual(rgbOf(chartColors.up));
    expect(style!.slice(0, 3)).not.toEqual(rgbOf(chartColors.down));
  });

  it('keeps its 16 steps, the brightest standing out of the background no less than the yellow did', () => {
    const styles = stylesOf(Array.from({ length: 16 }, (_, index) => cell((index + 1) / 16)));

    expect(styles).toHaveLength(16);
    // The yellow map at its brightest: rgb(245, 184, 74) at 0.55 over the background, 3.9 to 1.
    expect(contrast(styles.at(-1)!)).toBeGreaterThanOrEqual(3.9);
  });
});
