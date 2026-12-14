/**
 * The technical indicators of the chart of a pair (change redesign-pair-page, design.md, decision 8): pure functions of the
 * candles, by the formulas of the table there. Every function gives one value per candle, `null` where the candles before
 * are fewer than the formula needs (spec pair-indicators «Значения технических индикаторов»).
 */

/** A candle as the indicators read it: its open time in milliseconds of UTC and numbers. */
export interface Bar {
  readonly time: number;
  readonly open: number;
  readonly high: number;
  readonly low: number;
  readonly close: number;
  readonly volume: number;
}

/** One value per candle; `null` where there is none. */
export type Values = (number | null)[];

const day = 24 * 3_600_000;

const empty = (length: number): Values => Array<number | null>(length).fill(null);

/** The values from the first that is there on, as a run with no gaps: the series of another indicator starts late. */
function runOf(values: readonly (number | null)[]): { start: number; run: number[] } | null {
  const start = values.findIndex((value) => value !== null);
  if (start < 0) {
    return null;
  }

  const run = values.slice(start) as number[];
  return run.every((value) => value !== null) ? { start, run } : null;
}

/** The highest high and the lowest low of the `period` candles that end on `index`. */
function rangeOf(bars: readonly Bar[], index: number, period: number) {
  let high = -Infinity;
  let low = Infinity;
  for (let at = index - period + 1; at <= index; at += 1) {
    high = Math.max(high, bars[at]!.high);
    low = Math.min(low, bars[at]!.low);
  }

  return { high, low };
}

const typical = (bar: Bar) => (bar.high + bar.low + bar.close) / 3;

/** SMA n: the mean of n values; values that start late give their SMA n − 1 places after their first. */
export function sma(values: readonly (number | null)[], period: number): Values {
  const out = empty(values.length);
  const found = runOf(values);
  if (found === null) {
    return out;
  }

  let sum = 0;
  found.run.forEach((value, index) => {
    sum += value;
    if (index >= period) {
      sum -= found.run[index - period]!;
    }

    if (index >= period - 1) {
      out[found.start + index] = sum / period;
    }
  });
  return out;
}

/** EMA n: the multiplier 2 / (n + 1), the first value the SMA of the first n values. */
export function ema(values: readonly (number | null)[], period: number): Values {
  const out = empty(values.length);
  const found = runOf(values);
  if (found === null || found.run.length < period) {
    return out;
  }

  const k = 2 / (period + 1);
  let last = found.run.slice(0, period).reduce((sum, value) => sum + value, 0) / period;
  out[found.start + period - 1] = last;
  for (let index = period; index < found.run.length; index += 1) {
    last += k * (found.run[index]! - last);
    out[found.start + index] = last;
  }

  return out;
}

/** Bollinger n, k: SMA n and k standard deviations of the n closes on both sides of it (divisor n). */
export function bollinger(closes: readonly number[], period: number, k: number) {
  const middle = sma(closes, period);
  const upper = empty(closes.length);
  const lower = empty(closes.length);
  middle.forEach((mean, index) => {
    if (mean === null) {
      return;
    }

    let squares = 0;
    for (let at = index - period + 1; at <= index; at += 1) {
      squares += (closes[at]! - mean) ** 2;
    }

    const deviation = Math.sqrt(squares / period);
    upper[index] = mean + k * deviation;
    lower[index] = mean - k * deviation;
  });
  return { middle, upper, lower };
}

/** VWAP: the typical price weighed by the volume, summed from the start of the day of UTC. */
export function vwap(bars: readonly Bar[]): Values {
  let weighed = 0;
  let volume = 0;
  let today: number | null = null;
  return bars.map((bar) => {
    const of = Math.floor(bar.time / day);
    if (of !== today) {
      weighed = 0;
      volume = 0;
      today = of;
    }

    weighed += typical(bar) * bar.volume;
    volume += bar.volume;
    return volume === 0 ? null : weighed / volume;
  });
}

/** Donchian n: the highest high and the lowest low of n candles and their middle. */
export function donchian(bars: readonly Bar[], period: number) {
  const upper = empty(bars.length);
  const lower = empty(bars.length);
  const middle = empty(bars.length);
  for (let index = period - 1; index < bars.length; index += 1) {
    const range = rangeOf(bars, index, period);
    upper[index] = range.high;
    lower[index] = range.low;
    middle[index] = (range.high + range.low) / 2;
  }

  return { upper, lower, middle };
}

