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

/** The percentile `share` of the sorted values, the nearest rank. */
function percentile(sorted: Float64Array, share: number): number {
  return sorted[Math.max(0, Math.min(sorted.length - 1, Math.ceil(share * sorted.length) - 1))]!;
}

/**
 * The cells of the map on the screen to draw (spec pair-indicators «Карта стакана на графике»): a column a candle, as
 * wide as a candle; a cell a row of the service with a value, from the price of its row to that of the next one. Only
 * the cells over the 75th percentile of the cells on the screen are drawn, their brightness the way from it to the 98th,
 * to the power 1.5, at most 1 — one huge level does not put out the rest. With the 98th no higher than the 75th nothing
 * stands out, and there is no map. A column past the screen, and a candle without a column, has no cells.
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

    // A cell a row of the service (stand of group 8): the rows are not joined.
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
  // The cells over or under the pane are not on the screen (second review, finding G): they neither count in the
  // percentiles nor are drawn.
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
  const floor = percentile(sorted, floorShare);
  const top = percentile(sorted, topShare);
  if (top <= floor) {
    return [];
  }

  return shown.flatMap((cell) =>
    cell.value <= floor
      ? []
      : [
          {
            ...cell,
            alpha: Math.min(1, ((cell.value - floor) / (top - floor)) ** brightnessPower),
          },
        ],
  );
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
