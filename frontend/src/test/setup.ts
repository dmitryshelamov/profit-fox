import '@testing-library/jest-dom/vitest';

import { afterEach, vi } from 'vitest';

// A draft or a remembered pair must not leak from one test into the next.
afterEach(() => localStorage.clear());

// jsdom does not implement scrolling; the router restores scroll position on navigation.
window.scrollTo = () => undefined;

// jsdom lays nothing out. React Flow shows a node only after measuring it, so measurements report a size and the
// resize observer reports every observed element at once (the setup of React Flow's testing guide).
globalThis.ResizeObserver = class implements ResizeObserver {
  private readonly pending = new Set<ReturnType<typeof setTimeout>>();
  constructor(private readonly callback: ResizeObserverCallback) {}
  observe(target: Element) {
    const contentRect = { width: 1200, height: 800 } as DOMRectReadOnly;
    const timer = setTimeout(() => {
      this.pending.delete(timer);
      if (target.isConnected) {
        this.callback([{ target, contentRect } as ResizeObserverEntry], this);
      }
    });
    this.pending.add(timer);
  }
  unobserve() {}
  disconnect() {
    this.pending.forEach(clearTimeout);
    this.pending.clear();
  }
};

globalThis.DOMMatrixReadOnly ??= class {
  readonly m22: number;
  constructor(transform?: string) {
    const scale = /scale\(([\d.]+)\)/.exec(transform ?? '')?.[1];
    this.m22 = scale === undefined ? 1 : Number(scale);
  }
} as unknown as typeof DOMMatrixReadOnly;

Object.defineProperties(HTMLElement.prototype, {
  offsetHeight: {
    get(this: HTMLElement) {
      return parseFloat(this.style.height) || 100;
    },
  },
  offsetWidth: {
    get(this: HTMLElement) {
      return parseFloat(this.style.width) || 160;
    },
  },
});

// jsdom does not implement the modal state of <dialog>: opening and closing set and clear its `open` attribute.
HTMLDialogElement.prototype.showModal = function (this: HTMLDialogElement) {
  this.setAttribute('open', '');
};
HTMLDialogElement.prototype.close = function (this: HTMLDialogElement) {
  this.removeAttribute('open');
};

