import type {
  IPrimitivePaneRenderer,
  IPrimitivePaneView,
  ISeriesPrimitive,
  SeriesAttachedParameter,
  Time,
  UTCTimestamp,
} from 'lightweight-charts';

/** The cloud where span A is over span B, and where it is under. */
const cloudColors = { up: 'rgba(63, 179, 127, 0.14)', down: 'rgba(229, 72, 77, 0.14)' } as const;

/** A point of the cloud: the time and the two spans. */
export interface CloudPoint {
  readonly time: UTCTimestamp;
  readonly a: number;
  readonly b: number;
}

/** A piece of the cloud to fill: green where A is over B, its corners in the pixels of the chart. */
export interface CloudShape {
  readonly up: boolean;
  readonly points: readonly (readonly [number, number])[];
}

/** The points of the spans A and B at the times both have a value, those past the last candle too. */
export function cloudPoints(
  a: readonly { readonly time: UTCTimestamp; readonly value?: number }[],
  b: readonly { readonly time: UTCTimestamp; readonly value?: number }[],
): CloudPoint[] {
  const under = new Map(
    b.flatMap((point) => (point.value === undefined ? [] : [[point.time, point.value] as const])),
  );
  return a.flatMap((point) => {
    const other = under.get(point.time);
    return point.value === undefined || other === undefined
      ? []
      : [{ time: point.time, a: point.value, b: other }];
  });
}

/**
 * The pieces of the cloud between every two points the chart can place: a quadrilateral where A stays on one side of
 * B, two triangles meeting where they cross, so the color turns at the crossing.
 */
export function cloudShapes(
  points: readonly CloudPoint[],
  x: (time: UTCTimestamp) => number | null,
  y: (price: number) => number | null,
): CloudShape[] {
  const placed = points.flatMap((point) => {
    const at = x(point.time);
    const a = y(point.a);
    const b = y(point.b);
    return at === null || a === null || b === null
      ? []
      : [{ x: at, a, b, up: point.a >= point.b, difference: point.a - point.b }];
  });
  return placed.slice(1).flatMap((point, index): CloudShape[] => {
    const before = placed[index]!;
    if (before.up === point.up) {
      return [
        {
          up: before.up,
          points: [
            [before.x, before.a],
            [point.x, point.a],
            [point.x, point.b],
            [before.x, before.b],
          ],
        },
      ];
    }

    const share = before.difference / (before.difference - point.difference);
    const cross: [number, number] = [
      before.x + share * (point.x - before.x),
      before.a + share * (point.a - before.a),
    ];
    return [
      { up: before.up, points: [[before.x, before.a], cross, [before.x, before.b]] },
      { up: point.up, points: [cross, [point.x, point.a], [point.x, point.b]] },
    ];
  });
}

/**
 * The cloud of Ichimoku between its spans A and B (change redesign-pair-page, task 3.4): drawn under the lines of the
 * series it is attached to, green where A is over B and red where it is under. The library has no fill between two
 * series, so the cloud fills the pieces `cloudShapes` counts.
 */
export class IchimokuCloud implements ISeriesPrimitive<Time> {
  private chartOf: SeriesAttachedParameter<Time> | null = null;
  private points: readonly CloudPoint[] = [];

  attached(param: SeriesAttachedParameter<Time>): void {
    this.chartOf = param;
  }

  detached(): void {
    this.chartOf = null;
  }

  /** The spans to fill between: where both are there. */
  setPoints(points: readonly CloudPoint[]): void {
    this.points = points;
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
        target.useMediaCoordinateSpace(({ context }) => {
          const scale = attached.chart.timeScale();
          cloudShapes(
            this.points,
            (time) => scale.timeToCoordinate(time),
            (price) => attached.series.priceToCoordinate(price),
          ).forEach((shape) => {
            context.fillStyle = shape.up ? cloudColors.up : cloudColors.down;
            context.beginPath();
            shape.points.forEach(([x, y], index) =>
              index === 0 ? context.moveTo(x, y) : context.lineTo(x, y),
            );
            context.closePath();
            context.fill();
          });
        });
      },
    };
  }
}
