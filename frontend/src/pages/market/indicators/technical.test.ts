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
  vwap,
  williamsR,
} from './technical';

const hour = 3_600_000;
const start = Date.UTC(2026, 10, 20);

/**
 * Sixty hourly candles from 00:00 UTC of 2026-11-20: a wave with a rise, so every indicator has room. The expected values
 * were counted apart from this code, by a reference of the formulas of design.md, decision 8, written in Python.
 */
const bars: Bar[] = Array.from({ length: 60 }, (_, index) => {
  const close = round(100 + 10 * Math.sin(index / 5) + index * 0.3);
  return {
    time: start + index * hour,
    open: 0,
    high: round(close + 1 + (index % 3) * 0.5),
    low: round(close - 1 - (index % 4) * 0.25),
    close,
    volume: 1_000 + ((index * 37) % 500),
  };
}).map((bar, index, all) => ({ ...bar, open: index === 0 ? 100 : all[index - 1]!.close }));
const closes = bars.map((bar) => bar.close);

function round(value: number): number {
  return Math.round(value * 10_000) / 10_000;
}

/** The index of the first value there is. */
const firstOf = (values: readonly (number | null)[]) => values.findIndex((value) => value !== null);

// Change redesign-pair-page, task 3.1: spec pair-indicators «Значения технических индикаторов».
describe('the values of the technical indicators', () => {
  // Scenario «SMA трёх свечей».
  it('gives SMA 3 of 10, 11, 12 and 14 no value on the first two candles, then 11 and 12.33', () => {
    const values = sma([10, 11, 12, 14], 3);

    expect(values.slice(0, 2)).toEqual([null, null]);
    expect(values[2]).toBe(11);
    expect(values[3]).toBeCloseTo(12.33, 2);
  });

  // Scenario «RSI без падений».
  it('gives RSI 14 of 100 on the fifteenth of fifteen rising closes', () => {
    const values = rsi(
      Array.from({ length: 15 }, (_, index) => 100 + index),
      14,
    );

    expect(values.slice(0, 14).every((value) => value === null)).toBe(true);
    expect(values[14]).toBe(100);
  });

  // Scenario «Боллинджер».
  it('gives the three bands of Bollinger 20, 2 of 100 on the twentieth of twenty closes of 100', () => {
    const bands = bollinger(Array<number>(20).fill(100), 20, 2);

    expect([bands.middle[19], bands.upper[19], bands.lower[19]]).toEqual([100, 100, 100]);
    expect(bands.middle[18]).toBeNull();
  });

  // RSI on the closes of Wilder's example: the smoothing of Wilder, without the rounding of the averages some tables do.
  it('smooths RSI 14 by Wilder on the closes of his example', () => {
    const values = rsi(
      [
        44.34, 44.09, 44.15, 43.61, 44.33, 44.83, 45.1, 45.42, 45.84, 46.08, 45.89, 46.03, 45.61,
        46.28, 46.28, 46.0, 46.03, 46.41, 46.22, 45.64, 46.21, 46.25, 45.71, 46.45, 45.78, 45.35,
        44.03, 44.18, 44.22, 44.57, 43.42, 42.66, 43.13,
      ],
      14,
    );

    expect(
      values.filter((value) => value !== null).map((value) => Math.round(value! * 100) / 100),
    ).toEqual([
      70.46, 66.25, 66.48, 69.35, 66.29, 57.92, 62.88, 63.21, 56.01, 62.34, 54.67, 50.39, 40.02,
      41.49, 41.9, 45.5, 37.32, 33.09, 37.79,
    ]);
  });
});

