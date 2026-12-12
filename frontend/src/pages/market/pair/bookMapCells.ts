import type { UTCTimestamp } from 'lightweight-charts';

import type { MapColumn } from '@/api/market';

/** A cell of the map of the book on the chart (change add-pair-order-book, design.md, decision 8). */
export interface MapCell {
  readonly x: number;
  readonly width: number;
  readonly y1: number;
  readonly y2: number;
  readonly value: number;
  readonly alpha: number;
}

/** The lowest price of row `row` of the map: (1 + `step`) to the power of `row`. */
export function rowPrice(row: number, step: number): number {
  throw new Error(`not yet: ${row} ${step}`);
}

export function mapCells(
  columns: readonly MapColumn[],
  step: number,
  place: {
    readonly x: (time: UTCTimestamp) => number | null;
    readonly y: (price: number) => number | null;
    readonly width: number;
  },
): MapCell[] {
  throw new Error(`not yet: ${columns.length} ${step} ${place.width}`);
}

export function mapNote(timeframe: string, keptDays: number): string {
  throw new Error(`not yet: ${timeframe} ${keptDays}`);
}
