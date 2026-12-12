import type { UTCTimestamp } from 'lightweight-charts';

import type { BookWall, ChartWall } from '@/api/market';

/** The key of the choice «Снятые стены» in the browser. */
export const hiddenCancelledKey = 'pair-walls-hidden-cancelled';

/** A segment of a wall on the chart. */
export interface WallSegment {
  readonly wall: ChartWall;
  readonly x1: number;
  readonly x2: number;
  readonly y: number;
  readonly width: 2 | 4 | 6;
  readonly color: string;
  readonly label?: string;
}

export function wallWidth(size: number, threshold: number): 2 | 4 | 6 {
  throw new Error(`not yet: ${size} ${threshold}`);
}

export function wallColor(wall: BookWall): string {
  throw new Error(`not yet: ${wall.price}`);
}

export function wallSegments(
  walls: readonly ChartWall[],
  threshold: number | null,
  place: {
    readonly x: (time: UTCTimestamp) => number | null;
    readonly y: (price: number) => number | null;
    readonly right: number;
    readonly hideCancelled: boolean;
  },
): WallSegment[] {
  throw new Error(`not yet: ${walls.length} ${threshold} ${place.right}`);
}
