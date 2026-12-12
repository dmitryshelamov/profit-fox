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
  /** How bright: its value to the 95th percentile of the cells on the screen, at most 1. */
  readonly alpha: number;
}

/**
 * How many rows of the service one cell of the map holds (design.md, decision 8; task 7.5): a frame of 300 candles of 200
 * rows took 36 ms on the laptop with a cell a row, so the rows are joined by two, their values summed.
 */
export const rowsPerCell = 2;

/** The steps of brightness the map is painted in: one style a step, not one a cell. */
const brightnessSteps = 16;

/** The lowest price of row `row` of the map: (1 + `step`) to the power of `row`. */
export function rowPrice(row: number, step: number): number {
  return (1 + step) ** row;
}

/** The 95th percentile of the values, the nearest rank. */
function percentile95(values: readonly number[]): number {
  if (values.length === 0) {
    return 0;
  }

  const sorted = [...values].sort((left, right) => left - right);
  return sorted[Math.min(sorted.length - 1, Math.ceil(0.95 * sorted.length) - 1)]!;
}

/**
 * The cells of the map on the screen (spec pair-indicators «Карта стакана на графике»): a column a candle, as wide as the
 * room to the next one; a cell a row with a value, from the price of its row to that of the next one; its brightness its
 * value to the 95th percentile of the cells on the screen, at most 1 — one huge level does not put out the rest. A
 * column past the screen, and a candle without a column, has no cells.
 */
export function mapCells(
  columns: readonly MapColumn[],
  step: number,
  place: {
    readonly x: (time: UTCTimestamp) => number | null;
    readonly y: (price: number) => number | null;
    readonly width: number;
    /** The height of the pane: cells over or under it are not on the screen. */
    readonly height?: number;
    /** The room of a candle on the time scale: a column is that wide. */
    readonly barWidth?: number;
  },
  joined = rowsPerCell,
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
    // A candle wide (second review, finding F): a column before a gap paints no candle without a column.
    const width = Math.max(1, place.barWidth ?? room(index));
    const left = at - width / 2;
    if (left + width < 0 || left > place.width) {
      return [];
    }

    // The rows joined by `joined` from a multiple of it, so that the cells of every column stand on the same prices.
    const rows = (from: number, values: readonly (number | string)[]) => {
      const sums = new Map<number, number>();
      values.forEach((value, offset) => {
        const cell = Math.floor((from + offset) / joined);
        sums.set(cell, (sums.get(cell) ?? 0) + Number(value));
      });
      return [...sums].flatMap(([cell, amount]) => {
        const y1 = place.y(rowPrice(cell * joined, step));
        const y2 = place.y(rowPrice((cell + 1) * joined, step));
        return amount <= 0 || y1 === null || y2 === null
          ? []
          : [{ x: left, width, y1, y2, value: amount }];
      });
    };
    return [
      ...rows(Number(column.bidFrom), column.bids),
      ...rows(Number(column.askFrom), column.asks),
    ];
  });
  // The cells over or under the pane are not on the screen (second review, finding G): they neither count in the 95th
  // percentile nor are drawn.
  const height = place.height;
  const shown =
    height === undefined
      ? raw
      : raw.filter(
          (cell) => Math.max(cell.y1, cell.y2) >= 0 && Math.min(cell.y1, cell.y2) <= height,
        );
  const top = percentile95(shown.map((cell) => cell.value));
  return shown.map((cell) => ({ ...cell, alpha: top > 0 ? Math.min(1, cell.value / top) : 0 }));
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
          const cells = mapCells(this.columns, this.step, {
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
