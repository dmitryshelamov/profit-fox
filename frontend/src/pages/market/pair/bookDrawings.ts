import { LineSeries } from 'lightweight-charts';

import type { BookCandle } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';

import { type ChartData, type Drawing, line, seconds, type SeriesPoint } from '../chartDrawing';
import { reachText } from './bookFormat';
import { BookMapPrimitive } from './bookMapCells';
import { WallSegmentsPrimitive } from './wallSegments';

/**
 * The four panels of the order book under the candles (change add-pair-order-book, design.md, decision 10; spec
 * pair-indicators «Панели глубины и перевеса стакана», «Панели спреда и проскальзывания», «Панель стакана без данных»):
 * drawn from the rows of the book of the candles, one a candle with minutes. A candle without a row, and a value the row
 * does not have, is an empty point: the line breaks there and stands on no zero.
 */

type Value = number | string | null | undefined;

const known = (value: Value): value is number | string =>
  value !== null && value !== undefined && !Number.isNaN(Number(value));

/** The open time of the last candle of the chart: the live one, or the last closed one without it. */
const lastCandleOf = (data: ChartData) => data.live?.openTime ?? data.candles.at(-1)?.openTime;

/**
 * The rows of the book of the chart on the times of the candles, with an empty row for every candle without one: none past the last
 * candle, the current one coming with the live candle.
 */
function rowsOf(data: ChartData): { readonly time: number; readonly row?: BookCandle }[] {
  const last = lastCandleOf(data);
  const rows = data.orderBook.filter(
    (row) => last === undefined || Number(row.time) <= Number(last),
  );
  if (rows.length === 0) {
    return [];
  }

  const byTime = new Map(rows.map((row) => [Number(row.time), row]));
  const first = Number(rows[0]!.time);
  // The times of the candles only, the live one with them (third review, finding M): a row of the book at a time without a
  // candle would put a point of its own on the time scale and move the candles there.
  const times = new Set([
    ...data.candles.map((candle) => Number(candle.openTime)).filter((time) => time >= first),
    ...(data.live === null ? [] : [Number(data.live.openTime)]),
  ]);
  return [...times]
    .filter((time) => last === undefined || time <= Number(last))
    .sort((left, right) => left - right)
    .map((time) => {
      const row = byTime.get(time);
      return row === undefined ? { time } : { time, row };
    });
}

/** The points of a value of the rows, empty where the row has none. */
function pointsOf(data: ChartData, value: (row: BookCandle) => number | undefined): SeriesPoint[] {
  return rowsOf(data).map(({ time, row }) => {
    const shown = row === undefined ? undefined : value(row);
    return shown === undefined || !Number.isFinite(shown)
      ? { time: seconds(time) }
      : { time: seconds(time), value: shown };
  });
}

/** The bids and the asks of the band of `percent` of a row, each undefined when the book does not reach it. */
function bandOf(row: BookCandle, percent: number): { bid?: number; ask?: number } {
  const band = row.bands.find((item) => Number(item.percent) === percent);
  return {
    ...(known(band?.bid) ? { bid: Number(band.bid) } : {}),
    ...(known(band?.ask) ? { ask: Number(band.ask) } : {}),
  };
}

/** The band of a panel by its parameter: ±1 % by default. */
const percentOf = (params: Readonly<Record<string, number>>) => params.band ?? 1;

/** The rows of the chart that have a value, the last first; those of the candles on the screen when it is told. */
const lastRows = (data: ChartData) =>
  rowsOf(data)
    .filter(
      (item) =>
        data.visible === undefined ||
        data.visible === null ||
        (item.time >= data.visible.from && item.time <= data.visible.to),
    )
    .map((item) => item.row)
    .filter((row): row is BookCandle => row !== undefined)
    .reverse();

/**
 * The words of a panel of a band when no candle has it (scenario «Полоса шире книги»): how far the book is seen, the
 * shorter reach of the last row that tells one. Undefined while some candle has the band.
 */
function reachCaption(data: ChartData, percent: number): string | undefined {
  const rows = lastRows(data);
  if (rows.length === 0 || rows.some((row) => Object.keys(bandOf(row, percent)).length === 2)) {
    return undefined;
  }

  const reaches = rows
    .flatMap((row) => [row.bidReach, row.askReach])
    .filter(known)
    .map(Number);
  const reach = rows
    .map((row) => [row.bidReach, row.askReach].filter(known).map(Number))
    .find((values) => values.length > 0);
  return reach === undefined || reaches.length === 0
    ? undefined
    : `книга видна до ${reachText(Math.min(...reach))}`;
}

/** Millions with one decimal: `11.5`. */
const millions = (value: number) => (value / 1e6).toFixed(1);

/** An amount of the book on the scale of its panel: millions with one decimal, thousands under a tenth of a million. */
const scaleMoney = (value: number) =>
  Math.abs(value) >= 1e5 ? `${millions(value)} млн` : `${Math.round(value / 1e3)} тыс`;

/** A percent on two significant digits: `0.017 %`, `35 %`. */
const percentText = (value: number) => `${Number(value.toPrecision(2))} %`;

/** A hidden series on the scale of the candles, by their closes: a primitive places its prices only by a series with points. */
function hiddenHolder(chart: Parameters<Drawing['make']>[0], pane: number) {
  return chart.addSeries(
    LineSeries,
    {
      lineVisible: false,
      pointMarkersVisible: false,
      lastValueVisible: false,
      priceLineVisible: false,
      crosshairMarkerRadius: 0,
      priceScaleId: 'right',
    },
    pane,
  );
}

