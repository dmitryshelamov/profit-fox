import {
  CandlestickSeries,
  createTextWatermark,
  type IChartApi,
  type IPaneApi,
  type ISeriesApi,
  type ITextWatermarkPluginApi,
  LineSeries,
  type SeriesType,
  type Time,
} from 'lightweight-charts';

import type { LiveCandle as Live } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';
import { lengthOf } from '@/preview/preview';

import { type ChartData, type Drawing, histogram, line, type Made, seconds } from './chartDrawing';
import { changeText, fundingSumText, liquidationText } from './format';
import type { SetItem } from './indicators/catalog';
import { entryOf, paramsOf, titleOf } from './indicators/registry';
import { bookDrawings } from './pair/bookDrawings';
import {
  cvdLine,
  deltaBars,
  panelMargins,
  paneStretch,
  scaleAmount,
  scaleRate,
  scaleVolume,
  volumeBar,
} from './pairSeries';
import { technicalDrawings } from './technicalDrawings';

export type { ChartData } from './chartDrawing';

/**
 * The indicators of the set on the chart of a pair (change redesign-pair-page, design.md, decisions 7 and 8): the panels
 * under the candles, each with its name, parameters and last value in its top left corner, and the lines over the
 * candles, made and taken off by the set on a chart that stays.
 */

/** A rate of funding at or above this share, by its size, is lit in the panel (spec «OI и фандинг под графиком»). */
export const highPayment = 0.0003;

/** The color of the open interest: the token `run` of the theme. */
const interestColor = '#7AA7FF';

/**
 * The colors of the bars of the liquidations (spec pair-liquidations «Панель «Ликвидации»»): the shorts green, the longs
 * red, and those of a candle with minutes heard not wholly paler — the same color at a third of its strength.
 */
export const liquidationColors = {
  shorts: chartColors.up,
  longs: chartColors.down,
  paleShorts: `${chartColors.up}55`,
  paleLongs: `${chartColors.down}55`,
} as const;

/** The open time of the last candle of the chart: the live one, or the last closed one without it. */
const lastCandleOf = (data: ChartData) => data.live?.openTime ?? data.candles.at(-1)?.openTime;

/**
 * The sums of the last candle of the chart (spec pair-liquidations «Панель «Ликвидации»», review of group 5): `0` for a
 * candle without liquidations, not those of an older candle.
 */
function liquidationCaption(data: ChartData): string | undefined {
  const last = lastCandleOf(data);
  if (last === undefined) {
    return undefined;
  }

  const candle = data.liquidations.find((item) => Number(item.time) === Number(last));
  return `лонги ${liquidationText(candle?.longs ?? 0)} · шорты ${liquidationText(candle?.shorts ?? 0)}`;
}

/** The liquidations of the candles on the chart: none past the live candle, or past the last closed one without it. */
function onCandles(data: ChartData): ChartData['liquidations'] {
  const last = lastCandleOf(data);
  return last === undefined
    ? data.liquidations
    : data.liquidations.filter((candle) => Number(candle.time) <= Number(last));
}

/**
 * An amount of liquidations on the scale of its panel, without the sign of the side (defect 4 of the stand): from a
 * thousand as the open interest, under it the whole number — `7`, not `0.0069 тыс`.
 */
function scaleLiquidation(value: number): string {
  const size = Math.abs(value);
  return Math.round(size) >= 1000 ? scaleAmount(size) : String(Math.round(size));
}

/** A percent with one decimal: the share of longs. */
const percentOne = (value: number) => `${value.toFixed(1)} %`;

/** A change in percent with one decimal and its sign, as the other changes: `+3.6 %`. */
const changeOne = (percent: number) => changeText(percent / 100, 1);

/** The open interest of the chart with the open of its candle: those of «OI свечами». */
const interestCandles = (data: ChartData) =>
  data.interest.filter((point) => point.open != null && Number(point.open) > 0);