// jsdom has no canvas, so the chart library is replaced by a series that keeps the data it was given. Like the real
// library (its `ensureDefined`), the fake chart and everything it gave — series, panes, time scale, marks — throw on any
// call after `remove()` (task 19.1). Like the library (task 22.1), a range, a `rightOffset` or a scroll position given
// to the time scale is applied on the next animation frame, while new data moves the time scale at once.
vi.mock('lightweight-charts', async () => {
  const { drawn, paneNames, panelNameOf } = await import('./chart');
  /** A pane of the fake chart: the name its series are kept by, the name written on it, its stretch. */
  interface FakePane {
    name: string | null;
    label: string | undefined;
    factor: number | undefined;
    api: object | null;
    /** Kept while empty: made by `addPane(true)`. */
    keep: boolean;
  }
  /** The panes of the last chart: what `drawn` tells of their stretch and names. */
  let lastPanes: FakePane[] = [];
  const syncPanes = (panes: FakePane[] | null) => {
    lastPanes = panes ?? lastPanes;
    drawn.paneFactors = lastPanes.map((pane) => pane.factor!);
    drawn.paneLabels = lastPanes.map((pane) => pane.label!);
  };
  /** The bars in view of a chart nobody scrolled or zoomed: about its width over the spacing of its bars. */
  const defaultBarsInView = 150;
  /** The width of the time scale in pixels: the bars in view of a new chart at the spacing of 6 pixels. */
  const defaultWidth = 900;
  /** The methods of `target` that throw once `removed()` is true; what a method returns is guarded the same way. */
  const guarded = <T extends object>(target: T, removed: () => boolean): T =>
    new Proxy(target, {
      get(object, key, receiver) {
        const value = Reflect.get(object, key, receiver) as unknown;
        if (typeof value !== 'function') {
          return value;
        }

        return (...args: unknown[]) => {
          if (removed()) {
            throw new Error(`Value is undefined: ${String(key)} on a removed chart.`);
          }

          const result = (value as (...rest: unknown[]) => unknown).apply(object, args);
          return typeof result === 'object' && result !== null ? guarded(result, removed) : result;
        };
      },
    });
  return {
    CandlestickSeries: 'Candlestick',
    LineSeries: 'Line',
    HistogramSeries: 'Histogram',
    ColorType: { Solid: 'solid' },
    LineStyle: { Solid: 0, Dotted: 1, Dashed: 2, LargeDashed: 3, SparseDotted: 4 },
    TickMarkType: { Year: 0, Month: 1, DayOfMonth: 2, Time: 3, TimeWithSeconds: 4 },
    createChart: vi.fn((_container: unknown, chartOptions?: Record<string, unknown>) => {
      let removed = false;
      const isRemoved = () => removed;
      drawn.options = chartOptions ?? {};
      // The time scale as the library keeps it (tasks 20.1, 20.2): the points of time of the data of every series, empty
      // ones (whitespace) included; its last bar (the base) is the last point with a value of any series; the visible
      // logical range (`drawn.logicalRange`) is by the indexes of the points, and the library keeps its right edge as an
      // offset from the base. A new chart has no range and no offset given. When the base moves right with new points,
      // the range moves with it only when the last bar was in view and points were added; otherwise the library shifts the
      // offset back so the range stays (points added on the left, or a value put on a point that was there empty). A base
      // that moves left takes the range with it. A `rightOffset` applied puts the right edge that many bars past the base.
      // The time scale is `drawn.width` pixels wide, its bars `width / (to - from)` apart. What the time scale is told to
      // show waits for the next frame as the library's invalidation mask does (task 22.1): a range replaces what waits and
      // keeps the number of bars in view, so the spacing follows a width changed meanwhile; a `rightOffset` or a scroll
      // position is added to what waits and puts the right edge that many bars past the base, keeping the spacing.
      drawn.logicalRange = null;
      drawn.rightOffset = null;
      drawn.width = defaultWidth;
      type Waiting = { range: { from: number; to: number } } | { offset: number };
      let waiting: Waiting[] = [];
      let widthOnFrame: number | null = null;
      let frame: number | null = null;
      const spacing = () =>
        drawn.logicalRange === null
          ? defaultWidth / defaultBarsInView
          : drawn.width / (drawn.logicalRange.to - drawn.logicalRange.from);
      // The width of the time scale on a frame: the spacing of the bars and the right edge stay.
      const resize = (width: number) => {
        const before = spacing();
        drawn.width = width;
        if (drawn.logicalRange !== null) {
          drawn.logicalRange = {
            from: drawn.logicalRange.to - width / before,
            to: drawn.logicalRange.to,
          };
        }
      };
      const applyWaiting = () => {
        frame = null;
        const applied = waiting;
        waiting = [];
        if (removed) {
          return;
        }

        if (widthOnFrame !== null) {
          resize(widthOnFrame);
          widthOnFrame = null;
        }

        applied.forEach((item) => {
          if ('range' in item) {
            drawn.logicalRange = item.range;
            return;
          }

          const base = baseOf(points());
          if (base !== null) {
            const to = base + item.offset;
            drawn.logicalRange = { from: to - drawn.width / spacing(), to };
          }
        });
      };
      const wait = (item: Waiting) => {
        waiting = 'range' in item ? [item] : [...waiting, item];
        frame ??= requestAnimationFrame(applyWaiting);
      };
      // A new price grows or shrinks the price scale: the library lays the chart out again on the next frame, before it
      // applies what waits, and the time scale gets the width left.
      drawn.resize = (width: number) => {
        widthOnFrame = width;
        frame ??= requestAnimationFrame(applyWaiting);
      };
      const rows = new Map<object, { time: number; empty: boolean }[]>();
      const points = () =>
        [...new Set([...rows.values()].flat().map((point) => point.time))].sort((a, b) => a - b);
      const baseOf = (at: readonly number[]) => {
        const filled = [...rows.values()].flat().filter((point) => !point.empty);
        return filled.length === 0
          ? null
          : at.indexOf(Math.max(...filled.map((point) => point.time)));
      };
      const change = (apply: () => void) => {
        const before = points();
        const oldBase = baseOf(before);
        apply();
        const after = points();
        const newBase = baseOf(after);
        const range = drawn.logicalRange;
        if (newBase === null) {
          return;
        }

        if (range === null || oldBase === null) {
          const to = newBase + (drawn.rightOffset ?? 0);
          drawn.logicalRange = range ?? { from: to - defaultBarsInView, to };
          return;
        }

        let offset = range.to - oldBase;
        const leftShift = before.length > 0 && after[0]! < before[0]!;
        const added = after.length !== before.length;
        const lastInView = range.from <= oldBase && oldBase <= range.to;
        if (newBase > oldBase && !leftShift && (!lastInView || !added)) {
          offset -= newBase - oldBase;
        }

        drawn.logicalRange = {
          from: newBase + offset - (range.to - range.from),
          to: newBase + offset,
        };
      };
      const rowOf = (data: readonly unknown[]) =>
        data.map((item) => {
          const point = item as { time: number; value?: number; close?: number };
          return {
            time: point.time,
            empty: point.value === undefined && point.close === undefined,
          };
        });
      // The panes of the chart from the top, with the stretch each was given (task 19.14) and the name written on it. A
      // panel is added and taken off as the library does (change redesign-pair-page, task 2.4): a pane by `addPane` or by
      // a series given the index past the last pane, and `removePane` takes the pane off with its series.
      const paneList: FakePane[] = [];
      let lastTitle: { title: string; after: number } | null = null;
      const series = new Set<{
        self: object | null;
        pane: FakePane;
        key: string;
        lines: unknown[];
      }>();
      const paneOf = (pane: FakePane) =>
        guarded(
          {
            // The pane behind the pane given out: the chart gives it out wrapped once more.
            fake: pane,
            paneIndex: () => paneList.indexOf(pane),
            setHeight: vi.fn(),
            setStretchFactor: vi.fn((factor: number) => {
              pane.factor = factor;
              syncPanes(paneList);
            }),
            getHTMLElement: () => null,
          },
          isRemoved,
        );
      const addPane = () => {
        const pane: FakePane = {
          name: null,
          label: undefined,
          factor: undefined,
          api: null,
          keep: false,
        };
        pane.api = paneOf(pane);
        paneList.push(pane);
        syncPanes(paneList);
        return pane;
      };
      addPane().name = 'candles';
      const chart = {
        addSeries: vi.fn(
          (
            type: string,
            options?: {
              title?: string;
              color?: string;
              crosshairMarkerVisible?: boolean;
              visible?: boolean;
            },
            pane?: number,
          ) => {
            // A series of a panel under the candles is kept by the name of its pane, the others by their type.
            while (pane !== undefined && pane >= paneList.length) {
              addPane();
            }

            const target = paneList[pane ?? 0]!;
            const onPane = target === paneList[0] ? null : target;
            // A line with a title is a technical indicator (change redesign-pair-page): over the candles kept by its title,
            // in a panel by the name of the panel and its title.
            // A line over the candles without a title, made after a titled one, is kept by that title and its number: the
            // edges of a band.
            const paneName = onPane === null ? null : (onPane.name ?? paneNames[pane!]!);
            const titled = options?.title !== undefined;
            if (paneName === null && titled) {
              lastTitle = { title: options.title!, after: 0 };
            }

            const named =
              paneName === null
                ? titled
                  ? options.title!
                  : type === 'Line' &&
                      lastTitle !== null &&
                      options?.crosshairMarkerVisible !== false
                    ? `${lastTitle.title}:${(lastTitle.after += 1)}`
                    : type
                : titled
                  ? `${paneName}:${options.title}`
                  : paneName;
            // Two series of the same name, as two copies of «SMA 20», are kept apart: the second by «#2».
            let key = named;
            for (let copy = 2; [...series].some((other) => other.key === key); copy += 1) {
              key = `${named}#${copy}`;
            }
            // A series not shown holds the empty points of the time scale after the last candle (task 20.2).
            if (options?.visible === false) {
              const slots = {
                self: null as object | null,
                segment: null,
                setData: vi.fn((data: { time: number }[]) => {
                  change(() => rows.set(slots, rowOf(data)));
                  drawn.slots = data;
                }),
              };
              slots.self = slots;
              series.add({ self: slots, pane: target, key: 'slots', lines: [] });
              return slots;
            }

            // A line without the marker of the crosshair is a line of an open idea: kept apart from the series of the panels;
            // its title is that of the labels written at its end (task 19.14).
            const segment =
              options?.crosshairMarkerVisible === false
                ? {
                    title: options.title ?? '',
                    color: options.color,
                    data: [] as unknown[],
                    labels: [] as { text: string; price: number; time: number; kind: string }[],
                  }
                : null;
            if (segment !== null) {
              drawn.segments.push(segment);
            } else {
              drawn.seriesOptions[key] = { ...drawn.seriesOptions[key], ...options };
            }

            const priceLines: unknown[] = [];
            const made = {
              // The series itself, not the guarded proxy the chart gives: what the time scale keeps its points by.
              self: null as object | null,
              segment,
              // The chart of the series: marks created on it are removed with it.
              owner: { isRemoved },
              setData: vi.fn((data: unknown[]) => {
                change(() => rows.set(made, rowOf(data)));
                if (segment !== null) {
                  segment.data = data;
                  return;
                }

                drawn.series[key] = data;
                drawn.given[key] = (drawn.given[key] ?? 0) + 1;
                // The candles of the chart are those over the first pane: «OI свечами» stands in a panel of its own.
                if (type === 'Candlestick' && onPane === null) {
                  drawn.candles = data;
                  drawn.setData += 1;
                }
              }),
              update: vi.fn((bar: { time: number }) => {
                if (type === 'Candlestick' && onPane === null) {
                  drawn.updates.push(bar);
                } else {
                  drawn.series[key] = [
                    ...(drawn.series[key] ?? []).filter(
                      (point) => (point as { time: number }).time !== bar.time,
                    ),
                    bar,
                  ];
                }

                change(() => {
                  const row = rows.get(made) ?? [];
                  rows.set(made, [
                    ...row.filter((point) => point.time !== bar.time),
                    ...rowOf([bar]),
                  ]);
                });
              }),
              createPriceLine: vi.fn((line: { price: number; title?: string }) => {
                drawn.lines.push(line);
                priceLines.push(line);
                return line;
              }),
              removePriceLine: vi.fn((line: unknown) => {
                drawn.lines = drawn.lines.filter((candidate) => candidate !== line);
              }),
              priceScale: () => ({
                applyOptions: vi.fn((next: { scaleMargins?: unknown }) => {
                  drawn.scaleMargins[key] = next.scaleMargins;
                }),
              }),
              applyOptions: vi.fn((next: Record<string, unknown>) => {
                if (segment === null) {
                  drawn.seriesOptions[key] = { ...drawn.seriesOptions[key], ...next };
                }
              }),
              attachPrimitive: vi.fn(
                (primitive: {
                  title?: string;
                  labels?: { text: string; price: number; time: number; kind: string }[];
                }) => {
                  if (segment !== null) {
                    segment.title = primitive.title ?? segment.title;
                    segment.labels = primitive.labels ?? [];
                    return;
                  }

                  drawn.primitives[key] = primitive;
                },
              ),
              detachPrimitive: vi.fn(() => {
                if (segment !== null) {
                  segment.labels = [];
                }
              }),
            };
            made.self = made;
            series.add({ self: made, pane: target, key, lines: priceLines });
            drawn.liveSeries = series.size;
            return made;
          },
        ),
        // The series given is the guarded proxy: its points are kept by the series itself (task 22.1).
        // Like the library: the series leaves the time scale, the data and its pane; a pane left empty goes with it unless
        // it was made to be kept empty (change redesign-pair-page).
        removeSeries: vi.fn((given: { self?: object | null; segment: unknown }) => {
          const self = given.self ?? given;
          const item = [...series].find((candidate) => candidate.self === self);
          // Like the library (`Series not found`): a series the chart does not have is an error.
          if (item === undefined) {
            throw new Error('Assertion failed: Series not found');
          }

          change(() => rows.delete(self));
          drawn.segments = drawn.segments.filter((candidate) => candidate !== given.segment);
          if (drawn.segments.length === 0) {
            drawn.segmentMarkers = [];
          }

          series.delete(item);
          drawn.liveSeries = series.size;
          // Its price lines go with it.
          drawn.lines = drawn.lines.filter((line) => !item.lines.includes(line));
          if (given.segment === null) {
            drawn.removedSeries.push(item.key);
            delete drawn.series[item.key];
            delete drawn.seriesOptions[item.key];
            delete drawn.scaleMargins[item.key];
            delete drawn.primitives[item.key];
          }

          // A pane left empty goes, the first too, unless it was made to be kept or it is the only one.
          const empty = ![...series].some((other) => other.pane === item.pane);
          if (empty && !item.pane.keep && paneList.length > 1) {
            paneList.splice(paneList.indexOf(item.pane), 1);
            syncPanes(paneList);
          }
        }),
        panes: () => paneList.map((pane) => pane.api!),
        addPane: vi.fn((keep?: boolean) => {
          const pane = addPane();
          pane.keep = keep === true;
          return pane.api!;
        }),
        removePane: vi.fn((index: number) => {
          // Like the library: the only pane stays, an index out of the list is an error.
          if (paneList.length === 1) {
            return;
          }

          if (paneList[index] === undefined) {
            throw new Error('Assertion failed: Invalid pane index');
          }

          // Like the library (`_internal_removePane`): the pane is cut out of the list, its series stay on the chart.
          paneList.splice(index, 1);
          syncPanes(paneList);
        }),
        remove: vi.fn(() => {
          removed = true;
          if (frame !== null) {
            cancelAnimationFrame(frame);
          }
        }),
        subscribeClick: vi.fn(
          (handler: (param: { time?: number; hoveredObjectId?: unknown }) => void) => {
            drawn.click = handler;
          },
        ),
        unsubscribeClick: vi.fn(() => {
          drawn.click = null;
        }),
        // The moves of the cursor (change add-pair-order-book): the card of a wall.
        subscribeCrosshairMove: vi.fn(
          (handler: (param: { point?: { x: number; y: number } }) => void) => {
            drawn.move = handler;
          },
        ),
        unsubscribeCrosshairMove: vi.fn(() => {
          drawn.move = null;
        }),
        timeScale: () => ({
          applyOptions: vi.fn((next: { rightOffset?: number }) => {
            if (next.rightOffset !== undefined) {
              drawn.rightOffset = next.rightOffset;
              wait({ offset: next.rightOffset });
            }
          }),
          scrollToPosition: vi.fn((position: number) => {
            wait({ offset: position });
          }),
          // How far the right edge of the range is from the base, in bars: the offset while it stands at the edge.
          scrollPosition: vi.fn(() => {
            const base = baseOf(points());
            return drawn.logicalRange === null || base === null
              ? (drawn.rightOffset ?? 0)
              : drawn.logicalRange.to - base;
          }),
          timeToIndex: vi.fn((time: number, findNearest?: boolean) => {
            const at = points();
            const index = at.indexOf(time);
            if (index >= 0 || findNearest !== true || at.length === 0) {
              return index >= 0 ? index : null;
            }

            const after = at.findIndex((point) => point > time);
            return after < 0 ? at.length - 1 : after;
          }),
          options: () => ({ barSpacing: spacing() }),
          fitContent: vi.fn(() => {
            drawn.view = 'content';
          }),
          setVisibleRange: vi.fn((range: { from: number; to: number }) => {
            drawn.range = range;
            drawn.view = 'range';
          }),
          getVisibleLogicalRange: vi.fn(() => drawn.logicalRange),
          // The times of the first and the last point in the logical range, as the chart gives them (change
          // add-pair-order-book, third review M): the points of every series, the live candle among them.
          getVisibleRange: vi.fn(() => {
            const at = points();
            const range = drawn.logicalRange;
            if (range === null || at.length === 0) {
              return null;
            }

            const from = at[Math.min(at.length - 1, Math.max(0, Math.ceil(range.from)))]!;
            const to = at[Math.min(at.length - 1, Math.max(0, Math.floor(range.to)))]!;
            return { from, to };
          }),
          setVisibleLogicalRange: vi.fn((range: { from: number; to: number }) => {
            wait({ range });
          }),
          subscribeVisibleLogicalRangeChange: vi.fn(
            (handler: (range: { from: number; to: number } | null) => void) => {
              drawn.rangeChange = handler;
            },
          ),
          unsubscribeVisibleLogicalRangeChange: vi.fn(() => {
            drawn.rangeChange = null;
          }),
        }),
      };
      return guarded(chart, isRemoved);
    }),
    // The names written on the panes, kept on the pane: the first name gives the pane the name its series are kept by.
    createTextWatermark: vi.fn(
      (api: { fake: FakePane }, options: { lines?: { text: string }[] }) => {
        const pane = api.fake;
        const write = (next: { lines?: { text: string }[] }) => {
          // The lines of a name written on a pane, one under another; none is no name.
          const lines = (next.lines ?? []).map((line) => line.text);
          pane.label = lines.length === 0 ? undefined : lines.join('\n');
          pane.name ??= pane.label === undefined ? null : panelNameOf(pane.label);
          syncPanes(null);
        };
        write(options);
        return { applyOptions: vi.fn(write), detach: vi.fn() };
      },
    ),
    createSeriesMarkers: vi.fn(
      (
        series: { segment?: unknown; owner?: { isRemoved: () => boolean } },
        initial: unknown[] = [],
      ) => {
        const removed = series.owner?.isRemoved ?? (() => false);
        if (removed()) {
          throw new Error(
            'Value is undefined: createSeriesMarkers on a series of a removed chart.',
          );
        }

        const onSegment = series.segment !== null && series.segment !== undefined;
        if (onSegment) {
          drawn.segmentMarkers = [...drawn.segmentMarkers, ...initial];
        }

        return guarded(
          {
            setMarkers: vi.fn((markers: unknown[]) => {
              if (onSegment) {
                drawn.segmentMarkers = markers;
                return;
              }

              drawn.markers = markers;
            }),
          },
          removed,
        );
      },
    ),
  };
});
