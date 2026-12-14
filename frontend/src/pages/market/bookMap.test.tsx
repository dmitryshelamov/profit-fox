import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { SeriesAttachedParameter, Time, UTCTimestamp } from 'lightweight-charts';

import type { ChartCandle, MapColumn } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';
import recordedMap from '@/test/bookMap5m.fixture.json';
import { drawn, resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { putIndicators } from '@/test/indicators';
import { pair } from '@/test/market';
import { bookNow, endedWall, orderBookOf, wallsPageOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

import {
  BookMapPrimitive,
  type MapCell,
  mapCells,
  mapNote,
  paintCells,
  percentileOf,
  rowPrice,
} from './pair/bookMapCells';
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

/** A column of the map at `time`: 0.1 to 0.5 million in five rows of bids under 238, 0.6 to 1 million in five over it. */
function column(time: number, overrides: Partial<MapColumn> = {}): MapColumn {
  return {
    time,
    bidFrom: rowOf(238) - 5,
    bids: [100_000, 200_000, 300_000, 400_000, 500_000],
    askFrom: rowOf(238) + 1,
    asks: [600_000, 700_000, 800_000, 900_000, 1_000_000],
    ...overrides,
  };
}

/**
 * Four columns of 25 bids each, 100 cells: 70 of 0.3 million, 5 of 0.6 million, 21 of 1 million, one of 1.3 million,
 * two of 2 million and one of 2.4 million at 240.00 in the column of 10:00, the last — the 75th percentile is 0.6
 * million, the 98th 2 million.
 */
function screenOfWall(ten: number): MapColumn[] {
  const values = [
    ...Array.from({ length: 70 }, () => 300_000),
    ...Array.from({ length: 5 }, () => 600_000),
    ...Array.from({ length: 21 }, () => 1_000_000),
    1_300_000,
    2_000_000,
    2_000_000,
    2_400_000,
  ];
  return [0, 1, 2, 3].map((index) => ({
    time: ten + (index - 3) * hour,
    bidFrom: rowOf(240) - 24,
    bids: values.slice(index * 25, index * 25 + 25),
    askFrom: rowOf(240) + 1,
    asks: [],
  }));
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
  it('draws a cell of 2.4 million brightest when the 98th percentile of the screen is 2 million', () => {
    const ten = bookNow - 4 * hour;

    const cells = mapCells(screenOfWall(ten), 0.001, { x, y, width: 900 });

    const wall = cells.find((cell) => cell.value === 2_400_000)!;
    expect(wall.alpha).toBe(1);
    expect(wall.x).toBe(x((ten / 1000) as UTCTimestamp) - 1);
    expect(cells.filter((cell) => cell.value === 2_000_000).map((cell) => cell.alpha)).toEqual([
      1, 1,
    ]);
    // One row of the service a cell: the rows are not joined.
    expect(wall.y1).toBeCloseTo(y(rowPrice(rowOf(240), 0.001)), 6);
    expect(wall.y2).toBeCloseTo(y(rowPrice(rowOf(240) + 1, 0.001)), 6);
  });

  // Scenario «Обычная ликвидность».
  it('draws no cell at or under the 75th percentile of the screen', () => {
    const cells = mapCells(screenOfWall(bookNow - 4 * hour), 0.001, { x, y, width: 900 });

    expect(cells.some((cell) => cell.value <= 600_000)).toBe(false);
    expect(cells).toHaveLength(25);
  });

  it('draws a cell between the floor and the top by the power 1.5 of its share of the way', () => {
    const cells = mapCells(screenOfWall(bookNow - 4 * hour), 0.001, { x, y, width: 900 });

    // 1.3 million: half the way from 0.6 to 2 million, 0.5 to the power 1.5.
    expect(cells.find((cell) => cell.value === 1_300_000)?.alpha).toBeCloseTo(0.5 ** 1.5, 6);
    expect(cells.find((cell) => cell.value === 1_000_000)?.alpha).toBeCloseTo(
      (0.4 / 1.4) ** 1.5,
      6,
    );
  });

  it('draws a cell a row of the service, each row its own value', () => {
    const cells = mapCells(screenOfWall(bookNow - 4 * hour), 0.001, { x, y, width: 900 });

    cells.forEach((cell) => {
      const row = Math.round(Math.log(300 - cell.y1 / 10) / Math.log(1.001));
      expect(cell.y2).toBeCloseTo(y(rowPrice(row + 1, 0.001)), 6);
    });
    expect(cells.map((cell) => cell.value).sort((left, right) => left - right)).toEqual(
      [
        ...Array.from({ length: 20 }, () => 1_000_000),
        1_300_000,
        2_000_000,
        2_000_000,
        2_400_000,
        1_000_000,
      ].sort((left, right) => left - right),
    );
  });

  // Nothing stands out: the 98th percentile is no higher than the 75th.
  it('draws no map when the top is no higher than the floor', () => {
    const level = (time: number) =>
      column(time, {
        bids: [600_000, 600_000, 600_000, 600_000, 600_000],
        asks: [600_000, 600_000, 600_000, 600_000, 600_000],
      });

    expect(
      mapCells([level(bookNow - 2 * hour), level(bookNow - hour)], 0.001, { x, y, width: 900 }),
    ).toEqual([]);
    // Fewer than four cells on the screen: the 75th and the 98th percentile are the same cell.
    expect(
      mapCells([column(bookNow - hour, { bids: [100_000], asks: [200_000, 2_400_000] })], 0.001, {
        x,
        y,
        width: 900,
      }),
    ).toEqual([]);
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
      [1, 2, 3, 4].map((index) =>
        column(bookNow - index * hour, {
          bidFrom: bid - 1,
          bids: [index],
          askFrom: bid + 1,
          asks: [index + 4, index + 8],
        }),
      ),
      0.001,
      { x, y: (price) => 100_000 - price, width: 900 },
    );

    expect(cells.length).toBeGreaterThan(0);
    const prices = cells.flatMap((cell) => [100_000 - cell.y1, 100_000 - cell.y2]);
    expect(Math.min(...prices) / 100_000).toBeGreaterThan(1 - 0.0021);
    expect(Math.max(...prices) / 100_000).toBeLessThan(1 + 0.0041);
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

  // Finding G: the percentiles of the cells on the screen, not of those over or under it.
  it('counts the percentiles of the cells in the prices on the screen only', () => {
    const near = column(bookNow - hour);
    const far = column(bookNow - 2 * hour, {
      bidFrom: rowOf(200),
      bids: Array.from({ length: 50 }, () => 10_000_000),
      askFrom: rowOf(280),
      asks: [],
    });

    const cells = mapCells([near, far], 0.001, { x, y, width: 900, height: y(225) });

    // Of the ten cells on the screen the 75th percentile is 0.8 million, the 98th 1 million.
    expect(cells.map((cell) => [cell.value, cell.alpha])).toEqual([
      [900_000, 0.5 ** 1.5],
      [1_000_000, 1],
    ]);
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

/**
 * The cells of the map as `mapCells` gave them before task 7.5 sped it up, kept here word for word to check the new one
 * against: a cell an object, two coordinates of the price a cell, the percentiles by a full sort.
 */
function cellsBefore(
  columns: readonly MapColumn[],
  step: number,
  place: {
    readonly x: (time: UTCTimestamp) => number | null;
    readonly y: (price: number) => number | null;
    readonly width: number;
    readonly height?: number;
    readonly barWidth?: number;
  },
): MapCell[] {
  const placed = columns.flatMap((column) => {
    const at = place.x((Number(column.time) / 1000) as UTCTimestamp);
    return at === null ? [] : [{ column, at }];
  });
  const room = (index: number) => {
    const next = placed[index + 1];
    const before = placed[index - 1];
    const here = placed[index]!.at;
    return next !== undefined ? next.at - here : before !== undefined ? here - before.at : 2;
  };
  const raw = placed.flatMap(({ column, at }, index) => {
    const width = Math.max(1, place.barWidth ?? room(index));
    const left = at - width / 2;
    if (left + width < 0 || left > place.width) {
      return [];
    }

    const rows = (from: number, values: readonly (number | string)[]) =>
      values.flatMap((value, offset) => {
        const amount = Number(value);
        if (amount <= 0) {
          return [];
        }

        const y1 = place.y(rowPrice(from + offset, step));
        const y2 = place.y(rowPrice(from + offset + 1, step));
        return y1 === null || y2 === null ? [] : [{ x: left, width, y1, y2, value: amount }];
      });
    return [
      ...rows(Number(column.bidFrom), column.bids),
      ...rows(Number(column.askFrom), column.asks),
    ];
  });
  const height = place.height;
  const shown =
    height === undefined
      ? raw
      : raw.filter(
          (cell) => Math.max(cell.y1, cell.y2) >= 0 && Math.min(cell.y1, cell.y2) <= height,
        );
  if (shown.length === 0) {
    return [];
  }

  const sorted = Float64Array.from(shown, (cell) => cell.value).sort();
  const at = (share: number) =>
    sorted[Math.max(0, Math.min(sorted.length - 1, Math.ceil(share * sorted.length) - 1))]!;
  const floor = at(0.75);
  const top = at(0.98);
  if (top <= floor) {
    return [];
  }

  return shown.flatMap((cell) =>
    cell.value <= floor
      ? []
      : [{ ...cell, alpha: Math.min(1, ((cell.value - floor) / (top - floor)) ** 1.5) }],
  );
}

// Task 7.5: the frame of the map while the chart scrolls (main session's measure 2026-12-14: ~23 ms of 300 columns).
describe('the speed of the map of the book', () => {
  /** 24 columns of SOLUSDT on 5m as the API gave them on the stand, 2026-12-13 17:50–19:45 UTC. */
  const recorded = recordedMap.columns as readonly MapColumn[];
  const last = Number(recorded.at(-1)!.time);
  /**
   * The chart of 5m: `spacing` pixels a candle, the last column `shift` pixels left of 800; the price 56.5–59 on 394,
   * around the price of 57.8 then.
   */
  const placeOf = (shift: number, spacing = 30, high = 59, low = 56.5) => ({
    x: (time: UTCTimestamp) => 800 - shift - ((last - Number(time) * 1000) / 300_000) * spacing,
    y: (price: number) => ((high - price) / (high - low)) * 394,
    width: 850,
    height: 394,
    barWidth: spacing,
  });

  it('gives the cells of the map before, to the bit, on a recorded answer of the API', () => {
    const places = [
      placeOf(0),
      placeOf(137),
      placeOf(400, 12),
      placeOf(-60, 30, 58.5, 57.2),
      { ...placeOf(0), barWidth: undefined, height: undefined },
    ];

    places.forEach((place) => {
      const before = cellsBefore(recorded, recordedMap.step, place);
      expect(before.length).toBeGreaterThan(100);
      expect(mapCells(recorded, recordedMap.step, place)).toEqual(before);
    });
  });

  it('picks the 75th and the 98th percentiles as the sort did, with equal values and on one to three cells', () => {
    const sortedAt = (values: readonly number[], share: number) => {
      const sorted = Float64Array.from(values).sort();
      return sorted[Math.max(0, Math.min(sorted.length - 1, Math.ceil(share * sorted.length) - 1))];
    };
    let seed = 7;
    const random = () => (seed = (seed * 16_807) % 2_147_483_647) / 2_147_483_647;
    const samples = [
      [5],
      [5, 3],
      [3, 3],
      [9, 1, 4],
      [2, 2, 2],
      [1, 2, 2, 2, 3, 3, 3, 3],
      Array.from({ length: 1000 }, () => Math.ceil(random() * 20)),
      Array.from({ length: 4321 }, () => random() * 1e6),
    ];

    samples.forEach((values) =>
      [0.75, 0.98].forEach((share) =>
        expect(percentileOf(Float64Array.from(values), share)).toBe(sortedAt(values, share)),
      ),
    );
  });

  /** The map drawn on a fake chart: what it paints, and how many prices it asks the coordinates of. */
  function drawnMap() {
    let shift = 0;
    let prices = 0;
    const primitive = new BookMapPrimitive();
    primitive.attached({
      chart: {
        timeScale: () => ({
          timeToCoordinate: (time: UTCTimestamp) => placeOf(shift).x(time),
          options: () => ({ barSpacing: 30 }),
        }),
      },
      series: {
        priceToCoordinate: (price: number) => {
          prices += 1;
          return placeOf(shift).y(price);
        },
      },
      requestUpdate: () => undefined,
    } as unknown as SeriesAttachedParameter<Time>);
    const map = (columns: readonly MapColumn[], step = recordedMap.step) => ({
      timeframe: '5m',
      step,
      keptDays: 10,
      columns,
    });
    primitive.setMap(map(recorded), undefined, undefined);
    const draw = () => {
      const painted: unknown[] = [];
      let style = '';
      const context = {
        set fillStyle(value: string) {
          style = value;
        },
        fillRect: (...rect: number[]) => painted.push([style, ...rect]),
        fillText: () => undefined,
      } as unknown as CanvasRenderingContext2D;
      prices = 0;
      primitive
        .paneViews()[0]!
        .renderer()!
        .draw({
          useMediaCoordinateSpace: (paint: (scope: unknown) => void) =>
            paint({ context, mediaSize: { width: 850, height: 394 } }),
        } as never);
      return { painted, prices };
    };
    const paintedBefore = () => {
      const painted: unknown[] = [];
      let style = '';
      const context = {
        set fillStyle(value: string) {
          style = value;
        },
        fillRect: (...rect: number[]) => painted.push([style, ...rect]),
      } as unknown as CanvasRenderingContext2D;
      paintCells(context, cellsBefore(primitive.columns, recordedMap.step, placeOf(shift)));
      return painted;
    };
    return {
      primitive,
      draw,
      paintedBefore,
      scroll: (by: number) => (shift += by),
      setMap: (columns: readonly MapColumn[], step?: number) =>
        primitive.setMap(map(columns, step), undefined, undefined),
    };
  }

  it('prepares the columns once while the chart scrolls, and paints what it painted before', () => {
    const chart = drawnMap();
    chart.draw();
    const prepared = chart.primitive.prepared;
    expect(prepared).toBeDefined();

    [40, 40, -80, 137].forEach((by) => {
      chart.scroll(by);
      const { painted } = chart.draw();
      expect(chart.primitive.prepared).toBe(prepared);
      expect(painted).toEqual(chart.paintedBefore());
    });
  });

  it('prepares the columns again on new columns and on a new step of the rows', () => {
    const chart = drawnMap();
    chart.draw();
    const first = chart.primitive.prepared;

    chart.setMap(recorded.slice(1));
    chart.draw();
    const second = chart.primitive.prepared;
    expect(second).not.toBe(first);
    expect(chart.draw().painted).toEqual(chart.paintedBefore());

    chart.setMap(recorded.slice(1), 0.002);
    chart.draw();
    expect(chart.primitive.prepared).not.toBe(second);
  });

  it('asks the coordinate of a row once a frame, not twice a cell', () => {
    const chart = drawnMap();
    const rows = new Set(
      recorded.flatMap((column) => [
        ...column.bids.map((_, offset) => Number(column.bidFrom) + offset),
        ...column.asks.map((_, offset) => Number(column.askFrom) + offset),
      ]),
    );
    const span = Math.max(...rows) - Math.min(...rows) + 2;

    const { prices } = chart.draw();

    expect(prices).toBeLessThanOrEqual(span);
    expect(span).toBeLessThan(rows.size * 2);
  });
});
