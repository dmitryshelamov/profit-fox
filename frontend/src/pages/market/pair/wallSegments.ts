import type {
  IPrimitivePaneRenderer,
  IPrimitivePaneView,
  ISeriesPrimitive,
  Logical,
  SeriesAttachedParameter,
  Time,
  UTCTimestamp,
} from 'lightweight-charts';

import type { BookWall, ChartWall } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';

import type { ChartWalls } from '../chartDrawing';
import { bookMoney } from './bookFormat';

/** The key of the choice «Снятые стены» in the browser (spec pair-indicators «Ряд «На графике»»). */
export const hiddenCancelledKey = 'pair-walls-hidden-cancelled';

/** How far from a segment, in pixels, the cursor still finds its wall. */
const hitRoom = 4;

/** The height of the label of a wall with room around it: labels nearer than this on the screen would overlap. */
export const labelRoom = 14;

/** The backing of a label: the colour of the chart, a little see-through, so the label reads over the lines and the map. */
export const labelBacking = `${chartColors.background}CC`;

/** A segment of a wall on the chart, in the pixels of the chart. */
export interface WallSegment {
  readonly wall: ChartWall;
  readonly x1: number;
  readonly x2: number;
  readonly y: number;
  readonly width: 2 | 4 | 6;
  readonly color: string;
  /** The size written at the right edge: an open wall only. */
  readonly label?: string;
}

/**
 * The thickness of a wall by its size to the threshold of the pair (spec «Вид отрезка стены»): 2 pixels under two
 * thresholds, 4 under five, 6 from five.
 */
export function wallWidth(size: number, threshold: number): 2 | 4 | 6 {
  if (threshold <= 0) {
    return 2;
  }

  const times = size / threshold;
  return times < 2 ? 2 : times < 5 ? 4 : 6;
}

/**
 * The color of a wall (spec «Вид отрезка стены»): an ask red, a bid green, a cancelled one yellow, one gone out of the book
 * or lost in the color of its side, paler.
 */
export function wallColor(wall: BookWall): string {
  const side = wall.side === 'bid' ? chartColors.up : chartColors.down;
  switch (wall.status) {
    case 'cancelled':
      return chartColors.event;
    case 'outOfView':
    case 'lost':
      return `${side}66`;
    default:
      return side;
  }
}

/**
 * The segments of the walls (spec «Стены стакана на графике»): on the price of each, from the candle it started in to the
 * candle it ended in, an open one to the right edge with its size; the cancelled ones left out when they are hidden. A
 * wall whose candle or price the chart cannot place is not drawn.
 */
export function wallSegments(
  walls: readonly ChartWall[],
  threshold: number | null,
  place: {
    readonly x: (time: UTCTimestamp) => number | null;
    readonly y: (price: number) => number | null;
    readonly right: number;
    readonly hideCancelled: boolean;
  },
  most = 300,
): WallSegment[] {
  const segments = walls.flatMap((item): WallSegment[] => {
    const wall = item.wall;
    if (place.hideCancelled && wall.status === 'cancelled') {
      return [];
    }

    const x1 = place.x((Number(item.time) / 1000) as UTCTimestamp);
    const open = item.until === null;
    const x2 = open ? place.right : place.x((Number(item.until) / 1000) as UTCTimestamp);
    const y = place.y(Number(wall.price));
    if (x1 === null || x2 === null || y === null) {
      return [];
    }

    return [
      {
        wall: item,
        x1,
        x2,
        y,
        width: wallWidth(Number(wall.size), threshold ?? Number(wall.size)),
        color: wallColor(wall),
        ...(open ? { label: bookMoney(wall.size) } : {}),
      },
    ];
  });
  // Second review, finding E: no more than `most` segments on the screen, the largest staying.
  return keptLabels(
    segments
      .filter(
        (segment) =>
          Math.max(segment.x1, segment.x2) >= 0 && Math.min(segment.x1, segment.x2) <= place.right,
      )
      .sort((left, right) => Number(right.wall.wall.size) - Number(left.wall.wall.size))
      .slice(0, most),
  );
}

/** The baseline of the label of a segment: just over its line. */
function labelY(segment: WallSegment): number {
  return segment.y - segment.width / 2 - 1;
}

/**
 * The labels kept (stand of group 8, owner's word 2026-12-13; spec «Вид отрезка стены»): the labels of the open walls
 * stand at the right edge, so two of them nearer than `labelRoom` would overlap; of those the label of the larger wall
 * stays, on equal sizes that of the wall nearer the price, the others go — their size is in the card. The segments keep
 * their order.
 */
