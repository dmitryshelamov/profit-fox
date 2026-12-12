import {
  type AutoscaleInfoProvider,
  HistogramSeries,
  type IChartApi,
  type ISeriesApi,
  LineSeries,
  LineStyle,
  type SeriesType,
  type UTCTimestamp,
} from 'lightweight-charts';

import type {
  BookCandle,
  ChartCandle,
  ChartPoint,
  ChartWall,
  LiquidationCandle,
  LiveCandle,
  MapColumn,
} from '@/api/market';

/**
 * A point of the open interest in USDT on a candle: its close as `value`, and with the candles of open interest its open,
 * high and low (change redesign-pair-page, spec pair-indicators «OI свечами»).
 */
export interface InterestPoint extends ChartPoint {
  readonly open?: number | string;
  readonly high?: number | string;
  readonly low?: number | string;
}
import { chartColors } from '@/preview/CandleChart';

/**
 * How an indicator of the set is drawn on the chart of a pair (change redesign-pair-page, design.md, decisions 7 and 8):
 * its series, the points of each from the data of the chart, its last value and how the live candle reaches it.
 */

/** A point of the predicted funding rate: whether a payment fell in its candle (spec «Прогнозная ставка фандинга»). */
export type RatePoint = ChartPoint & { readonly payment?: boolean };

/** What the indicators are drawn from: the candles, the live one, the open interest in USDT and the payments. */
export interface ChartData {
  readonly candles: readonly ChartCandle[];
  readonly live: LiveCandle | null;
  readonly interest: readonly InterestPoint[];
  readonly funding: readonly ChartPoint[];
  /** The share of longs of the accounts, a fraction, one point a candle (change redesign-pair-page). */
  readonly longShort: readonly ChartPoint[];
  /** The liquidations of longs and shorts of the candles in USDT (change redesign-pair-page). */
  readonly liquidations: readonly LiquidationCandle[];
  /**
   * The predicted funding rate of the candles, fractions, one point a candle, those a payment fell in marked (change
   * redesign-pair-page).
   */
  readonly fundingRate: readonly RatePoint[];
  /** The book of the candles: a row a candle with minutes of the book (change add-pair-order-book). */
  readonly orderBook: readonly BookCandle[];
  /** The walls of the chart, the threshold of the pair and whether the cancelled ones are hidden (change add-pair-order-book). */
  readonly walls: ChartWalls;
  /** The map of the book behind the candles (change add-pair-order-book). */
  readonly bookMap: ChartBookMap;
  /**
   * The open times in milliseconds of the first and the last candle on the screen, null before the chart told them (second
   * review, finding K): the words of a panel that speak of the screen count these candles.
   */
  readonly visible?: { readonly from: number; readonly to: number } | null;
  readonly timeframe: string;
}

/**
 * A point of a series: its time in seconds, its value and, for some, its color. A point without a value is empty: the
 * line breaks there.
 */
export interface SeriesPoint {
  readonly time: UTCTimestamp;
  readonly value?: number;
  readonly color?: string;
  /** The prices of a candle: the candles of open interest (change redesign-pair-page). */
  readonly open?: number;
  readonly high?: number;
  readonly low?: number;
  readonly close?: number;
}

/** The series of an indicator drawn, and what it does with its points besides giving them to its series. */
export interface Made {
  readonly series: readonly ISeriesApi<SeriesType>[];
  readonly give?: (points: readonly (readonly SeriesPoint[])[], data: ChartData) => void;
  /** What the drawing has under a point of the chart, for a card (change add-pair-order-book): a wall. */
  readonly hit?: (x: number, y: number) => ChartWall | null;
}

/** The map of the book behind the candles (change add-pair-order-book, spec pair-indicators «Карта стакана на графике»). */
export interface ChartBookMap {
  readonly step: number;
  readonly keptDays: number;
  readonly timeframe: string;
  readonly columns: readonly MapColumn[];
}

/** The walls drawn over the candles (change add-pair-order-book, spec pair-indicators «Стены стакана на графике»). */
export interface ChartWalls {
  readonly threshold: number | null;
  readonly items: readonly ChartWall[];
  readonly hideCancelled: boolean;
}

