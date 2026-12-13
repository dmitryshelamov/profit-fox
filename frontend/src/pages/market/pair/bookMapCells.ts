import type {
  IPrimitivePaneRenderer,
  IPrimitivePaneView,
  ISeriesPrimitive,
  SeriesAttachedParameter,
  Time,
  UTCTimestamp,
} from 'lightweight-charts';

import type { MapColumn } from '@/api/market';

import type { ChartBookMap } from '../chartDrawing';

/**
 * The one color of the map, for the bids and the asks alike (design.md, decision 8): the side is told by the price. A cold
 * indigo (stand of group 8, owner's word 2026-12-13): the yellow of the cancelled walls and of the events, the green and
 * red of the sides, the orange of the accent, the blue of OI and the violet of the third SMA stay apart from it.
 */
const mapColor = [124, 108, 246] as const;

/**
 * How opaque the brightest step is: the indigo is darker than the yellow it replaced, so its brightest cell is laid at
 * 0.9, not 0.55, to stand out of the background as much (contrast 4.1 against 3.9 to 1).
 */
const brightestAlpha = 0.9;

/** A cell of the map of the book on the chart (change add-pair-order-book, design.md, decision 8). */
export interface MapCell {
  readonly x: number;
  readonly width: number;
  readonly y1: number;
  readonly y2: number;
  readonly value: number;
  /** How bright: its way from the floor to the top of the screen, to the power 1.5, at most 1. */
  readonly alpha: number;
}

/**
 * The floor and the top of the brightness (design.md, decision 8; stand of group 8, owner's word 2026-12-13): the cells
 * at or under the 75th percentile of the screen are the usual liquidity and are not drawn; from there the brightness
 * grows to the 98th, to the power 1.5, so that only the large orders stand out, as on the heatmap of CoinGlass.
 */
const floorShare = 0.75;
const topShare = 0.98;
const brightnessPower = 1.5;

/** The steps of brightness the map is painted in: one style a step, not one a cell. */
const brightnessSteps = 16;

/** The lowest price of row `row` of the map: (1 + `step`) to the power of `row`. */
export function rowPrice(row: number, step: number): number {
  return (1 + step) ** row;
}

/**
 * The k-th smallest of the first `length` values, `k` from 0 (task 7.5): the number a sort would put at `k`, equal values
 * included, without sorting. Reorders the values.
 */
function select(values: Float64Array, length: number, k: number): number {
  let left = 0;
  let right = length - 1;
  while (left < right) {
    const pivot = values[(left + right) >> 1]!;
    let low = left;
    let high = right;
    while (low <= high) {
      while (values[low]! < pivot) {
        low += 1;
      }
      while (values[high]! > pivot) {
        high -= 1;
      }
      if (low <= high) {
        const swap = values[low]!;
        values[low] = values[high]!;
        values[high] = swap;
        low += 1;
        high -= 1;
      }
    }
    if (k <= high) {
      right = high;
    } else if (k >= low) {
      left = low;
    } else {
      return values[k]!;
    }
  }
  return values[k]!;
}

/** The rank of the percentile `share` of `length` values, the nearest rank: where the sorted values have it. */
function rankOf(share: number, length: number): number {
  return Math.max(0, Math.min(length - 1, Math.ceil(share * length) - 1));
}

/** The percentile `share` of the values, the nearest rank, as the sorted values have it (task 7.5). */
export function percentileOf(values: Float64Array, share: number): number {
  return select(values.slice(), values.length, rankOf(share, values.length));
}

/**
 * The columns of the map laid out once (task 7.5): the time of each column, its cells in a row — the bids, then the asks,
 * those with a value only — their rows and values, and the room for the cells of a frame. Prepared again only on new
 * columns or a new step of the rows: a frame of the chart scrolling reads them, it does not read the columns again.
 */
export interface PreparedMap {
  readonly columns: readonly MapColumn[];
  readonly step: number;
  /** The time of each column, in seconds. */
  readonly times: Float64Array;
  /** Where the cells of each column start; one more at the end, their count. */
  readonly starts: Int32Array;
  readonly rows: Float64Array;
  readonly values: Float64Array;
  /** The lowest and the highest row, and whether every row is whole: then a frame asks the coordinate of a row once. */
  readonly lowest: number;
  readonly highest: number;
  readonly whole: boolean;
  /** The room of a frame: the cells on the screen, and their values to pick the percentiles from. */
  readonly scratch: {
    readonly x: Float64Array;
    readonly width: Float64Array;
    readonly y1: Float64Array;
    readonly y2: Float64Array;
    readonly value: Float64Array;
    readonly ranked: Float64Array;
  };
}

