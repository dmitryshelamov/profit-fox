import { LineSeries } from 'lightweight-charts';

import { chartColors } from '@/preview/CandleChart';
import { lengthOf } from '@/preview/preview';

import { type Drawing, histogram, line, seconds, type SeriesPoint } from './chartDrawing';
import { cloudPoints, IchimokuCloud } from './ichimokuCloud';
import {
  adx,
  atr,
  type Bar,
  bollinger,
  cci,
  donchian,
  ema,
  ichimoku,
  macd,
  mfi,
  obv,
  parabolicSar,
  roc,
  rsi,
  sma,
  stochastic,
  stochRsi,
  supertrend,
  type Values,
  vwap,
  williamsR,
} from './indicators/technical';
import { barColors, scalePrice, scaleVolume, withLive } from './pairSeries';

/**
 * How the technical indicators are drawn on the chart of a pair (change redesign-pair-page, task 3.4; spec pair-indicators
 * «Технические индикаторы поверх свечей», «Технические индикаторы панелями»): counted by the functions of decision 8
 * from the closed candles and the live one, lines and the cloud over the candles, panels with the levels of RSI and of
 * Stochastic and the bars of MACD.
 */

/** The colors of the copies of SMA and of EMA, the first, the second and the third. */
const smaColors = ['#F5B84A', '#7AA7FF', '#A78BFA'] as const;
const emaColors = ['#4FC3D9', '#F28C28', '#E7E9EE'] as const;

const lineColor = {
  main: '#7AA7FF',
  second: '#F28C28',
  band: '#8C94A3',
  violet: '#A78BFA',
} as const;

/** The color of a step of a line not drawn. */
export const transparent = 'rgba(0, 0, 0, 0)';

/** One decimal: the oscillators from 0 to 100 and their kin. */
const oneDecimal = (value: number) => value.toFixed(1);
const percent = (value: number) => `${value.toFixed(2)} %`;

/** The color of the copy of the key: `sma`, `sma#2`, `sma#3`. */
function copyColor(key: string, colors: readonly string[]): string {
  const copy = Number(key.split('#')[1] ?? 1) - 1;
  return colors[copy % colors.length]!;
}

/** The candles the indicators are counted on, the live one with them: kept while the candles and the live one stay. */
let counted: { candles: unknown; live: unknown; bars: Bar[] } | null = null;
function barsOf(data: Parameters<Drawing['points']>[0]): Bar[] {
  if (counted?.candles === data.candles && counted.live === data.live) {
    return counted.bars;
  }

  const bars = withLive(data.candles, data.live).map((candle) => ({
    time: Number(candle.openTime),
    open: Number(candle.open),
    high: Number(candle.high),
    low: Number(candle.low),
    close: Number(candle.close),
    volume: Number(candle.volume),
  }));
  counted = { candles: data.candles, live: data.live, bars };
  return bars;
}

const closesOf = (bars: readonly Bar[]) => bars.map((bar) => bar.close);

/** The values of the candles as points; a value past the last candle stands on the time of its slot after it. */
function pointsOf(
  values: Values,
  bars: readonly Bar[],
  step = 0,
  color?: (value: number, index: number) => string,
): SeriesPoint[] {
  const last = bars.at(-1)?.time ?? 0;
  return values.flatMap((value, index) => {
    if (value === null) {
      return [];
    }

    const time = index < bars.length ? bars[index]!.time : last + (index - bars.length + 1) * step;
    return [
      {
        time: seconds(time),
        value,
        ...(color !== undefined ? { color: color(value, index) } : {}),
      },
    ];
  });
}

/** An average over the candles: SMA or EMA, up to three copies each in their own colors. */
const average = (
  count: (closes: number[], period: number) => Values,
  colors: readonly string[],
): Drawing => ({
  source: 'candles',
  live: 'last',
  make: (chart, pane, title, key) => ({
    series: [
      line(chart, pane, { color: copyColor(key, colors), format: scalePrice, title, width: 2 }),
    ],
  }),
  points: (data, params) => {
    const bars = barsOf(data);
    return [pointsOf(count(closesOf(bars), params.period!), bars)];
  },
  format: scalePrice,
});