// Change redesign-pair-page, task 3.1: an example of every row of the table of design.md, decision 8.
describe('the formulas of the technical indicators', () => {
  it('SMA 20: the mean of 20 closes', () => {
    const values = sma(closes, 20);

    expect(values[18]).toBeNull();
    expect(values[19]).toBeCloseTo(107.159525, 5);
    expect(values[59]).toBeCloseTo(112.766345, 5);
  });

  it('EMA 20: the multiplier 2 / 21 from the SMA of the first 20 closes', () => {
    const values = ema(closes, 20);

    expect(values[18]).toBeNull();
    expect(values[19]).toBeCloseTo(107.159525, 5);
    expect(values[20]).toBeCloseTo(106.328332, 5);
    expect(values[59]).toBeCloseTo(110.511013, 5);
  });

  it('Bollinger 20, 2: SMA 20 and two standard deviations of the population', () => {
    const bands = bollinger(closes, 20, 2);

    expect(bands.middle[59]).toBeCloseTo(112.766345, 5);
    expect(bands.upper[59]).toBeCloseTo(123.894662, 5);
    expect(bands.lower[59]).toBeCloseTo(101.638028, 5);
  });

  it('VWAP: the typical price weighed by the volume from the start of the day of UTC', () => {
    const values = vwap(bars);

    expect(values[0]).toBeCloseTo(100, 5);
    expect(values[23]).toBeCloseTo(105.763334, 5);
    // 00:00 UTC of the next day starts the sums again.
    expect(values[24]).toBeCloseTo(97.2384, 4);
    expect(values[59]).toBeCloseTo(108.632376, 5);
  });

  it('Donchian 20: the highest high, the lowest low and their middle', () => {
    const channel = donchian(bars, 20);

    expect(channel.upper[18]).toBeNull();
    expect([channel.upper[59], channel.lower[59], channel.middle[59]]).toEqual([
      123.7073, 104.7501, 114.2287,
    ]);
  });

  it('SuperTrend 10, 3: the band under the closes while they rise, over them once a close breaks the lower one', () => {
    const trend = supertrend(bars, 10, 3);

    expect(trend.value[8]).toBeNull();
    expect(trend.value[9]).toBeCloseTo(103.03909, 5);
    expect(trend.up[9]).toBe(true);
    expect(trend.value[30]).toBeCloseTo(96.652931, 5);
    expect(trend.value[45]).toBeCloseTo(112.676016, 5);
    expect(trend.up[45]).toBe(true);
    expect(trend.value[59]).toBeCloseTo(115.154177, 5);
    expect(trend.up[59]).toBe(false);
  });

  it('Parabolic SAR 0.02, 0.2: by Wilder as TA-Lib, never inside the candle and the one before', () => {
    const values = parabolicSar(bars, 0.02, 0.2);

    expect(values[0]).toBeNull();
    expect(values[1]).toBe(99);
    expect(values[2]).toBeCloseTo(99.095734, 5);
    expect(values[10]).toBeCloseTo(107.412992, 5);
    expect(values[30]).toBeCloseTo(96.851204, 5);
    expect(values[59]).toBeCloseTo(104.868532, 5);
  });

  it('Ichimoku 9, 26, 52: Tenkan and Kijun, the spans 26 candles ahead, Chikou 26 candles back', () => {
    const cloud = ichimoku(bars, 9, 26, 52);

    expect(cloud.tenkan[59]).toBeCloseTo(108.7574, 5);
    expect(cloud.kijun[59]).toBeCloseTo(114.2287, 5);
    expect(cloud.spanA).toHaveLength(86);
    expect(firstOf(cloud.spanA)).toBe(51);
    expect(firstOf(cloud.spanB)).toBe(77);
    expect(cloud.spanA[85]).toBeCloseTo(111.49305, 5);
    expect(cloud.spanB[85]).toBeCloseTo(109.4602, 5);
    expect(cloud.chikou[33]).toBe(closes[59]);
    expect(cloud.chikou[34]).toBeNull();
  });

  it('RSI 14: the smoothing of Wilder of the rises and the falls', () => {
    const values = rsi(closes, 14);

    expect(values[13]).toBeNull();
    expect(values[14]).toBeCloseTo(71.786392, 5);
    expect(values[59]).toBeCloseTo(51.359023, 5);
  });

  it('MACD 12, 26, 9: EMA 12 less EMA 26, its EMA 9 and their difference', () => {
    const lines = macd(closes, 12, 26, 9);

    expect(firstOf(lines.line)).toBe(25);
    expect(firstOf(lines.signal)).toBe(33);
    expect(firstOf(lines.histogram)).toBe(33);
    expect(lines.line[59]).toBeCloseTo(-1.149135, 5);
    expect(lines.signal[59]).toBeCloseTo(-0.630969, 5);
    expect(lines.histogram[59]).toBeCloseTo(-0.518166, 5);
  });

  it('Stochastic 14, 3, 3: the place of the close in the range, smoothed by SMA 3, and its SMA 3', () => {
    const lines = stochastic(bars, 14, 3, 3);

    expect(firstOf(lines.k)).toBe(15);
    expect(firstOf(lines.d)).toBe(17);
    expect(lines.k[59]).toBeCloseTo(32.770026, 5);
    expect(lines.d[59]).toBeCloseTo(22.839457, 5);
  });

  it('Stoch RSI 14, 14, 3, 3: Stochastic of RSI 14 over 14 values', () => {
    const lines = stochRsi(closes, 14, 14, 3, 3);

    expect(firstOf(lines.k)).toBe(29);
    expect(firstOf(lines.d)).toBe(31);
    expect(lines.k[59]).toBeCloseTo(40.75673, 5);
    expect(lines.d[59]).toBeCloseTo(23.080971, 5);
  });

  it('ATR 14: the smoothing of Wilder of the true range', () => {
    const values = atr(bars, 14);

    expect(values[12]).toBeNull();
    expect(values[13]).toBeCloseTo(3.031793, 5);
    expect(values[59]).toBeCloseTo(3.045511, 5);
  });

  it('ADX 14: +DI, −DI and ADX by Wilder', () => {
    const lines = adx(bars, 14);

    expect(lines.plus[14]).toBeCloseTo(30.482807, 5);
    expect(lines.minus[14]).toBeCloseTo(12.164724, 5);
    expect(firstOf(lines.adx)).toBe(27);
    expect(lines.plus[59]).toBeCloseTo(21.294847, 5);
    expect(lines.minus[59]).toBeCloseTo(18.133568, 5);
    expect(lines.adx[59]).toBeCloseTo(26.38144, 5);
  });

  it('CCI 20: the typical price less its SMA over 0.015 of the mean deviation', () => {
    const values = cci(bars, 20);

    expect(values[18]).toBeNull();
    expect(values[19]).toBeCloseTo(-134.066844, 5);
    expect(values[59]).toBeCloseTo(-26.240356, 5);
  });

  it('MFI 14: RSI of the money flow, the typical price by the volume', () => {
    const values = mfi(bars, 14);

    expect(values[13]).toBeNull();
    expect(values[14]).toBeCloseTo(53.241794, 5);
    expect(values[59]).toBeCloseTo(31.007779, 5);
  });

  it('OBV: the volume summed with the sign of the change of the close', () => {
    const values = obv(bars);

    expect([values[0], values[1], values[59]]).toEqual([0, 1_037, 3_186]);
  });

  it('Williams %R 14: the place of the close in the range, from −100 to 0', () => {
    const values = williamsR(bars, 14);

    expect(values[12]).toBeNull();
    expect(values[13]).toBeCloseTo(-34.689556, 5);
    expect(values[59]).toBeCloseTo(-52.932983, 5);
  });

  it('ROC 12: the change of the close over 12 candles in percent', () => {
    const values = roc(closes, 12);

    expect(values[11]).toBeNull();
    expect(values[12]).toBeCloseTo(10.3546, 4);
    expect(values[59]).toBeCloseTo(-3.13351, 5);
  });
});