/** The panels of the data of a pair (spec pair-indicators «Панели данных пары»), by the id of the indicator. */
const dataDrawings: Readonly<Record<string, Drawing>> = {
  volume: {
    source: 'candles',
    live: 'volume',
    make: (chart, pane) => ({ series: [histogram(chart, pane, scaleVolume)] }),
    points: (data) => [data.candles.map(volumeBar)],
    format: scaleVolume,
  },
  delta: {
    source: 'candles',
    make: (chart, pane) => ({ series: [histogram(chart, pane, scaleVolume)] }),
    points: (data) => [deltaBars(data.candles)],
    format: scaleVolume,
  },
  cvd: {
    source: 'candles',
    make: (chart, pane) => ({
      series: [line(chart, pane, { color: chartColors.event, format: scaleVolume, width: 2 })],
    }),
    points: (data) => [cvdLine(data.candles)],
    format: scaleVolume,
  },
  interest: {
    source: 'interest',
    make: (chart, pane) => ({
      series: [line(chart, pane, { color: interestColor, format: scaleAmount, width: 2 })],
    }),
    points: (data) => [
      data.interest.map((point) => ({ time: seconds(point.time), value: Number(point.value) })),
    ],
    format: scaleAmount,
  },
  // The share of longs of the accounts in percent with the mark of 50 % (spec pair-long-short «Доля лонгов по свечам»).
  longs: {
    source: 'longShort',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, { color: chartColors.event, format: percentOne, width: 2, levels: [50] }),
      ],
    }),
    points: (data) => [
      data.longShort.map((point) => ({
        time: seconds(point.time),
        value: Number(point.value) * 100,
      })),
    ],
    format: percentOne,
  },
  // The liquidations of every candle from zero (spec pair-liquidations «Панель «Ликвидации»»): the shorts up, the longs
  // down; a candle without liquidations has no bar.
  liquidations: {
    source: 'liquidations',
    make: (chart, pane) => ({
      series: [histogram(chart, pane, scaleLiquidation), histogram(chart, pane, scaleLiquidation)],
    }),
    // The bars of the current candle come with the live candle: a bar past the last candle would move the time scale.
    live: 'last',
    points: (data) => {
      const shown = onCandles(data);
      return [
        shown.map((candle) => ({
          time: seconds(candle.time),
          value: Number(candle.shorts),
          color: candle.incomplete ? liquidationColors.paleShorts : liquidationColors.shorts,
        })),
        shown.map((candle) => ({
          time: seconds(candle.time),
          value: -Number(candle.longs),
          color: candle.incomplete ? liquidationColors.paleLongs : liquidationColors.longs,
        })),
      ];
    },
    format: scaleLiquidation,
    caption: liquidationCaption,
  },
  // The open interest as candles in USDT (spec pair-indicators «OI свечами»): a candle with a point inside, none without.
  'interest-candles': {
    source: 'interest',
    make: (chart, pane) => ({
      series: [
        chart.addSeries(
          CandlestickSeries,
          {
            upColor: chartColors.up,
            downColor: chartColors.down,
            borderVisible: false,
            wickUpColor: chartColors.up,
            wickDownColor: chartColors.down,
            priceLineVisible: false,
            priceFormat: { type: 'custom', formatter: scaleAmount },
          },
          pane,
        ),
      ],
    }),
    points: (data) => [
      data.interest.flatMap((point) =>
        point.open == null || point.high == null || point.low == null
          ? []
          : [
              {
                time: seconds(point.time),
                open: Number(point.open),
                high: Number(point.high),
                low: Number(point.low),
                close: Number(point.value),
              },
            ],
      ),
    ],
    format: scaleAmount,
    // The close of the last candle and its change over the candle (mockup 41): «1.14 млрд $ · изменение за свечу +0.4 %».
    caption: (data) => {
      const last = data.interest.at(-1);
      if (last === undefined) {
        return undefined;
      }

      const amount = `${scaleAmount(Number(last.value))} $`;
      return last.open == null || Number(last.open) <= 0
        ? amount
        : `${amount} · изменение за свечу ${changeText(Number(last.value) / Number(last.open) - 1, 1)}`;
    },
  },
  // The change of the open interest in USDT over every candle of OI, its close over its open (spec «Изменение OI»): green
  // up, red down; a candle of the chart without a candle of OI has no bar.
  'interest-change': {
    source: 'interest',
    make: (chart, pane) => ({ series: [histogram(chart, pane, changeOne)] }),
    points: (data) => [
      interestCandles(data).map((point) => {
        const change = (Number(point.value) / Number(point.open) - 1) * 100;
        return {
          time: seconds(point.time),
          value: change,
          color: change < 0 ? chartColors.down : chartColors.up,
        };
      }),
    ],
    format: changeOne,
  },
  // The rate of the next payment, the last point of each candle, with a line at zero (spec pair-indicators «Прогнозная
  // ставка фандинга»); the rate of the current candle comes with the live candle.
  'funding-rate': {
    source: 'fundingRate',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, {
          color: chartColors.event,
          format: scaleRate,
          width: 2,
          levels: [0],
          minMove: 0.000001,
        }),
        // The dots of the payments on the line (spec «Прогнозная ставка фандинга», mockup 41): points without a line.
        chart.addSeries(
          LineSeries,
          {
            // Light dots, as on mockup 41: the text of the theme the chart repeats.
            color: chartColors.exit,
            lineVisible: false,
            pointMarkersVisible: true,
            pointMarkersRadius: 3,
            lastValueVisible: false,
            priceLineVisible: false,
            crosshairMarkerVisible: true,
            priceFormat: { type: 'custom', formatter: scaleRate, minMove: 0.000001 },
          },
          pane,
        ),
      ],
    }),
    points: (data) => {
      const last = lastCandleOf(data);
      const shown = data.fundingRate
        .filter((point) => last === undefined || Number(point.time) <= Number(last))
        .map((point) => ({
          time: seconds(point.time),
          value: Number(point.value),
          payment: point.payment,
        }));
      return [
        shown.map(({ time, value }) => ({ time, value })),
        shown.filter((point) => point.payment === true).map(({ time, value }) => ({ time, value })),
      ];
    },
    format: scaleRate,
    caption: (data) => {
      const last = lastCandleOf(data);
      const shown = data.fundingRate.filter(
        (point) => last === undefined || Number(point.time) <= Number(last),
      );
      const rate = shown.at(-1);
      return rate === undefined ? undefined : `${fundingSumText(rate.value)} · точки — выплаты`;
    },
  },
  funding: {
    source: 'funding',
    make: (chart, pane) => ({ series: [histogram(chart, pane, scaleRate, 0.000001)] }),
    points: (data) => [
      data.funding.map((point) => {
        const rate = Number(point.value);
        return {
          time: seconds(point.time),
          value: rate,
          color:
            Math.abs(rate) >= highPayment
              ? chartColors.selected
              : rate < 0
                ? chartColors.down
                : chartColors.up,
        };
      }),
    ],
    format: scaleRate,
  },
};