/** Lays out the columns of the map once (task 7.5); a value not over 0 has no cell. */
export function prepareMap(columns: readonly MapColumn[], step: number): PreparedMap {
  const count = columns.reduce(
    (total, column) =>
      total +
      column.bids.filter((value) => Number(value) > 0).length +
      column.asks.filter((value) => Number(value) > 0).length,
    0,
  );
  const times = new Float64Array(columns.length);
  const starts = new Int32Array(columns.length + 1);
  const rows = new Float64Array(count);
  const values = new Float64Array(count);
  let at = 0;
  let lowest = Infinity;
  let highest = -Infinity;
  let whole = true;
  const lay = (from: number, side: readonly (number | string)[]) =>
    side.forEach((value, offset) => {
      const amount = Number(value);
      if (amount > 0) {
        const row = from + offset;
        rows[at] = row;
        values[at] = amount;
        lowest = Math.min(lowest, row);
        highest = Math.max(highest, row);
        whole &&= Number.isInteger(row);
        at += 1;
      }
    });
  columns.forEach((column, index) => {
    times[index] = Number(column.time) / 1000;
    starts[index] = at;
    lay(Number(column.bidFrom), column.bids);
    lay(Number(column.askFrom), column.asks);
  });
  starts[columns.length] = at;
  return {
    columns,
    step,
    times,
    starts,
    rows,
    values,
    lowest,
    highest,
    whole,
    scratch: {
      x: new Float64Array(count),
      width: new Float64Array(count),
      y1: new Float64Array(count),
      y2: new Float64Array(count),
      value: new Float64Array(count),
      ranked: new Float64Array(count),
    },
  };
}

/** Where a cell of the map stands on the chart: the scales of time and price, the size of the pane. */
export interface MapPlace {
  readonly x: (time: UTCTimestamp) => number | null;
  readonly y: (price: number) => number | null;
  readonly width: number;
  /** The height of the pane: cells over or under it are not on the screen. */
  readonly height?: number;
  /** The room of a candle on the time scale: a column is that wide. */
  readonly barWidth?: number;
}

/**
 * The cells of the map on the screen to draw (spec pair-indicators «Карта стакана на графике»): a column a candle, as
 * wide as a candle; a cell a row of the service with a value, from the price of its row to that of the next one. Only
 * the cells over the 75th percentile of the cells on the screen are drawn, their brightness the way from it to the 98th,
 * to the power 1.5, at most 1 — one huge level does not put out the rest. With the 98th no higher than the 75th nothing
 * stands out, and there is no map. A column past the screen, and a candle without a column, has no cells.
 */
export function mapCells(columns: readonly MapColumn[], step: number, place: MapPlace): MapCell[] {
  return cellsOf(prepareMap(columns, step), place);
}

/**
 * The cells of `mapCells` of prepared columns (task 7.5): the same cells, to the bit, as cell by cell — the coordinate
 * of a row asked once a frame, not twice a cell, the cells of the screen kept in the room of the map, not an object each,
 * and the percentiles picked, not sorted. Objects only for the cells drawn.
 */
export function cellsOf(map: PreparedMap, place: MapPlace): MapCell[] {
  const { times, starts, rows, values, lowest, scratch } = map;
  // The coordinate of each row and of the one over the highest, once a frame; NaN where the price is off the scale.
  const rowY = map.whole && rows.length > 0 ? new Float64Array(map.highest - lowest + 2) : null;
  if (rowY !== null) {
    for (let row = 0; row < rowY.length; row += 1) {
      rowY[row] = place.y(rowPrice(lowest + row, map.step)) ?? Number.NaN;
    }
  }
  const yOf = (row: number) =>
    rowY !== null ? rowY[row - lowest]! : (place.y(rowPrice(row, map.step)) ?? Number.NaN);

  const placed: number[] = [];
  const xs: number[] = [];
  times.forEach((time, index) => {
    const at = place.x(time as UTCTimestamp);
    if (at !== null) {
      placed.push(index);
      xs.push(at);
    }
  });
  const height = place.height;
  let count = 0;
  placed.forEach((column, index) => {
    const here = xs[index]!;
    const next = xs[index + 1];
    const before = xs[index - 1];
    const room = next !== undefined ? next - here : before !== undefined ? here - before : 2;
    // A candle wide (second review, finding F): a column before a gap paints no candle without a column.
    const width = Math.max(1, place.barWidth ?? room);
    const left = here - width / 2;
    if (left + width < 0 || left > place.width) {
      return;
    }

    // A cell a row of the service (stand of group 8): the rows are not joined.
    for (let cell = starts[column]!; cell < starts[column + 1]!; cell += 1) {
      const y1 = yOf(rows[cell]!);
      const y2 = yOf(rows[cell]! + 1);
      // The cells over or under the pane are not on the screen (second review, finding G): they neither count in the
      // percentiles nor are drawn.
      if (
        Number.isNaN(y1) ||
        Number.isNaN(y2) ||
        (height !== undefined && (Math.max(y1, y2) < 0 || Math.min(y1, y2) > height))
      ) {
        continue;
      }

      scratch.x[count] = left;
      scratch.width[count] = width;
      scratch.y1[count] = y1;
      scratch.y2[count] = y2;
      scratch.value[count] = values[cell]!;
      scratch.ranked[count] = values[cell]!;
      count += 1;
    }
  });
  if (count === 0) {
    return [];
  }

  const floor = select(scratch.ranked, count, rankOf(floorShare, count));
  const top = select(scratch.ranked, count, rankOf(topShare, count));
  if (top <= floor) {
    return [];
  }

  const cells: MapCell[] = [];
  for (let cell = 0; cell < count; cell += 1) {
    const value = scratch.value[cell]!;
    if (value > floor) {
      cells.push({
        x: scratch.x[cell]!,
        width: scratch.width[cell]!,
        y1: scratch.y1[cell]!,
        y2: scratch.y2[cell]!,
        value,
        alpha: Math.min(1, ((value - floor) / (top - floor)) ** brightnessPower),
      });
    }
  }
  return cells;
}