// Change redesign-pair-page, review of group 3: the edges of the formulas.
describe('the technical indicators at their edges', () => {
  /** A random walk from 0.13 with a seed, then 50 candles standing at 0.1234. */
  function walkThenFlat(): Bar[] {
    let seed = 12;
    const random = () => {
      seed = (seed * 1_103_515_245 + 12_345) % 2_147_483_648;
      return seed / 2_147_483_648;
    };
    let price = 0.13;
    return Array.from({ length: 300 }, (_, index) => {
      if (index >= 250) {
        return {
          time: start + index * hour,
          open: 0.1234,
          high: 0.1234,
          low: 0.1234,
          close: 0.1234,
          volume: 1,
        };
      }

      const open = price;
      price *= 1 + (random() - 0.5) * 0.08;
      return {
        time: start + index * hour,
        open,
        high: Math.max(open, price) * (1 + random() * 0.02),
        low: Math.min(open, price) * (1 - random() * 0.02),
        close: price,
        volume: 1,
      };
    });
  }

  it('gives CCI 0 on a window that stands still after a volatile history', () => {
    const values = cci(walkThenFlat(), 20);

    expect(values.slice(270)).toEqual(Array<number>(30).fill(0));
  });

  const bar = (index: number, high: number, low: number, close = (high + low) / 2): Bar => ({
    time: start + index * hour,
    open: close,
    high,
    low,
    close,
    volume: 1,
  });

  // As TA-Lib: the first two candles give the direction by their moves up and down, the stop at the extreme of the first.
  it('starts SAR short when the second low falls further than the second high rises', () => {
    const values = parabolicSar([bar(0, 10, 9), bar(1, 9.8, 8.5), bar(2, 9.4, 8.2)], 0.02, 0.2);

    expect(values[0]).toBeNull();
    expect(values[1]).toBe(10);
    // 10 + 0.02 × (8.5 − 10).
    expect(values[2]).toBeCloseTo(9.97, 9);
  });

  it('starts SAR long when the second low does not fall further than the second high rises', () => {
    const values = parabolicSar([bar(0, 10, 9), bar(1, 10.6, 9.2), bar(2, 11, 10)], 0.02, 0.2);

    expect(values[1]).toBe(9);
    // 9 + 0.02 × (10.6 − 9): the step stays the first on the first candle.
    expect(values[2]).toBeCloseTo(9.032, 9);
  });

  it('puts SAR on the candle of a turn down no lower than the highs of it and the candle before', () => {
    const bars = [
      bar(0, 10, 9),
      bar(1, 11, 9.5),
      bar(2, 12, 10.5),
      bar(3, 13, 11.5),
      bar(4, 13.2, 11),
      // The low breaks the stop: the trend turns down on this candle.
      bar(5, 13.4, 9),
    ];
    const values = parabolicSar(bars, 0.02, 0.2);

    expect(values[4]).toBeLessThan(11);
    expect(values[5]).toBeGreaterThanOrEqual(13.4);
    expect(values[5]).toBeGreaterThanOrEqual(13.2);
  });

  it('never moves SAR by a step larger than its most, the first one either', () => {
    const bars = Array.from({ length: 4 }, (_, index) => bar(index, 101 + index, 99.5 + index));
    const values = parabolicSar(bars, 0.3, 0.2);

    // Long from 99.5; the first step is 0.2 of the way to the high 102, not 0.3; then no higher than the low before.
    expect(values[1]).toBe(99.5);
    expect(values[2]).toBeCloseTo(100, 9);
    expect(values[3]).toBeCloseTo(100.5, 9);
  });
});