const drawingOf = (item: SetItem): Drawing | undefined =>
  dataDrawings[item.id] ?? bookDrawings[item.id] ?? technicalDrawings[item.id];

/** The indicators of the set drawn as panels under the candles, in its order. */
export function panelsOf(set: readonly SetItem[]): SetItem[] {
  return set.filter((item) => drawingOf(item) !== undefined && entryOf(item.id)?.place === 'panel');
}

/** The indicators of the set drawn over the candles. */
export function linesOf(set: readonly SetItem[]): SetItem[] {
  return set.filter((item) => drawingOf(item) !== undefined && entryOf(item.id)?.place === 'chart');
}

/** The name of an indicator on the chart with its parameters. */
export function panelName(item: SetItem): string {
  return titleOf(item);
}

/** What an indicator drawn is: its copy and its parameters. A change of either makes it again. */
const identityOf = (item: SetItem) => `${item.key}|${JSON.stringify(paramsOf(item))}`;

/**
 * An indicator drawn: its series, for a panel its pane and the name written on it, and the data it was last given.
 */
export interface MadePanel {
  readonly key: string;
  readonly identity: string;
  readonly item: SetItem;
  readonly drawing: Drawing;
  readonly pane: IPaneApi<Time> | null;
  readonly made: Made;
  readonly label: ITextWatermarkPluginApi<Time> | null;
  given: unknown;
  /** The live candle the indicator was last given whole for: after a break in the trading (`Drawing.ahead`). */
  wholeFor?: number;
}

