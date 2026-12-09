import {
  createTextWatermark,
  HistogramSeries,
  type IChartApi,
  type IPaneApi,
  type ISeriesApi,
  type ITextWatermarkPluginApi,
  LineSeries,
  type Time,
  type UTCTimestamp,
} from 'lightweight-charts';

import type { ChartCandle, ChartPoint, LiveCandle } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';

import type { SetItem } from './indicators/catalog';
import { entryOf } from './indicators/registry';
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

/**
 * The panels under the candles of the chart of a pair (change redesign-pair-page, design.md, decision 7): made and taken
 * off by the set of indicators on a chart that stays, each with its name and last value in its top left corner.
 */

/** A rate of funding at or above this share, by its size, is lit in the panel (spec «OI и фандинг под графиком»). */
export const highPayment = 0.0003;

/** The color of the open interest: the token `run` of the theme. */
const interestColor = '#7AA7FF';

/** The color of the CVD: the token `warn` of the theme. */
const cvdColor = chartColors.event;

/** What the panels are drawn from: the candles, the open interest in USDT and the payments of funding. */
export interface PanelData {
  readonly candles: readonly ChartCandle[];
  readonly interest: readonly ChartPoint[];
  readonly funding: readonly ChartPoint[];
}

type Point = { time: UTCTimestamp; value: number; color?: string };

interface PanelKind {
  readonly source: keyof PanelData;
  readonly add: (chart: IChartApi, pane: number) => ISeriesApi<'Histogram'> | ISeriesApi<'Line'>;
  readonly points: (data: PanelData) => Point[];
  readonly value: (value: number) => string;
}

const seconds = (ms: number | string) => (Number(ms) / 1000) as UTCTimestamp;

const histogram =
  (formatter: (value: number) => string, minMove?: number) => (chart: IChartApi, pane: number) =>
    chart.addSeries(
      HistogramSeries,
      {
        priceFormat: { type: 'custom', formatter, ...(minMove !== undefined ? { minMove } : {}) },
        priceLineVisible: false,
      },
      pane,
    );

const line =
  (color: string, formatter: (value: number) => string) => (chart: IChartApi, pane: number) =>
    chart.addSeries(
      LineSeries,
      { color, lineWidth: 2, priceFormat: { type: 'custom', formatter } },
      pane,
    );

/** The panels of the data of a pair there are now, by the id of the indicator in the registry. */
const kinds: Readonly<Record<string, PanelKind>> = {
  volume: {
    source: 'candles',
    add: histogram(scaleVolume),
    points: (data) => data.candles.map(volumeBar),
    value: scaleVolume,
  },
  delta: {
    source: 'candles',
    add: histogram(scaleVolume),
    points: (data) => deltaBars(data.candles),
    value: scaleVolume,
  },
  cvd: {
    source: 'candles',
    add: line(cvdColor, scaleVolume),
    points: (data) => cvdLine(data.candles),
    value: scaleVolume,
  },
  interest: {
    source: 'interest',
    add: line(interestColor, scaleAmount),
    points: (data) =>
      data.interest.map((point) => ({ time: seconds(point.time), value: Number(point.value) })),
    value: scaleAmount,
  },
  funding: {
    source: 'funding',
    add: histogram(scaleRate, 0.000001),
    points: (data) =>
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
    value: scaleRate,
  },
};

/** The indicators of the set the chart draws as panels now: those with a panel of their data. */
export function panelsOf(set: readonly SetItem[]): SetItem[] {
  return set.filter((item) => kinds[item.id] !== undefined);
}

/** The name of a panel: that of its indicator in the registry. */
export function panelName(item: SetItem): string {
  return entryOf(item.id)?.name ?? item.id;
}

/** A panel drawn: its pane, its series, the name written on it, and the data it was last given. */
export interface MadePanel {
  readonly key: string;
  readonly item: SetItem;
  readonly pane: IPaneApi<Time>;
  readonly series: ISeriesApi<'Histogram'> | ISeriesApi<'Line'>;
  readonly label: ITextWatermarkPluginApi<Time>;
  given: unknown;
}

/** Writes the name of the panel with the last value of `points` in its corner. */
function writeLabel(panel: MadePanel, points: readonly Point[]): void {
  const last = points.at(-1);
  const name = panelName(panel.item);
  panel.label.applyOptions({
    lines: [
      {
        text: last === undefined ? name : `${name} · ${kinds[panel.item.id]!.value(last.value)}`,
        color: chartColors.text,
        fontSize: 11,
      },
    ],
  });
}

/**
 * The panels of `set` on the chart, in its order under the candles: those drawn in the same order stay, the others are
 * taken off with their panes and made again after them. The candles keep their stretch (`share` for a share of MOEX).
 */
export function syncPanels(
  chart: IChartApi,
  made: readonly MadePanel[],
  set: readonly SetItem[],
  share: boolean,
): MadePanel[] {
  const wanted = panelsOf(set);
  let kept = 0;
  while (kept < made.length && kept < wanted.length && made[kept]!.key === wanted[kept]!.key) {
    kept += 1;
  }

  made
    .slice(kept)
    .reverse()
    .forEach((panel) => {
      // `removePane` only cuts the pane out of the list: its series would stay on the chart, in its data and in the
      // events of the mouse. The series goes first; the pane, kept while empty, after it.
      chart.removeSeries(panel.series);
      chart.removePane(panel.pane.paneIndex());
    });
  const panels = made.slice(0, kept);
  wanted.slice(kept).forEach((item) => {
    // The pane is kept while empty: its name is written on it before its series comes.
    const pane = chart.addPane(true);
    const label = createTextWatermark(pane, {
      horzAlign: 'left',
      vertAlign: 'top',
      lines: [{ text: panelName(item), color: chartColors.text, fontSize: 11 }],
    });
    const series = kinds[item.id]!.add(chart, pane.paneIndex());
    series.priceScale().applyOptions({ scaleMargins: panelMargins });
    pane.setStretchFactor(paneStretch.panel);
    panels.push({ key: item.key, item, pane, series, label, given: null });
  });
  chart.panes()[0]?.setStretchFactor(share ? paneStretch.shareCandles : paneStretch.candles);
  return panels;
}

/** Gives every panel its data when its source changed since it was last given. */
export function givePanels(panels: readonly MadePanel[], data: PanelData): void {
  panels.forEach((panel) => {
    const kind = kinds[panel.item.id]!;
    const source = data[kind.source];
    if (panel.given === source) {
      return;
    }

    const points = kind.points(data);
    panel.series.setData(points);
    panel.given = source;
    writeLabel(panel, points);
  });
}

/**
 * The live candle on the panels of the volume, in its place without giving the others again: it tells no buy volume, so
 * its bar of the buys less the sells and its CVD come when it closes.
 */
export function liveOnPanels(panels: readonly MadePanel[], live: LiveCandle): void {
  panels
    .filter((panel) => panel.item.id === 'volume')
    .forEach((panel) => {
      const bar = volumeBar(live);
      panel.series.update(bar);
      writeLabel(panel, [bar]);
    });
}