/** A band of three lines over the candles: the middle with the title, the upper and the lower edges. */
const band = (
  count: (
    bars: Bar[],
    params: Readonly<Record<string, number>>,
  ) => { middle: Values; upper: Values; lower: Values },
  color: string,
): Drawing => ({
  source: 'candles',
  live: 'last',
  make: (chart, pane, title) => ({
    series: [
      line(chart, pane, { color, format: scalePrice, title }),
      // The edges without a title: the library writes a title on the scale whether or not the last value is.
      line(chart, pane, { color: lineColor.band, format: scalePrice, lastValue: false }),
      line(chart, pane, { color: lineColor.band, format: scalePrice, lastValue: false }),
    ],
  }),
  points: (data, params) => {
    const bars = barsOf(data);
    const lines = count(bars, params);
    return [pointsOf(lines.middle, bars), pointsOf(lines.upper, bars), pointsOf(lines.lower, bars)];
  },
  format: scalePrice,
});

/** A panel of one line of an indicator of the candles, with the marks of its levels. */
const oscillator = (
  count: (bars: Bar[], params: Readonly<Record<string, number>>) => Values,
  format: (value: number) => string,
  color: string = lineColor.violet,
  levels: readonly number[] = [],
): Drawing => ({
  source: 'candles',
  live: 'last',
  make: (chart, pane) => ({ series: [line(chart, pane, { color, format, levels })] }),
  points: (data, params) => {
    const bars = barsOf(data);
    return [pointsOf(count(bars, params), bars)];
  },
  format,
});

/** A panel of %K and %D with the marks of 20 and 80: Stochastic and Stoch RSI. */
const stochasticPanel = (
  count: (bars: Bar[], params: Readonly<Record<string, number>>) => { k: Values; d: Values },
): Drawing => ({
  source: 'candles',
  live: 'last',
  make: (chart, pane) => ({
    series: [
      line(chart, pane, { color: lineColor.main, format: oneDecimal, levels: [20, 80] }),
      line(chart, pane, { color: lineColor.second, format: oneDecimal, title: '%D' }),
    ],
  }),
  points: (data, params) => {
    const bars = barsOf(data);
    const lines = count(bars, params);
    return [pointsOf(lines.k, bars), pointsOf(lines.d, bars)];
  },
  format: oneDecimal,
});