/** Writes the name of the panel with the last value of its series in its corner. */
function writeLabel(
  panel: MadePanel,
  points: readonly (readonly { value?: number }[])[],
  data: ChartData,
): void {
  if (panel.label === null) {
    return;
  }

  const last = points[panel.drawing.valueSeries ?? 0]?.findLast(
    (point) => point.value !== undefined,
  );
  const name = panelName(panel.item);
  const value =
    panel.drawing.caption !== undefined
      ? panel.drawing.caption(data, paramsOf(panel.item))
      : last?.value === undefined
        ? undefined
        : panel.drawing.format(last.value);
  panel.label.applyOptions({
    lines: [
      {
        text: value === undefined ? name : `${name} · ${value}`,
        color: chartColors.text,
        fontSize: 11,
      },
    ],
  });
}

function removeSeries(chart: IChartApi, panel: MadePanel): void {
  panel.made.series.forEach((series) => chart.removeSeries(series));
}

function make(chart: IChartApi, item: SetItem, pane: IPaneApi<Time> | null): MadePanel {
  const drawing = drawingOf(item)!;
  const params = paramsOf(item);
  const title = titleOf(item);
  const label =
    pane === null
      ? null
      : createTextWatermark(pane, {
          horzAlign: 'left',
          vertAlign: 'top',
          lines: [{ text: title, color: chartColors.text, fontSize: 11 }],
        });
  const made = drawing.make(chart, pane?.paneIndex() ?? 0, title, item.key, params);
  if (pane !== null) {
    made.series.forEach((series) =>
      series.priceScale().applyOptions({ scaleMargins: panelMargins }),
    );
    pane.setStretchFactor(paneStretch.panel);
  }

  return {
    key: item.key,
    identity: identityOf(item),
    item,
    drawing,
    pane,
    made,
    label,
    given: null,
  };
}

/**
 * The indicators of `set` on the chart. The panels stand under the candles in its order: those drawn in the same order
 * stay, the others are taken off with their panes and made again after them. The lines over the candles not in the set
 * are taken off, those new are made. The candles keep their stretch (`share` for a share of MOEX).
 */
export function syncPanels(
  chart: IChartApi,
  made: readonly MadePanel[],
  set: readonly SetItem[],
  share: boolean,
): MadePanel[] {
  const madePanels = made.filter((panel) => panel.pane !== null);
  const madeLines = made.filter((panel) => panel.pane === null);
  const wantedPanels = panelsOf(set);
  const wantedLines = linesOf(set);

  let kept = 0;
  while (
    kept < madePanels.length &&
    kept < wantedPanels.length &&
    madePanels[kept]!.identity === identityOf(wantedPanels[kept]!)
  ) {
    kept += 1;
  }

  madePanels
    .slice(kept)
    .reverse()
    .forEach((panel) => {
      // `removePane` only cuts the pane out of the list: its series would stay on the chart, in its data and in the
      // events of the mouse. The series go first; the pane, kept while empty, after them.
      removeSeries(chart, panel);
      chart.removePane(panel.pane!.paneIndex());
    });
  const panels = madePanels.slice(0, kept);
  // The pane is kept while empty: its name is written on it before its series come.
  wantedPanels.slice(kept).forEach((item) => panels.push(make(chart, item, chart.addPane(true))));

  const identities = new Set(wantedLines.map(identityOf));
  const lines = madeLines.filter((panel) => {
    if (identities.has(panel.identity)) {
      return true;
    }

    removeSeries(chart, panel);
    return false;
  });
  const drawn = new Set(lines.map((panel) => panel.identity));
  wantedLines
    .filter((item) => !drawn.has(identityOf(item)))
    .forEach((item) => lines.push(make(chart, item, null)));

  chart.panes()[0]?.setStretchFactor(share ? paneStretch.shareCandles : paneStretch.candles);
  writeLegend(chart, wantedLines);
  return [...panels, ...lines];
}