/** The closes of the candles for a hidden holder. */
const closesOf = (data: ChartData): SeriesPoint[][] => [
  data.candles.map((candle) => ({ time: seconds(candle.openTime), value: Number(candle.close) })),
];

export const bookDrawings: Readonly<Record<string, Drawing>> = {
  // The map of the book behind the candles (spec «Карта стакана на графике», design.md, decision 8).
  'book-map': {
    source: 'bookMap',
    make: (chart, pane) => {
      const holder = hiddenHolder(chart, pane);
      const map = new BookMapPrimitive();
      holder.attachPrimitive(map);
      return {
        series: [holder],
        give: (_points, data) =>
          map.setMap(
            data.bookMap,
            data.candles[0] === undefined ? undefined : Number(data.candles[0].openTime),
            data.candles.at(-1) === undefined ? undefined : Number(data.candles.at(-1)!.openTime),
          ),
      };
    },
    points: closesOf,
    format: String,
  },
  // The walls over the candles (spec «Стены стакана на графике», design.md, decision 7): one primitive on a hidden series
  // on the scale of the candles.
  walls: {
    source: 'walls',
    make: (chart, pane) => {
      const holder = hiddenHolder(chart, pane);
      const walls = new WallSegmentsPrimitive();
      holder.attachPrimitive(walls);
      return {
        series: [holder],
        give: (_points, data) => walls.setWalls(data.walls),
        hit: (x, y) => walls.at(x, y),
      };
    },
    points: closesOf,
    format: String,
  },
  // The bids green and the asks red of the band, in dollars (scenario «Подпись глубины»).
  'book-depth': {
    source: 'orderBook',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, { color: chartColors.up, format: scaleMoney, width: 2 }),
        line(chart, pane, { color: chartColors.down, format: scaleMoney, width: 2 }),
      ],
    }),
    points: (data, params) => [
      pointsOf(data, (row) => bandOf(row, percentOf(params)).bid),
      pointsOf(data, (row) => bandOf(row, percentOf(params)).ask),
    ],
    format: scaleMoney,
    caption: (data, params) => {
      const percent = percentOf(params);
      const reach = reachCaption(data, percent);
      if (reach !== undefined) {
        return reach;
      }

      const row = lastRows(data).find((item) => Object.keys(bandOf(item, percent)).length === 2);
      const band = row === undefined ? undefined : bandOf(row, percent);
      return band?.bid === undefined || band.ask === undefined
        ? undefined
        : `${millions(band.bid)} / ${millions(band.ask)} млн $`;
    },
  },
  // The share of the bids in the band, in percent, with the mark of 50 (scenario «Перевес продаж»).
  'book-imbalance': {
    source: 'orderBook',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, {
          color: chartColors.event,
          format: percentText,
          width: 2,
          levels: [50],
        }),
      ],
    }),
    points: (data, params) => [
      pointsOf(data, (row) => {
        const { bid, ask } = bandOf(row, percentOf(params));
        return bid === undefined || ask === undefined || bid + ask <= 0
          ? undefined
          : (bid / (bid + ask)) * 100;
      }),
    ],
    format: percentText,
    caption: (data, params) => {
      const percent = percentOf(params);
      const reach = reachCaption(data, percent);
      if (reach !== undefined) {
        return reach;
      }

      const row = lastRows(data).find((item) => Object.keys(bandOf(item, percent)).length === 2);
      const band = row === undefined ? undefined : bandOf(row, percent);
      return band?.bid === undefined || band.ask === undefined || band.bid + band.ask <= 0
        ? undefined
        : `${Math.round((band.bid / (band.bid + band.ask)) * 100)} %`;
    },
  },
  // The spread of the book in percent (scenario «Подпись спреда»).
  'book-spread': {
    source: 'orderBook',
    live: 'last',
    make: (chart, pane) => ({
      series: [line(chart, pane, { color: chartColors.event, format: percentText, width: 2 })],
    }),
    points: (data) => [
      pointsOf(data, (row) => (known(row.spread) ? Number(row.spread) * 100 : undefined)),
    ],
    format: percentText,
    caption: (data) => {
      const row = lastRows(data).find((item) => known(item.spread));
      return row === undefined ? undefined : percentText(Number(row.spread) * 100);
    },
  },
  // The slippage of a market buy green and of a market sell red of 1000 $, in percent (scenario «Тонкая книга»).
  'book-slippage': {
    source: 'orderBook',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, { color: chartColors.up, format: percentText, width: 2 }),
        line(chart, pane, { color: chartColors.down, format: percentText, width: 2 }),
      ],
    }),
    points: (data) => [
      pointsOf(data, (row) => (known(row.buySlippage) ? Number(row.buySlippage) * 100 : undefined)),
      pointsOf(data, (row) =>
        known(row.sellSlippage) ? Number(row.sellSlippage) * 100 : undefined,
      ),
    ],
    format: percentText,
    caption: (data) => {
      const row = lastRows(data)[0];
      if (row === undefined) {
        return undefined;
      }

      const text = (value: Value) => (known(value) ? percentText(Number(value) * 100) : '—');
      return `покупка ${text(row.buySlippage)} · продажа ${text(row.sellSlippage)}`;
    },
  },
};