/** Paints the cells in steps of brightness: one style a step (task 7.5). */
export function paintCells(context: CanvasRenderingContext2D, cells: readonly MapCell[]): void {
  const [red, green, blue] = mapColor;
  const byStep: MapCell[][] = Array.from({ length: brightnessSteps + 1 }, () => []);
  cells.forEach((cell) => byStep[Math.round(cell.alpha * brightnessSteps)]!.push(cell));
  byStep.forEach((shade, index) => {
    if (index === 0 || shade.length === 0) {
      return;
    }

    context.fillStyle = `rgba(${red}, ${green}, ${blue}, ${((index / brightnessSteps) * brightestAlpha).toFixed(3)})`;
    shade.forEach((cell) =>
      context.fillRect(
        cell.x,
        Math.min(cell.y1, cell.y2),
        cell.width,
        Math.max(1, Math.abs(cell.y2 - cell.y1)),
      ),
    );
  });
}

/** The words at the left edge of the map when the chart reaches past it (scenario «Глубже срока»). */
export function mapNote(timeframe: string, keptDays: number): string {
  return `карта на ${timeframe} хранится ${keptDays} дней`;
}

/**
 * The map of the book behind the candles (change add-pair-order-book, design.md, decision 8): one pass over the cells of
 * `mapCells` under the series, one color; at the left edge of the map the words of how long it is kept when the candles
 * reach past it.
 */
export class BookMapPrimitive implements ISeriesPrimitive<Time> {
  /** The columns given last. */
  columns: readonly MapColumn[] = [];
  /** How many days the columns of the timeframe are kept. */
  keptDays = 0;
  /** The words at the left edge of the map, none while the candles do not reach past what is kept. */
  note: string | null = null;
  private step = 0.001;
  private chartOf: SeriesAttachedParameter<Time> | null = null;
  private preparedMap: PreparedMap | undefined;

  /** The columns laid out for the frames (task 7.5): the same while neither the columns nor the step of the rows change. */
  get prepared(): PreparedMap | undefined {
    return this.preparedMap;
  }

  attached(param: SeriesAttachedParameter<Time>): void {
    this.chartOf = param;
  }

  detached(): void {
    this.chartOf = null;
  }

  /** The map to draw, and whether the candles of the chart reach past what is kept. */
  setMap(map: ChartBookMap, firstCandle: number | undefined, lastCandle: number | undefined): void {
    this.columns = map.columns;
    this.step = map.step;
    this.keptDays = map.keptDays;
    this.note =
      firstCandle !== undefined &&
      lastCandle !== undefined &&
      map.keptDays > 0 &&
      firstCandle < lastCandle - map.keptDays * 86_400_000
        ? mapNote(map.timeframe, map.keptDays)
        : null;
    this.chartOf?.requestUpdate();
  }

  paneViews(): readonly IPrimitivePaneView[] {
    return [{ zOrder: () => 'bottom', renderer: () => this.renderer() }];
  }

  private renderer(): IPrimitivePaneRenderer | null {
    const attached = this.chartOf;
    if (attached === null) {
      return null;
    }

    return {
      draw: (target) => {
        target.useMediaCoordinateSpace(({ context, mediaSize }) => {
          const scale = attached.chart.timeScale();
          if (this.preparedMap?.columns !== this.columns || this.preparedMap.step !== this.step) {
            this.preparedMap = prepareMap(this.columns, this.step);
          }
          const cells = cellsOf(this.preparedMap, {
            x: (time) => scale.timeToCoordinate(time),
            y: (price) => attached.series.priceToCoordinate(price),
            width: mediaSize.width,
            height: mediaSize.height,
            barWidth: scale.options().barSpacing,
          });
          paintCells(context, cells);
          const first = this.columns[0];
          const left =
            first === undefined
              ? null
              : scale.timeToCoordinate((Number(first.time) / 1000) as UTCTimestamp);
          if (this.note !== null && left !== null && left > 0) {
            context.fillStyle = 'rgba(140, 148, 163, 0.9)';
            context.font = '11px sans-serif';
            context.textAlign = 'right';
            context.fillText(this.note, left - 6, 16);
          }
        });
      },
    };
  }
}
