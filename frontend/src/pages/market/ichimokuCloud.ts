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

/**
 * The cloud of Ichimoku between its spans A and B (change redesign-pair-page, task 3.4): drawn under the lines of the
 * series it is attached to, green where A is over B and red where it is under. The library has no fill between two
 * series, so the cloud draws its own quadrilaterals from one point to the next.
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
          const at = this.points.flatMap((point) => {
            const x = scale.timeToCoordinate(point.time);
            const a = attached.series.priceToCoordinate(point.a);
            const b = attached.series.priceToCoordinate(point.b);
            return x === null || a === null || b === null
              ? []
              : [{ x, a, b, up: point.a >= point.b }];
          });
          at.slice(1).forEach((point, index) => {
            const before = at[index]!;
            context.fillStyle = before.up ? cloudColors.up : cloudColors.down;
            context.beginPath();
            context.moveTo(before.x, before.a);
            context.lineTo(point.x, point.a);
            context.lineTo(point.x, point.b);
            context.lineTo(before.x, before.b);
            context.closePath();
            context.fill();
          });
        });
      },
    };
  }
}