export interface Drawing {
  /** What its points are counted from: they are given again when it changes. */
  readonly source:
    | 'candles'
    | 'interest'
    | 'funding'
    | 'longShort'
    | 'liquidations'
    | 'fundingRate'
    | 'orderBook'
    | 'walls'
    | 'bookMap';
  /**
   * How the live candle reaches it: `volume`, the bar of the volume put in place; `last`, the indicator counted again
   * with it and the last point of every series put in place. Without it the indicator waits for the candle to close.
   */
  readonly live?: 'volume' | 'last';
  /** How many points at the end the live candle may change: the last one unless given. */
  readonly liveTail?: number;
  /**
   * Whether it has points past the last candle, on slots a timeframe apart: a live candle that comes after a break — a
   * share after the night — moves them all, so the indicator is given whole on its first tick.
   */
  readonly ahead?: boolean;
  /**
   * Makes its series on the pane, those over the candles on the first; `title` is its name with its parameters, `key`
   * that of its copy on the chart.
   */
  readonly make: (
    chart: IChartApi,
    pane: number,
    title: string,
    key: string,
    params: Readonly<Record<string, number>>,
  ) => Made;
  /** The points of every series, in the order of the series. */
  readonly points: (data: ChartData, params: Readonly<Record<string, number>>) => SeriesPoint[][];
  /** Which series tells the last value written in the corner of a panel; the first when not given. */
  readonly valueSeries?: number;
  /**
   * The words written after the name in the corner of a panel from the data of the chart, in place of the last value of one
   * series: the liquidations write the longs and the shorts of the last candle of the chart. Undefined writes the name
   * alone.
   */
  readonly caption?: (
    data: ChartData,
    params: Readonly<Record<string, number>>,
  ) => string | undefined;
  readonly format: (value: number) => string;
}

export const seconds = (ms: number | string) => (Number(ms) / 1000) as UTCTimestamp;

/** A line of an indicator: a title over the candles shows on the scale with its last value. */
export function line(
  chart: IChartApi,
  pane: number,
  options: {
    readonly color: string;
    readonly format: (value: number) => string;
    readonly title?: string;
    readonly width?: 1 | 2;
    readonly lastValue?: boolean;
    readonly levels?: readonly number[];
    /** The step of the prices of the scale: a millionth for the rates of funding, whose labels a cent would hide. */
    readonly minMove?: number;
  },
): ISeriesApi<'Line'> {
  const levels = options.levels ?? [];
  const series = chart.addSeries(
    LineSeries,
    {
      color: options.color,
      lineWidth: options.width ?? 1,
      priceLineVisible: false,
      lastValueVisible: options.lastValue ?? true,
      priceFormat: {
        type: 'custom',
        formatter: options.format,
        ...(options.minMove !== undefined ? { minMove: options.minMove } : {}),
      },
      ...(options.title !== undefined ? { title: options.title } : {}),
      // The library scales a pane by the data of its series, not by its price lines: the levels are kept in the range.
      ...(levels.length > 0 ? { autoscaleInfoProvider: withLevels(levels) } : {}),
    },
    pane,
  );
  // The marks of the levels of an oscillator: 30 and 70 of RSI, 20 and 80 of Stochastic.
  levels.forEach((price) =>
    series.createPriceLine({
      price,
      color: chartColors.text,
      lineWidth: 1,
      lineStyle: LineStyle.Dashed,
      axisLabelVisible: false,
      title: '',
    }),
  );
  return series;
}

/** The range of prices of a scale widened to hold the levels of an oscillator. */
export function withLevels(levels: readonly number[]): AutoscaleInfoProvider {
  const low = Math.min(...levels);
  const high = Math.max(...levels);
  return (original) => {
    const info = original();
    const range = info?.priceRange ?? null;
    return {
      ...(info ?? {}),
      priceRange:
        range === null
          ? { minValue: low, maxValue: high }
          : { minValue: Math.min(range.minValue, low), maxValue: Math.max(range.maxValue, high) },
    };
  };
}

/** Bars of an indicator; each point carries its color. */
export function histogram(
  chart: IChartApi,
  pane: number,
  format: (value: number) => string,
  minMove?: number,
): ISeriesApi<'Histogram'> {
  return chart.addSeries(
    HistogramSeries,
    {
      priceFormat: {
        type: 'custom',
        formatter: format,
        ...(minMove !== undefined ? { minMove } : {}),
      },
      priceLineVisible: false,
    },
    pane,
  );
}