/** The true range of every candle: of the first, its high less its low. */
function trueRanges(bars: readonly Bar[]): number[] {
  return bars.map((bar, index) => {
    const before = bars[index - 1];
    return before === undefined
      ? bar.high - bar.low
      : Math.max(
          bar.high - bar.low,
          Math.abs(bar.high - before.close),
          Math.abs(bar.low - before.close),
        );
  });
}

/** The smoothing of Wilder of `values` from `first`: their mean over the first n, then (last × (n − 1) + value) / n. */
function wilder(values: readonly number[], period: number, first = 0): Values {
  const out = empty(values.length);
  if (values.length - first < period) {
    return out;
  }

  let last = values.slice(first, first + period).reduce((sum, value) => sum + value, 0) / period;
  out[first + period - 1] = last;
  for (let index = first + period; index < values.length; index += 1) {
    last = (last * (period - 1) + values[index]!) / period;
    out[index] = last;
  }

  return out;
}

/** ATR n: the smoothing of Wilder of the true range. */
export function atr(bars: readonly Bar[], period: number): Values {
  return wilder(trueRanges(bars), period);
}

/**
 * SuperTrend n, k: the bands (high + low) / 2 ± k × ATR n, each moving only towards the price while the close stays
 * inside; the line is the lower band while the trend is up and the upper one while it is down, and a close past the
 * band in force turns the trend. The first candle with ATR starts up when its close is at or above its middle.
 */
export function supertrend(bars: readonly Bar[], period: number, k: number) {
  const ranges = atr(bars, period);
  const value = empty(bars.length);
  const up: (boolean | null)[] = Array<boolean | null>(bars.length).fill(null);
  let upper = 0;
  let lower = 0;
  let rising: boolean | null = null;
  bars.forEach((bar, index) => {
    const range = ranges[index];
    if (range === null || range === undefined) {
      return;
    }

    const middle = (bar.high + bar.low) / 2;
    const basicUpper = middle + k * range;
    const basicLower = middle - k * range;
    if (rising === null) {
      upper = basicUpper;
      lower = basicLower;
      rising = bar.close >= middle;
    } else {
      const close = bars[index - 1]!.close;
      upper = basicUpper < upper || close > upper ? basicUpper : upper;
      lower = basicLower > lower || close < lower ? basicLower : lower;
      if (!rising && bar.close > upper) {
        rising = true;
      } else if (rising && bar.close < lower) {
        rising = false;
      }
    }

    value[index] = rising ? lower : upper;
    up[index] = rising;
  });
  return { value, up };
}

/**
 * Parabolic SAR by Wilder, as TA-Lib and the charts of the exchanges count it. The first two candles give the direction:
 * short when the second low falls further than the second high rises, long otherwise; the stop starts at the extreme of
 * the first candle against the direction, the extreme point at that of the second with it. The stop moves towards the
 * extreme point by the factor, `step` at first and growing by `step` with every new extreme, never above `most`; it
 * never stands inside the candle and the one before. A candle through the stop turns it: the stop goes to the extreme
 * point, still outside those two candles, and the factor starts again.
 */
export function parabolicSar(bars: readonly Bar[], step: number, most: number): Values {
  const out = empty(bars.length);
  if (bars.length < 2) {
    return out;
  }

  const start = Math.min(step, most);
  const fall = bars[0]!.low - bars[1]!.low;
  const rise = bars[1]!.high - bars[0]!.high;
  let long = !(fall > 0 && fall > rise);
  let factor = start;
  let extreme = long ? bars[1]!.high : bars[1]!.low;
  let sar = long ? bars[0]!.low : bars[0]!.high;
  let high = bars[1]!.high;
  let low = bars[1]!.low;
  for (let index = 1; index < bars.length; index += 1) {
    const highBefore = high;
    const lowBefore = low;
    high = bars[index]!.high;
    low = bars[index]!.low;
    if (long) {
      if (low <= sar) {
        long = false;
        sar = Math.max(extreme, highBefore, high);
        out[index] = sar;
        factor = start;
        extreme = low;
        sar = Math.max(sar + factor * (extreme - sar), highBefore, high);
      } else {
        out[index] = sar;
        if (high > extreme) {
          extreme = high;
          factor = Math.min(factor + step, most);
        }

        sar = Math.min(sar + factor * (extreme - sar), lowBefore, low);
      }
    } else if (high >= sar) {
      long = true;
      sar = Math.min(extreme, lowBefore, low);
      out[index] = sar;
      factor = start;
      extreme = high;
      sar = Math.min(sar + factor * (extreme - sar), lowBefore, low);
    } else {
      out[index] = sar;
      if (low < extreme) {
        extreme = low;
        factor = Math.min(factor + step, most);
      }

      sar = Math.max(sar + factor * (extreme - sar), highBefore, high);
    }
  }

  return out;
}

