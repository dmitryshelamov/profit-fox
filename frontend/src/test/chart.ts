import { act } from '@testing-library/react';

/**
 * What the fake chart of the tests was given last: the candles, the marks, the shown range, how it was last told what
 * to show — all of its content or a range — and how many times candles were set.
 */
export const drawn = {
  candles: [] as unknown[],
  markers: [] as unknown[],
  range: null as { from: number; to: number } | null,
  view: null as 'content' | 'range' | null,
  setData: 0,
  /** The listener of the clicks; `hoveredObjectId` is the id of the marker under the pointer, as the library tells it. */
  click: null as ((param: { time?: number; hoveredObjectId?: unknown }) => void) | null,
  /** The listener of the moves of the cursor: the card of a wall (change add-pair-order-book). */
  move: null as ((param: { point?: { x: number; y: number } }) => void) | null,
  /** The data of every series by its type, the last given (change add-ideas-and-market). */
  series: {} as Record<string, unknown[]>,
  /** The bars given one at a time to a series of candles: the live candle. */
  updates: [] as unknown[],
  /** The price lines on the series now. */
  lines: [] as { price: number; title?: string }[],
  /**
   * The lines of open ideas on the chart now (task 18.26), with their data and the labels written at their ends (task
   * 19.14).
   */
  segments: [] as {
    title: string;
    color?: string;
    data: unknown[];
    labels: { text: string; price: number; time: number; kind: string }[];
  }[],
  /** The marks of the series of those lines: the term of an idea. */
  segmentMarkers: [] as unknown[],
  /** The listener of the visible logical range of the time scale. */
  rangeChange: null as ((range: { from: number; to: number } | null) => void) | null,
  /** The logical range the chart was last told to show. */
  logicalRange: null as { from: number; to: number } | null,
  /** The options the last chart was created with (task 19.14). */
  options: {} as Record<string, unknown>,
  /** The options of the series of the panels by their type, as given and applied after. */
  seriesOptions: {} as Record<string, Record<string, unknown> | undefined>,
  /** The stretch of each pane of the last chart from the top: the candles, then the panels. */
  paneFactors: [] as number[],
  /** The names written on the panes of the last chart from the top (none on the candles), with their last values. */
  paneLabels: [] as (string | undefined)[],
  /** The room to the right of the last point of the time scale, in bars. */
  rightOffset: null as number | null,
  /** The margins of the price scales of the series by their type. */
  scaleMargins: {} as Record<string, unknown>,
  /** How many times every series was given its data whole, by its name. */
  given: {} as Record<string, number>,
  /** The primitives drawn by the series that are not lines of ideas, by the name of the series: the cloud of Ichimoku. */
  primitives: {} as Record<string, unknown>,
  /** How many series the last chart has now, those of the panes cut out without them included. */
  liveSeries: 0,
  /** The names of the series of the panels the last chart took off by `removeSeries`, in order. */
  removedSeries: [] as string[],
  /** The empty points of the time scale after the last candle, up to the term of the open ideas (task 20.2). */
  slots: [] as { time: number }[],
  /** The width of the time scale of the last chart in pixels (task 22.1). */
  width: 900,
  /**
   * Changes the width of the time scale of the last chart on the next frame, before what waits for it, as a price scale
   * grown or shrunk by a new price does.
   */
  resize: (() => undefined) as (width: number) => void,
};

/** The names the fake chart keeps the series of its panes by: the candles, then the panels under them. */
export const paneNames = ['candles', 'volume', 'delta', 'interest', 'funding'] as const;

/**
 * The name the fake chart keeps the series of a panel by, from the name written on its pane before its value (change
 * redesign-pair-page): the names of the panels of the tests stay those of the panes before the set of indicators.
 */
export function panelNameOf(label: string): string {
  const name = label.split(' · ')[0]!;
  return panelNames[name] ?? name;
}

const panelNames: Record<string, string> = {
  Объём: 'volume',
  'Покупки − продажи': 'delta',
  CVD: 'cvd',
  OI: 'interest',
  'Фандинг, выплаты': 'funding',
  'Лонги, аккаунты': 'longs',
  Ликвидации: 'liquidations',
  'OI свечами': 'interest-candles',
  'Изменение OI': 'interest-change',
  'Прогнозная ставка фандинга': 'funding-rate',
};

/** Forgets what the fake chart was given: the state of one test does not reach the next. */
export function resetDrawn(): void {
  Object.assign(drawn, {
    candles: [],
    markers: [],
    range: null,
    view: null,
    setData: 0,
    click: null,
    move: null,
    series: {},
    updates: [],
    lines: [],
    segments: [],
    segmentMarkers: [],
    rangeChange: null,
    logicalRange: null,
    options: {},
    seriesOptions: {},
    paneFactors: [],
    paneLabels: [],
    rightOffset: null,
    scaleMargins: {},
    given: {},
    primitives: {},
    liveSeries: 0,
    removedSeries: [],
    slots: [],
    width: 900,
    resize: () => undefined,
  });
}

/**
 * Shows `range` as a user who scrolled or zoomed the chart does: once the chart drew what it was given, on a frame after
 * it (task 22.1).
 */
export async function scrollChart(range: { from: number; to: number }): Promise<void> {
  await nextFrame();
  drawn.logicalRange = range;
}

/** Waits for the next animation frame: the fake chart applies the range and the scroll position it was given then. */
export async function nextFrame(): Promise<void> {
  await act(() => new Promise<void>((resolve) => requestAnimationFrame(() => resolve())));
}

/** A click on the fake chart at the candle that opens at `time`, in seconds as the chart counts time. */
export function clickChart(time: number): void {
  if (drawn.click === null) {
    throw new Error('The chart listens to no clicks.');
  }

  drawn.click({ time });
}

/**
 * The range of prices the scale of the series of `key` shows by itself: that of its data, widened by its
 * `autoscaleInfoProvider` as the library asks it.
 */
export function priceRangeOf(key: string): { minValue: number; maxValue: number } | null {
  const values = (drawn.series[key] ?? []).flatMap((point) => {
    const value = (point as { value?: number }).value;
    return value === undefined ? [] : [value];
  });
  const base = () =>
    values.length === 0
      ? null
      : { priceRange: { minValue: Math.min(...values), maxValue: Math.max(...values) } };
  const provider = drawn.seriesOptions[key]?.autoscaleInfoProvider as
    | ((
        original: typeof base,
      ) => { priceRange: { minValue: number; maxValue: number } | null } | null)
    | undefined;
  return (provider === undefined ? base() : provider(base))?.priceRange ?? null;
}