export function keptLabels(segments: readonly WallSegment[]): WallSegment[] {
  const nearness = (segment: WallSegment) =>
    Math.abs(Number(segment.wall.wall.distance ?? Number.POSITIVE_INFINITY));
  const ranked = segments
    .filter((segment) => segment.label !== undefined)
    .sort(
      (left, right) =>
        Number(right.wall.wall.size) - Number(left.wall.wall.size) ||
        nearness(left) - nearness(right),
    );
  const taken: number[] = [];
  const kept = new Set<WallSegment>();
  ranked.forEach((segment) => {
    const y = labelY(segment);
    if (taken.every((other) => Math.abs(other - y) >= labelRoom)) {
      taken.push(y);
      kept.add(segment);
    }
  });
  return segments.map((segment) => {
    if (segment.label === undefined || kept.has(segment)) {
      return segment;
    }

    return {
      wall: segment.wall,
      x1: segment.x1,
      x2: segment.x2,
      y: segment.y,
      width: segment.width,
      color: segment.color,
    };
  });
}

/** The x of a time on the candles `times` (seconds). */
export function placeTime(
  times: readonly number[],
  time: number,
  at: (index: number) => number | null,
): number | null {
  // Second review, finding B: the scale places only the times of its candles. A time before the first candle stands at
  // the first — a wall placed before the loaded history —, a time between candles at the next one, past the last at the
  // last.
  if (times.length === 0) {
    return null;
  }

  let low = 0;
  let high = times.length - 1;
  if (time >= times[high]!) {
    return at(high);
  }

  while (low < high) {
    const middle = Math.floor((low + high) / 2);
    if (times[middle]! < time) {
      low = middle + 1;
    } else {
      high = middle;
    }
  }

  return at(low);
}

/** The wall of the segment under a point, the nearest of those within a few pixels; none away from them. */
export function wallAt(segments: readonly WallSegment[], x: number, y: number): ChartWall | null {
  const near = segments.filter(
    (segment) =>
      x >= Math.min(segment.x1, segment.x2) - hitRoom &&
      x <= Math.max(segment.x1, segment.x2) + hitRoom &&
      Math.abs(segment.y - y) <= segment.width / 2 + hitRoom,
  );
  near.sort((left, right) => Math.abs(left.y - y) - Math.abs(right.y - y));
  return near[0]?.wall ?? null;
}

/**
 * The walls of the book over the candles (change add-pair-order-book, design.md, decision 7): one primitive draws every
 * segment of `wallSegments` on the scale of the candles, with the size of an open wall at the right edge, and finds the
 * wall under the cursor for its card.
 */
export class WallSegmentsPrimitive implements ISeriesPrimitive<Time> {
  /** The walls given last, the cancelled left out while they are hidden. */
  walls: readonly ChartWall[] = [];
  private threshold: number | null = null;
  private chartOf: SeriesAttachedParameter<Time> | null = null;
  private drawn: readonly WallSegment[] = [];

  attached(param: SeriesAttachedParameter<Time>): void {
    this.chartOf = param;
  }

  detached(): void {
    this.chartOf = null;
  }

  /** The walls to draw. */
  setWalls(walls: ChartWalls): void {
    this.walls = walls.hideCancelled
      ? walls.items.filter((item) => item.wall.status !== 'cancelled')
      : walls.items;
    this.threshold = walls.threshold;
    this.chartOf?.requestUpdate();
  }

  /** The wall under a point of the chart, as last drawn. */
  at(x: number, y: number): ChartWall | null {
    return wallAt(this.drawn, x, y);
  }

  paneViews(): readonly IPrimitivePaneView[] {
    return [{ zOrder: () => 'normal', renderer: () => this.renderer() }];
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
          const times = attached.series.data().map((point) => Number(point.time));
          this.drawn = wallSegments(this.walls, this.threshold, {
            x: (time) =>
              placeTime(times, Number(time), (index) =>
                scale.logicalToCoordinate(index as Logical),
              ),
            y: (price) => attached.series.priceToCoordinate(price),
            right: mediaSize.width,
            hideCancelled: false,
          });
          context.font = '10px sans-serif';
          context.textAlign = 'right';
          context.textBaseline = 'bottom';
          this.drawn.forEach((segment) => {
            context.fillStyle = segment.color;
            context.fillRect(
              segment.x1,
              segment.y - segment.width / 2,
              Math.max(1, segment.x2 - segment.x1),
              segment.width,
            );
          });
          // The labels over every line, each on its backing (stand of group 8).
          this.drawn.forEach((segment) => {
            if (segment.label === undefined) {
              return;
            }

            const width = context.measureText(segment.label).width;
            const bottom = labelY(segment);
            context.fillStyle = labelBacking;
            context.fillRect(segment.x2 - 6 - width, bottom - 12, width + 4, 12);
            context.fillStyle = segment.color;
            context.fillText(segment.label, segment.x2 - 4, bottom);
          });
        });
      },
    };
  }
}