/** The middle of the range of `period` candles ending on every candle. */
function middles(bars: readonly Bar[], period: number): Values {
  return bars.map((_, index) => {
    if (index < period - 1) {
      return null;
    }

    const range = rangeOf(bars, index, period);
    return (range.high + range.low) / 2;
  });
}

/**
 * Ichimoku: Tenkan and Kijun, the middles of the ranges of `fast` and `slow` candles; the spans A — their mean — and B —
 * the middle of `slowest` candles — `slow` candles ahead, so they run `slow` places past the last candle; Chikou, the
 * close `slow` candles back.
 */
export function ichimoku(bars: readonly Bar[], fast: number, slow: number, slowest: number) {
  const tenkan = middles(bars, fast);
  const kijun = middles(bars, slow);
  const widest = middles(bars, slowest);
  const spanA = empty(bars.length + slow);
  const spanB = empty(bars.length + slow);
  bars.forEach((_, index) => {
    const a = tenkan[index];
    const b = kijun[index];
    if (a !== null && a !== undefined && b !== null && b !== undefined) {
      spanA[index + slow] = (a + b) / 2;
    }

    spanB[index + slow] = widest[index] ?? null;
  });
  const chikou = bars.map((_, index) => bars[index + slow]?.close ?? null);
  return { tenkan, kijun, spanA, spanB, chikou };
}

/** RSI n: the smoothing of Wilder of the rises and the falls of the close; no falls give 100. */
export function rsi(closes: readonly number[], period: number): Values {
  const out = empty(closes.length);
  if (closes.length <= period) {
    return out;
  }

  const changes = closes.slice(1).map((close, index) => close - closes[index]!);
  const rises = wilder(
    changes.map((change) => Math.max(change, 0)),
    period,
  );
  const falls = wilder(
    changes.map((change) => Math.max(-change, 0)),
    period,
  );
  rises.forEach((rise, index) => {
    const fall = falls[index];
    if (rise !== null && fall !== null && fall !== undefined) {
      out[index + 1] = fall === 0 ? 100 : 100 - 100 / (1 + rise / fall);
    }
  });
  return out;
}

/** MACD: EMA `fast` less EMA `slow`, its signal the EMA `signal` of it, and the bars their difference. */
export function macd(closes: readonly number[], fast: number, slow: number, signal: number) {
  const quick = ema(closes, fast);
  const slowLine = ema(closes, slow);
  const line = quick.map((value, index) => {
    const other = slowLine[index];
    return value === null || other === null || other === undefined ? null : value - other;
  });
  const signalLine = ema(line, signal);
  const histogram = line.map((value, index) => {
    const other = signalLine[index];
    return value === null || other === null || other === undefined ? null : value - other;
  });
  return { line, signal: signalLine, histogram };
}

/** The place of `value` between `low` and `high` from 0 to 100; the middle when the range is none. */
const placeIn = (value: number, low: number, high: number) =>
  high === low ? 50 : (100 * (value - low)) / (high - low);

/** Stochastic n, k, d: %K the place of the close in the range of n candles smoothed by SMA k; %D the SMA d of %K. */
export function stochastic(bars: readonly Bar[], period: number, smoothK: number, smoothD: number) {
  const raw = bars.map((bar, index) => {
    if (index < period - 1) {
      return null;
    }

    const range = rangeOf(bars, index, period);
    return placeIn(bar.close, range.low, range.high);
  });
  const k = sma(raw, smoothK);
  return { k, d: sma(k, smoothD) };
}

/** Stoch RSI: the place of RSI in its range of `period` values, %K and %D smoothed by SMA as in Stochastic. */
export function stochRsi(
  closes: readonly number[],
  rsiPeriod: number,
  period: number,
  smoothK: number,
  smoothD: number,
) {
  const strength = rsi(closes, rsiPeriod);
  const raw = strength.map((value, index) => {
    if (value === null || index - period + 1 < 0) {
      return null;
    }

    const window = strength.slice(index - period + 1, index + 1);
    if (window.some((item) => item === null)) {
      return null;
    }

    const values = window as number[];
    return placeIn(value, Math.min(...values), Math.max(...values));
  });
  const k = sma(raw, smoothK);
  return { k, d: sma(k, smoothD) };
}