/** The names written in the corner of the candles, by the chart: made with the first line over the candles. */
const legends = new WeakMap<IChartApi, ITextWatermarkPluginApi<Time>>();

/**
 * The names of the lines over the candles with their parameters, one under another in the top left corner of the
 * candles: the lines without a last value write no title on the scale.
 */
function writeLegend(chart: IChartApi, lines: readonly SetItem[]): void {
  const written = lines
    // The pictures of the book have no name in the corner (change add-pair-order-book).
    .filter((item) => entryOf(item.id)?.picture !== true)
    .map((item) => ({
      text: titleOf(item),
      color: chartColors.text,
      fontSize: 11,
    }));
  const legend = legends.get(chart);
  if (legend !== undefined) {
    legend.applyOptions({ lines: written });
    return;
  }

  const pane = chart.panes()[0];
  if (written.length > 0 && pane !== undefined) {
    legends.set(
      chart,
      createTextWatermark(pane, { horzAlign: 'left', vertAlign: 'top', lines: written }),
    );
  }
}

/**
 * Writes again the words of the panels that speak of the candles on the screen, after a scroll (second review, finding
 * K): those with words of their own; the others keep the last value of their series.
 */
export function relabelPanels(panels: readonly MadePanel[], data: ChartData): void {
  panels
    .filter((panel) => panel.drawing.caption !== undefined && panel.label !== null)
    .forEach((panel) => writeLabel(panel, [], data));
}

/** Gives the points to the series of an indicator. */
function give(panel: MadePanel, data: ChartData): void {
  const points = panel.drawing.points(data, paramsOf(panel.item));
  panel.made.series.forEach((series, index) =>
    (series as ISeriesApi<SeriesType>).setData(points[index] ?? []),
  );
  panel.made.give?.(points, data);
  writeLabel(panel, points, data);
}

/** Whether the live candle comes later than a timeframe after the last closed one: a share after the night. */
function afterBreak(data: ChartData): boolean {
  const last = data.candles.at(-1);
  return (
    data.live !== null &&
    last !== undefined &&
    Number(data.live.openTime) > Number(last.openTime) + lengthOf(data.timeframe)
  );
}

/** Gives every indicator its data when its source changed since it was last given. */
export function givePanels(panels: readonly MadePanel[], data: ChartData): void {
  panels.forEach((panel) => {
    const source = data[panel.drawing.source];
    if (panel.given === source) {
      return;
    }

    give(panel, data);
    panel.given = source;
  });
}

/**
 * The live candle on the indicators, without giving the closed candles again (spec pair-indicators «Живая свеча»): the
 * bar of the volume put in place, the technical indicators counted again with it. It tells no buy volume, so its bar of
 * the buys less the sells and its CVD come when it closes.
 */
export function liveOnPanels(panels: readonly MadePanel[], live: Live, data: ChartData): void {
  panels.forEach((panel) => {
    switch (panel.drawing.live) {
      case 'volume': {
        const bar = volumeBar(live);
        panel.made.series[0]!.update(bar);
        writeLabel(panel, [[bar]], data);
        return;
      }
      case 'last': {
        // After a break in the trading the slots past the last candle all move: given whole on the first tick.
        if (
          panel.drawing.ahead === true &&
          afterBreak(data) &&
          panel.wholeFor !== Number(live.openTime)
        ) {
          give(panel, data);
          panel.wholeFor = Number(live.openTime);
          return;
        }

        // The last point of every series in place: the live candle moves only it, Chikou's 26 candles back too.
        const points = panel.drawing.points(data, paramsOf(panel.item));
        panel.made.series.forEach((series, index) => {
          // The points before the last one stand before the last point of the series: put in place as history.
          const tail = (points[index] ?? []).slice(-(panel.drawing.liveTail ?? 1));
          tail.forEach((point, at) => series.update(point, at < tail.length - 1));
        });
        panel.made.give?.(points, data);
        writeLabel(panel, points, data);
        return;
      }
      case undefined:
        return;
    }
  });
}