export const technicalDrawings: Readonly<Record<string, Drawing>> = {
  sma: average(sma, smaColors),
  ema: average(ema, emaColors),
  bollinger: band(
    (bars, params) => bollinger(closesOf(bars), params.period!, params.deviations!),
    chartColors.event,
  ),
  donchian: band((bars, params) => donchian(bars, params.period!), '#4FC3D9'),
  vwap: {
    source: 'candles',
    live: 'last',
    make: (chart, pane, title) => ({
      series: [line(chart, pane, { color: lineColor.violet, format: scalePrice, title, width: 2 })],
    }),
    points: (data) => {
      const bars = barsOf(data);
      return [pointsOf(vwap(bars), bars)];
    },
    format: scalePrice,
  },
  // One line, green while the trend is up and red while it is down, broken where it turns: the library draws the step
  // into a point in the color of the point before it, so the last point before a turn is transparent and the slope
  // across the candles is not seen. An empty point would not break the line: the library joins the points around it.
  supertrend: {
    source: 'candles',
    live: 'last',
    // A turn on the live candle makes the point before it transparent.
    liveTail: 2,
    make: (chart, pane, title) => ({
      series: [line(chart, pane, { color: chartColors.up, format: scalePrice, title, width: 2 })],
    }),
    points: (data, params) => {
      const bars = barsOf(data);
      const trend = supertrend(bars, params.period!, params.multiplier!);
      return [
        pointsOf(trend.value, bars, 0, (_, index) => {
          const next = trend.up[index + 1];
          if (next !== undefined && next !== null && next !== trend.up[index]) {
            return transparent;
          }

          return trend.up[index] === true ? chartColors.up : chartColors.down;
        }),
      ];
    },
    format: scalePrice,
  },
  sar: {
    source: 'candles',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        chart.addSeries(
          LineSeries,
          {
            color: chartColors.exit,
            lineVisible: false,
            pointMarkersVisible: true,
            pointMarkersRadius: 2,
            priceLineVisible: false,
            lastValueVisible: false,
            priceFormat: { type: 'custom', formatter: scalePrice },
          },
          pane,
        ),
      ],
    }),
    points: (data, params) => {
      const bars = barsOf(data);
      return [pointsOf(parabolicSar(bars, params.step!, params.most!), bars)];
    },
    format: scalePrice,
  },
  ichimoku: {
    source: 'candles',
    // The spans stand 26 candles ahead: the live candle puts in place the last point of every line, Chikou's 26 back.
    live: 'last',
    ahead: true,
    make: (chart, pane, _title, _key, params) => {
      const lines = [
        line(chart, pane, {
          color: lineColor.main,
          format: scalePrice,
          title: `Tenkan ${params.tenkan}`,
        }),
        line(chart, pane, {
          color: chartColors.down,
          format: scalePrice,
          title: `Kijun ${params.kijun}`,
        }),
        // The spans and Chikou without a title: the library writes a title on the scale even without the last value.
        line(chart, pane, { color: chartColors.up, format: scalePrice, lastValue: false }),
        line(chart, pane, { color: chartColors.down, format: scalePrice, lastValue: false }),
        line(chart, pane, { color: lineColor.band, format: scalePrice, lastValue: false }),
      ];
      const cloud = new IchimokuCloud();
      lines[2]!.attachPrimitive(cloud);
      return {
        series: lines,
        give: (points) => cloud.setPoints(cloudPoints(points[2]!, points[3]!)),
      };
    },
    points: (data, params) => {
      const bars = barsOf(data);
      const step = lengthOf(data.timeframe);
      const cloud = ichimoku(bars, params.tenkan!, params.kijun!, params.senkou!);
      return [
        pointsOf(cloud.tenkan, bars),
        pointsOf(cloud.kijun, bars),
        pointsOf(cloud.spanA, bars, step),
        pointsOf(cloud.spanB, bars, step),
        pointsOf(cloud.chikou, bars),
      ];
    },
    format: scalePrice,
  },
  rsi: oscillator(
    (bars, params) => rsi(closesOf(bars), params.period!),
    oneDecimal,
    lineColor.violet,
    [30, 70],
  ),
  macd: {
    source: 'candles',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        histogram(chart, pane, scalePrice),
        line(chart, pane, { color: lineColor.main, format: scalePrice, title: 'MACD' }),
        line(chart, pane, { color: lineColor.second, format: scalePrice, title: 'Сигнал' }),
      ],
    }),
    points: (data, params) => {
      const bars = barsOf(data);
      const lines = macd(closesOf(bars), params.fast!, params.slow!, params.signal!);
      return [
        pointsOf(lines.histogram, bars, 0, (value) => (value >= 0 ? barColors.up : barColors.down)),
        pointsOf(lines.line, bars),
        pointsOf(lines.signal, bars),
      ];
    },
    valueSeries: 1,
    format: scalePrice,
  },
  stochastic: stochasticPanel((bars, params) =>
    stochastic(bars, params.period!, params.k!, params.d!),
  ),
  'stoch-rsi': stochasticPanel((bars, params) =>
    stochRsi(closesOf(bars), params.rsi!, params.period!, params.k!, params.d!),
  ),
  atr: oscillator((bars, params) => atr(bars, params.period!), scalePrice, chartColors.event),
  adx: {
    source: 'candles',
    live: 'last',
    make: (chart, pane) => ({
      series: [
        line(chart, pane, { color: chartColors.exit, format: oneDecimal, width: 2 }),
        line(chart, pane, {
          color: chartColors.up,
          format: oneDecimal,
          title: '+DI',
          lastValue: false,
        }),
        line(chart, pane, {
          color: chartColors.down,
          format: oneDecimal,
          title: '−DI',
          lastValue: false,
        }),
      ],
    }),
    points: (data, params) => {
      const bars = barsOf(data);
      const lines = adx(bars, params.period!);
      return [pointsOf(lines.adx, bars), pointsOf(lines.plus, bars), pointsOf(lines.minus, bars)];
    },
    format: oneDecimal,
  },
  cci: oscillator((bars, params) => cci(bars, params.period!), oneDecimal, lineColor.main),
  mfi: oscillator((bars, params) => mfi(bars, params.period!), oneDecimal, '#4FC3D9'),
  obv: oscillator((bars) => obv(bars), scaleVolume, lineColor.main),
  williams: oscillator(
    (bars, params) => williamsR(bars, params.period!),
    oneDecimal,
    lineColor.second,
  ),
  roc: oscillator((bars, params) => roc(closesOf(bars), params.period!), percent, lineColor.main),
};