/**
 * ADX n by Wilder: the moves up and down and the true range summed over n and smoothed, +DI and −DI their share of the
 * range, DX their difference over their sum, and ADX the smoothing of Wilder of DX.
 */
export function adx(bars: readonly Bar[], period: number) {
  const plus = empty(bars.length);
  const minus = empty(bars.length);
  const dx: number[] = [];
  const ranges = trueRanges(bars);
  const moves = bars.map((bar, index) => {
    const before = bars[index - 1];
    if (before === undefined) {
      return { up: 0, down: 0 };
    }

    const up = bar.high - before.high;
    const down = before.low - bar.low;
    return { up: up > down && up > 0 ? up : 0, down: down > up && down > 0 ? down : 0 };
  });
  let up = 0;
  let down = 0;
  let range = 0;
  for (let index = 1; index < bars.length; index += 1) {
    if (index <= period) {
      up += moves[index]!.up;
      down += moves[index]!.down;
      range += ranges[index]!;
    } else {
      up += moves[index]!.up - up / period;
      down += moves[index]!.down - down / period;
      range += ranges[index]! - range / period;
    }

    if (index >= period) {
      const plusDi = range === 0 ? 0 : (100 * up) / range;
      const minusDi = range === 0 ? 0 : (100 * down) / range;
      plus[index] = plusDi;
      minus[index] = minusDi;
      const sum = plusDi + minusDi;
      dx[index] = sum === 0 ? 0 : (100 * Math.abs(plusDi - minusDi)) / sum;
    }
  }

  const strength = wilder(
    bars.map((_, index) => dx[index] ?? 0),
    period,
    period,
  );
  return { plus, minus, adx: strength };
}

/**
 * CCI n: the typical price less its SMA n, over 0.015 of their mean deviation. The mean is counted again over every
 * window, not carried as a running sum, whose rounding grows after a volatile history; a window that stands still — a
 * mean deviation no larger than the rounding of its mean — gives 0.
 */
export function cci(bars: readonly Bar[], period: number): Values {
  const prices = bars.map(typical);
  return prices.map((price, index) => {
    if (index < period - 1) {
      return null;
    }

    let sum = 0;
    for (let at = index - period + 1; at <= index; at += 1) {
      sum += prices[at]!;
    }

    const mean = sum / period;
    let deviation = 0;
    for (let at = index - period + 1; at <= index; at += 1) {
      deviation += Math.abs(prices[at]! - mean);
    }

    deviation /= period;
    return deviation <= 1e-12 * Math.abs(mean) ? 0 : (price - mean) / (0.015 * deviation);
  });
}

/**
 * MFI n: the money flow — the typical price by the volume — of the candles whose typical price rose against that of the
 * falls over n candles, as RSI; no falls give 100.
 */
export function mfi(bars: readonly Bar[], period: number): Values {
  const prices = bars.map(typical);
  const flows = bars.map((bar, index) => {
    const flow = prices[index]! * bar.volume;
    const before = prices[index - 1];
    return before === undefined
      ? { rise: 0, fall: 0 }
      : {
          rise: prices[index]! > before ? flow : 0,
          fall: prices[index]! < before ? flow : 0,
        };
  });
  return bars.map((_, index) => {
    if (index < period) {
      return null;
    }

    let rise = 0;
    let fall = 0;
    for (let at = index - period + 1; at <= index; at += 1) {
      rise += flows[at]!.rise;
      fall += flows[at]!.fall;
    }

    return fall === 0 ? 100 : 100 - 100 / (1 + rise / fall);
  });
}

/** OBV: the volume summed with the sign of the change of the close, from 0 on the first candle. */
export function obv(bars: readonly Bar[]): Values {
  let sum = 0;
  return bars.map((bar, index) => {
    const before = bars[index - 1];
    if (before !== undefined) {
      sum += bar.close > before.close ? bar.volume : bar.close < before.close ? -bar.volume : 0;
    }

    return sum;
  });
}

/** Williams %R n: the place of the close in the range of n candles, from −100 at the low to 0 at the high. */
export function williamsR(bars: readonly Bar[], period: number): Values {
  return bars.map((bar, index) => {
    if (index < period - 1) {
      return null;
    }

    const range = rangeOf(bars, index, period);
    return placeIn(bar.close, range.low, range.high) - 100;
  });
}

/** ROC n: the change of the close over n candles in percent. */
export function roc(closes: readonly number[], period: number): Values {
  return closes.map((close, index) => {
    const before = closes[index - period];
    return before === undefined || before === 0 ? null : (100 * (close - before)) / before;
  });
}
