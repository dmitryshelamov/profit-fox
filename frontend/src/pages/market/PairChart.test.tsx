import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createChart } from 'lightweight-charts';
import { type ComponentProps, StrictMode } from 'react';

import { drawn, nextFrame, priceRangeOf, resetDrawn } from '@/test/chart';

import { defaultSet, type SetItem } from './indicators/catalog';
import { macd, rsi, sma, supertrend } from './indicators/technical';
import { PairChart } from './PairChart';
import { transparent } from './technicalDrawings';

const hour = 3_600_000;
const fourteen = Date.UTC(2026, 10, 22, 14);
const candles = Array.from({ length: 100 }, (_, index) => ({
  openTime: fourteen - (100 - index) * hour,
  open: 235,
  high: 237,
  low: 234,
  close: 236,
  volume: 10,
  buyVolume: 6,
}));

beforeEach(() => resetDrawn());

// Task 20.2, seen in development in Chromium: under `StrictMode` the chart is drawn, removed and drawn again; the room to
// the right of the last candle goes to the chart that stays, not only to the one removed.
describe('the chart of a pair under StrictMode', () => {
  it('gives the room to the right of the last candle to the chart drawn again', async () => {
    render(
      <StrictMode>
        <PairChart
          candles={candles}
          live={null}
          interest={[]}
          funding={[]}
          marks={[]}
          selected={null}
          lines={[]}
          onEdge={() => undefined}
          onPick={() => undefined}
          timeframe="1h"
        />
      </StrictMode>,
    );
    await nextFrame();

    expect(drawn.rightOffset).toBe(10);
    expect(drawn.logicalRange?.to).toBe(99 + 10);
  });
});

// Change fix-pair-chart-and-local-time, task 3.4, scenario «Шкала графика»: the chart writes its time scale and its
// crosshair in the zone of the browser (Europe/Moscow in the tests); its data stay in seconds of UTC.
describe('the time of the chart of a pair', () => {
  it('writes the candle of 07:00 UTC as 10:00 on the scale and in the crosshair', () => {
    render(
      <PairChart
        candles={candles}
        live={null}
        interest={[]}
        funding={[]}
        marks={[]}
        selected={null}
        lines={[]}
        onEdge={() => undefined}
        onPick={() => undefined}
        timeframe="1h"
      />,
    );

    const seven = Date.UTC(2026, 10, 26, 7) / 1000;
    const options = drawn.options as {
      localization?: { timeFormatter?: (time: number) => string };
      timeScale?: { tickMarkFormatter?: (time: number, type: number) => string | null };
    };
    expect(options.timeScale?.tickMarkFormatter?.(seven, 3)).toBe('10:00');
    expect(options.localization?.timeFormatter?.(seven)).toBe('2026-11-26 10:00');
    expect((drawn.candles.at(-1) as { time: number }).time).toBe((fourteen - hour) / 1000);
  });
});

// The panels of the volume and of the buys less the sells under the candles.
describe('the volume and the buys less the sells of the chart of a pair', () => {
  it('draws a bar of volume for every candle and a bar of buys less sells for those that tell their buy volume', () => {
    const shown = [
      { ...candles[0]!, open: 235, close: 236, volume: 10, buyVolume: 6 },
      { ...candles[1]!, open: 236, close: 234, volume: 8, buyVolume: 3 },
      { ...candles[2]!, volume: 5, buyVolume: null },
    ];
    render(
      <PairChart
        candles={shown}
        live={null}
        interest={[]}
        funding={[]}
        marks={[]}
        selected={null}
        lines={[]}
        onEdge={() => undefined}
        onPick={() => undefined}
        timeframe="1h"
      />,
    );

    const time = (index: number) => Number(shown[index]!.openTime) / 1000;
    expect(drawn.series.volume).toEqual([
      { time: time(0), value: 10, color: 'rgba(63, 179, 127, 0.5)' },
      { time: time(1), value: 8, color: 'rgba(229, 72, 77, 0.5)' },
      { time: time(2), value: 5, color: 'rgba(63, 179, 127, 0.5)' },
    ]);
    expect(drawn.series.delta).toEqual([
      { time: time(0), value: 2, color: 'rgba(63, 179, 127, 0.5)' },
      { time: time(1), value: -2, color: 'rgba(229, 72, 77, 0.5)' },
    ]);
  });
});

// Change add-pump-events, task 7.1: spec pump-events «Отметка пампа на графике».
describe('the marks of the pump on the chart of a pair', () => {
  const sixteen = Date.UTC(2026, 10, 22, 16);
  const pump = { moment: sixteen, price: 0.00402, rise: 0.34, turnover: 2_100_000 };
  const pumpMark = (time: number) =>
    expect.objectContaining({
      time: time / 1000,
      position: 'aboveBar',
      shape: 'square',
      color: '#F5B84A',
      text: 'памп +34 %',
    });
  const pumpMarks = () =>
    drawn.markers.filter((mark) => (mark as { text?: string }).text?.startsWith('памп'));
  const hourly = (from: number, count: number) =>
    Array.from({ length: count }, (_, index) => ({
      ...candles[0]!,
      openTime: from + index * hour,
    }));
  const chart = (props: Partial<Parameters<typeof PairChart>[0]> = {}) => (
    <PairChart
      candles={hourly(sixteen - 50 * hour, 60)}
      live={null}
      interest={[]}
      funding={[]}
      marks={[]}
      selected={null}
      lines={[]}
      pumps={[pump]}
      onEdge={() => undefined}
      onPick={() => undefined}
      timeframe="1h"
      {...props}
    />
  );

  // Scenario «Отметка на 1h».
  it('stands over the candle of 15:00 on 1h for the minute closed at 16:00', () => {
    render(chart());

    expect(pumpMarks()).toEqual([pumpMark(Date.UTC(2026, 10, 22, 15))]);
  });

  // Scenario «Отметка на 5m».
  it('stands over the candle of 12:35 on 5m for the minute closed at 12:37', () => {
    const twelve = Date.UTC(2026, 10, 22, 12);
    const fiveMinutes = Array.from({ length: 60 }, (_, index) => ({
      ...candles[0]!,
      openTime: twelve - 2 * hour + index * 300_000,
    }));
    render(
      chart({
        candles: fiveMinutes,
        timeframe: '5m',
        pumps: [{ ...pump, moment: twelve + 37 * 60_000 }],
      }),
    );

    expect(pumpMarks()).toEqual([pumpMark(twelve + 35 * 60_000)]);
  });

  // Scenario «Раннее событие».
  it('appears once the candle of an early event is loaded', () => {
    const { rerender } = render(chart({ candles: hourly(sixteen + 10 * hour, 20) }));
    expect(pumpMarks()).toEqual([]);

    rerender(chart({ candles: hourly(sixteen - 10 * hour, 40) }));

    expect(pumpMarks()).toEqual([pumpMark(Date.UTC(2026, 10, 22, 15))]);
  });

  // Review of add-pump-events, task 9.1: a fresh event falls in the candle that is still open — the live one — and is marked
  // there at once, not when that candle closes.
  it('stands over the live candle for an event of its hour', () => {
    const live = {
      openTime: sixteen,
      open: 1,
      high: 2,
      low: 1,
      close: 2,
      volume: 5,
      closed: false,
      updatedAt: sixteen + 12 * 60_000,
    };
    render(
      chart({
        candles: hourly(sixteen - 50 * hour, 50),
        live,
        pumps: [{ ...pump, moment: sixteen + 12 * 60_000 }],
      }),
    );

    expect(pumpMarks()).toEqual([pumpMark(sixteen)]);
  });

  it('keeps an event of an hour later than the live candle off the chart', () => {
    render(
      chart({
        candles: hourly(sixteen - 50 * hour, 50),
        live: null,
        pumps: [{ ...pump, moment: sixteen + 12 * 60_000 }],
      }),
    );

    expect(pumpMarks()).toEqual([]);
  });

  // Scenarios «Выбрана идея» and «Выбор снят».
  it('is not drawn while an idea is chosen and comes back when the choice is taken off', () => {
    const mark = {
      id: 'long-1',
      time: sixteen - 5 * hour,
      kind: 'entry' as const,
      side: 'long',
      text: '▲ лонг · breakout-long',
    };
    const { rerender } = render(chart({ marks: [mark], selected: 'long-1' }));
    expect(pumpMarks()).toEqual([]);
    expect(drawn.markers).toHaveLength(1);

    rerender(chart({ marks: [{ ...mark, text: '' }], selected: null }));

    expect(pumpMarks()).toEqual([pumpMark(Date.UTC(2026, 10, 22, 15))]);
    expect(drawn.markers).toHaveLength(2);
  });

  it('chooses no idea when its mark is clicked, even on the candle of an idea', () => {
    const picked: string[] = [];
    const mark = {
      id: 'long-1',
      time: Date.UTC(2026, 10, 22, 15),
      kind: 'entry' as const,
      side: 'long',
      text: '',
    };
    render(chart({ marks: [mark], onPick: (id) => picked.push(id) }));
    const id = (pumpMarks()[0] as { id: string }).id;

    act(() => drawn.click?.({ time: Date.UTC(2026, 10, 22, 15) / 1000, hoveredObjectId: id }));

    expect(picked).toEqual([]);
  });
});

// Change redesign-pair-page, task 2.3: spec pair-indicators «Подпись и снятие панели», «Панели данных пары».
describe('the panels of the chart of a pair by the set of indicators', () => {
  const on = (...ids: string[]): SetItem[] => ids.map((id) => ({ key: id, id }));
  const interest = candles.map((candle) => ({ time: candle.openTime, value: 1_000_000 }));
  const funding = [
    { time: candles[90]!.openTime, value: 0.0001 },
    { time: candles[98]!.openTime, value: -0.00004 },
  ];
  const props = (
    change: Partial<ComponentProps<typeof PairChart>> = {},
  ): ComponentProps<typeof PairChart> => ({
    candles,
    live: null,
    interest,
    funding,
    marks: [],
    selected: null,
    lines: [],
    onEdge: () => undefined,
    onPick: () => undefined,
    timeframe: '1h',
    ...change,
  });
  const made = () => vi.mocked(createChart).mock.calls.length;

  // Change redesign-pair-page, tasks 5.7 and 6.6: «Ликвидации» and «Лонги, аккаунты» join the set by default.
  it('draws «Объём», «Покупки − продажи», «OI», «Ликвидации» and «Лонги, аккаунты» by the set by default', () => {
    render(<PairChart {...props()} />);

    expect(drawn.paneLabels.map((label) => label?.split(' · ')[0])).toEqual([
      undefined,
      'Объём',
      'Покупки − продажи',
      'OI',
      'Ликвидации',
      'Лонги, аккаунты',
    ]);
    expect(drawn.series.funding).toBeUndefined();
    expect(drawn.series.interest).toHaveLength(100);
  });

  it('adds a panel and takes it off without making the chart again', () => {
    const { rerender } = render(<PairChart {...props({ indicators: defaultSet() })} />);
    const before = made();

    rerender(<PairChart {...props({ indicators: [...defaultSet(), ...on('cvd')] })} />);
    expect(drawn.series.cvd).toHaveLength(100);
    expect(drawn.paneLabels).toHaveLength(7);

    rerender(<PairChart {...props({ indicators: on('volume', 'interest', 'cvd') })} />);
    expect(drawn.series.delta).toBeUndefined();
    expect(drawn.paneLabels.map((label) => label?.split(' · ')[0])).toEqual([
      undefined,
      'Объём',
      'OI',
      'CVD',
    ]);
    expect(made()).toBe(before);
  });

  // In the library `removePane` only cuts the pane out of the list: its series stays on the chart until it is removed.
  it('removes the series of a panel taken off, so turning a panel on and off leaves no series behind', () => {
    const { rerender } = render(<PairChart {...props({ indicators: on('volume', 'interest') })} />);
    const series = drawn.liveSeries;

    for (let time = 0; time < 3; time += 1) {
      rerender(<PairChart {...props({ indicators: on('volume', 'interest', 'cvd') })} />);
      expect(drawn.liveSeries).toBe(series + 1);
      rerender(<PairChart {...props({ indicators: on('volume', 'interest') })} />);
      expect(drawn.liveSeries).toBe(series);
    }

    expect(drawn.removedSeries).toEqual(['cvd', 'cvd', 'cvd']);
    expect(drawn.series.cvd).toBeUndefined();
  });

  it('removes the series of the panels under a panel taken off from the top, and draws them again', () => {
    const { rerender } = render(
      <PairChart {...props({ indicators: on('volume', 'interest', 'cvd') })} />,
    );
    const series = drawn.liveSeries;

    rerender(<PairChart {...props({ indicators: on('interest', 'cvd') })} />);

    expect(drawn.removedSeries).toEqual(['cvd', 'interest', 'volume']);
    expect(drawn.liveSeries).toBe(series - 1);
    expect(drawn.series.interest).toHaveLength(100);
    expect(drawn.series.cvd).toHaveLength(100);
    expect(drawn.series.volume).toBeUndefined();
  });

  it('lays the panels under the candles in the order they were put on', () => {
    render(<PairChart {...props({ indicators: on('funding', 'cvd', 'volume') })} />);

    expect(drawn.paneLabels.map((label) => label?.split(' · ')[0])).toEqual([
      undefined,
      'Фандинг, выплаты',
      'CVD',
      'Объём',
    ]);
  });

  it('writes the name of a panel with its last value in its corner', () => {
    render(<PairChart {...props({ indicators: on('volume', 'interest', 'funding') })} />);

    expect(drawn.paneLabels).toEqual([
      undefined,
      'Объём · 10',
      'OI · 1 млн',
      'Фандинг, выплаты · -0.0040 %',
    ]);
  });

  // Scenario «Убрать с панели», on the chart: the set itself is changed by the page.
  it('asks to take a panel off by the button in its right corner', async () => {
    const removed: string[] = [];
    render(
      <PairChart
        {...props({ indicators: on('volume', 'cvd'), onRemove: (key) => removed.push(key) })}
      />,
    );

    await userEvent.click(screen.getByRole('button', { name: 'Убрать панель «CVD»' }));

    expect(removed).toEqual(['cvd']);
    expect(screen.getByRole('button', { name: 'Убрать панель «Объём»' })).toBeInTheDocument();
  });

  // Scenario «Ранние страницы».
  it('gives every panel the values of an earlier page of candles', () => {
    const earlier = Array.from({ length: 50 }, (_, index) => ({
      ...candles[0]!,
      openTime: candles[0]!.openTime - (50 - index) * hour,
    }));
    const { rerender } = render(<PairChart {...props({ indicators: on('volume', 'cvd') })} />);

    rerender(
      <PairChart
        {...props({ indicators: on('volume', 'cvd'), candles: [...earlier, ...candles] })}
      />,
    );

    expect(drawn.series.volume).toHaveLength(150);
    expect(drawn.series.cvd).toHaveLength(150);
  });

  // Scenario «Высота графика растёт с панелями»: the candles keep their height, the chart grows by a panel.
  it('grows by a panel when a panel is put on, the candles keeping their height', () => {
    const { rerender } = render(<PairChart {...props({ indicators: on('volume') })} />);
    const height = () => parseFloat(screen.getByTestId('chart').style.height);
    const before = height();
    const candlesShare = () => drawn.paneFactors[0]! / drawn.paneFactors.reduce((a, b) => a + b);
    const candlesHeight = (total: number) => (total - 28) * candlesShare();
    const candlesBefore = candlesHeight(before);

    rerender(<PairChart {...props({ indicators: on('volume', 'cvd') })} />);

    expect(height() - before).toBe(88);
    expect(candlesHeight(height())).toBeCloseTo(candlesBefore, 6);
  });
});

// Change redesign-pair-page, task 3.3: spec pair-indicators «Технические индикаторы поверх свечей», «Технические
// индикаторы панелями», «Подпись и снятие панели».
describe('the technical indicators on the chart of a pair', () => {
  const waves = Array.from({ length: 300 }, (_, index) => {
    const close = 100 + 10 * Math.sin(index / 7) + index * 0.05;
    return {
      openTime: fourteen - (300 - index) * hour,
      open: close - 0.4,
      high: close + 1,
      low: close - 1.2,
      close,
      volume: 1_000 + ((index * 37) % 500),
      buyVolume: 500,
    };
  });
  const bars = waves.map((candle) => ({ ...candle, time: candle.openTime }));
  const closes = waves.map((candle) => candle.close);
  const item = (id: string, params?: Record<string, number>, key = id): SetItem => ({
    key,
    id,
    ...(params !== undefined ? { params } : {}),
  });
  const props = (
    indicators: readonly SetItem[],
    change: Partial<ComponentProps<typeof PairChart>> = {},
  ): ComponentProps<typeof PairChart> => ({
    candles: waves,
    live: null,
    interest: [],
    funding: [],
    marks: [],
    selected: null,
    lines: [],
    onEdge: () => undefined,
    onPick: () => undefined,
    timeframe: '1h',
    indicators,
    ...change,
  });
  const valuesOf = (key: string) =>
    (drawn.series[key] as { value: number }[]).map((point) => point.value);
  const last = (values: readonly (number | null)[]) => values.at(-1)!;

  // Scenario «Две средние».
  it('draws two lines over the candles, «SMA 50» and «SMA 200»', () => {
    render(
      <PairChart
        {...props([item('sma', { period: 50 }), item('sma', { period: 200 }, 'sma#2')])}
      />,
    );

    expect(drawn.series['SMA 50']).toHaveLength(251);
    expect(drawn.series['SMA 200']).toHaveLength(101);
    expect(last(valuesOf('SMA 50'))).toBeCloseTo(last(sma(closes, 50))!, 9);
    expect(drawn.seriesOptions['SMA 200']).toMatchObject({ title: 'SMA 200' });
    expect(drawn.paneLabels).toEqual(['SMA 50\nSMA 200']);
  });

  it('draws every indicator over the candles with the parameters by default', () => {
    render(
      <PairChart
        {...props(
          ['sma', 'ema', 'bollinger', 'vwap', 'donchian', 'supertrend', 'sar', 'ichimoku'].map(
            (id) => item(id),
          ),
        )}
      />,
    );

    // The fake chart keeps a line without a title by the titled one made before it and its number: the edges of the
    // bands, the spans and Chikou after Kijun, the points of SAR after SuperTrend.
    expect(Object.keys(drawn.series).sort()).toEqual(
      [
        'Candlestick',
        'SMA 20',
        'EMA 20',
        'Боллинджер 20 2',
        'Боллинджер 20 2:1',
        'Боллинджер 20 2:2',
        'VWAP',
        'Дончиан 20',
        'Дончиан 20:1',
        'Дончиан 20:2',
        'SuperTrend 10 3',
        'SuperTrend 10 3:1',
        'Tenkan 9',
        'Kijun 26',
        'Kijun 26:1',
        'Kijun 26:2',
        'Kijun 26:3',
      ].sort(),
    );
    expect(drawn.seriesOptions['SuperTrend 10 3:1']).toMatchObject({
      lineVisible: false,
      pointMarkersVisible: true,
    });
    expect(drawn.paneLabels[0]!.split('\n')).toEqual([
      'SMA 20',
      'EMA 20',
      'Боллинджер 20 2',
      'VWAP',
      'Дончиан 20',
      'SuperTrend 10 3',
      'Parabolic SAR 0.02 0.2',
      'Ichimoku 9 26 52',
    ]);
    expect(drawn.paneLabels).toHaveLength(1);
  });

  it('colors SuperTrend green while the trend is up and red while it is down', () => {
    render(<PairChart {...props([item('supertrend')])} />);
    const trend = supertrend(bars, 10, 3);
    const points = drawn.series['SuperTrend 10 3'] as { value: number; color: string }[];

    const shift = trend.value.findIndex((value) => value !== null);
    expect(points).toHaveLength(trend.value.length - shift);
    points.forEach((point, index) => {
      expect(point.value).toBe(trend.value[shift + index]);
      if (point.color !== transparent) {
        expect(point.color).toBe(trend.up[shift + index] ? '#3FB37F' : '#E5484D');
      }
    });
  });

  it('draws the spans of Ichimoku 26 candles past the last one, the cloud between them', () => {
    render(<PairChart {...props([item('ichimoku')])} />);
    const lastTime = waves.at(-1)!.openTime / 1000;

    expect((drawn.series['Kijun 26:1'] as { time: number }[]).at(-1)!.time).toBe(
      lastTime + 26 * 3600,
    );
    expect((drawn.series['Kijun 26:2'] as { time: number }[]).at(-1)!.time).toBe(
      lastTime + 26 * 3600,
    );
    expect((drawn.series['Kijun 26:3'] as { time: number }[]).at(-1)!.time).toBe(
      lastTime - 26 * 3600,
    );
    expect(drawn.primitives['Kijun 26:1']).toBeDefined();
  });

  // Scenario «Живая свеча».
  it('moves the last point of SMA with the price of the live candle', () => {
    const { rerender } = render(<PairChart {...props([item('sma')])} />);
    const lastCandle = waves.at(-1)!;
    const live = (close: number) => ({
      ...lastCandle,
      openTime: lastCandle.openTime + hour,
      close,
      closed: false,
      updatedAt: lastCandle.openTime + hour + 60_000,
    });

    rerender(<PairChart {...props([item('sma')], { live: live(120) })} />);
    const first = last(valuesOf('SMA 20'));
    rerender(<PairChart {...props([item('sma')], { live: live(140) })} />);

    expect(drawn.series['SMA 20']).toHaveLength(282);
    expect(last(valuesOf('SMA 20')) - first).toBeCloseTo(20 / 20, 9);
    expect(last(valuesOf('SMA 20'))).toBeCloseTo(last(sma([...closes, 140], 20))!, 9);
  });

  it('counts the indicators again on an earlier page of candles', () => {
    const { rerender } = render(
      <PairChart {...props([item('sma'), item('rsi')], { candles: waves.slice(100) })} />,
    );
    expect(drawn.series['SMA 20']).toHaveLength(181);

    rerender(<PairChart {...props([item('sma'), item('rsi')])} />);

    expect(drawn.series['SMA 20']).toHaveLength(281);
    expect(drawn.series['RSI 14']).toHaveLength(286);
  });

  // Scenario «Панель MACD».
  it('draws in the panel of MACD its line, the signal and the bars of their difference, green over zero and red under', () => {
    render(<PairChart {...props([item('macd')])} />);
    const lines = macd(closes, 12, 26, 9);
    const bars = drawn.series['MACD 12 26 9'] as { value: number; color: string }[];

    expect(drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0])).toEqual([
      'MACD 12 26 9',
    ]);
    expect(last(valuesOf('MACD 12 26 9:MACD'))).toBeCloseTo(last(lines.line)!, 9);
    expect(last(valuesOf('MACD 12 26 9:Сигнал'))).toBeCloseTo(last(lines.signal)!, 9);
    expect(bars).toHaveLength(lines.histogram.filter((value) => value !== null).length);
    bars.forEach((bar) =>
      expect(bar.color).toBe(bar.value >= 0 ? 'rgba(63, 179, 127, 0.5)' : 'rgba(229, 72, 77, 0.5)'),
    );
    expect(bars.some((bar) => bar.value < 0) && bars.some((bar) => bar.value > 0)).toBe(true);
  });

  // Scenario «Уровни RSI» and «Подпись RSI».
  it('draws RSI with the marks of 30 and 70, its name with the period and its last value in the corner', () => {
    render(<PairChart {...props([item('rsi')])} />);
    const values = rsi(closes, 14);

    expect(last(valuesOf('RSI 14'))).toBeCloseTo(last(values)!, 9);
    expect(drawn.lines.map((line) => line.price).sort()).toEqual([30, 70]);
    expect(drawn.paneLabels[1]).toBe(`RSI 14 · ${last(values)!.toFixed(1)}`);
  });

  it('draws Stochastic and Stoch RSI with the marks of 20 and 80, their %K and %D', () => {
    render(<PairChart {...props([item('stochastic'), item('stoch-rsi')])} />);

    expect(drawn.lines.map((line) => line.price).sort()).toEqual([20, 20, 80, 80]);
    expect(drawn.series['Stochastic 14 3 3:%D']).toBeDefined();
    expect(drawn.series['Stochastic 14 3 3']).toBeDefined();
    expect(drawn.series['Stoch RSI 14 14 3 3:%D']).toBeDefined();
  });

  it('draws every panel with the parameters by default', () => {
    render(
      <PairChart
        {...props(
          [
            'rsi',
            'macd',
            'stochastic',
            'stoch-rsi',
            'atr',
            'adx',
            'cci',
            'mfi',
            'obv',
            'williams',
            'roc',
          ].map((id) => item(id)),
        )}
      />,
    );

    expect(drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0])).toEqual([
      'RSI 14',
      'MACD 12 26 9',
      'Stochastic 14 3 3',
      'Stoch RSI 14 14 3 3',
      'ATR 14',
      'ADX 14',
      'CCI 20',
      'MFI 14',
      'OBV',
      'Williams %R 14',
      'ROC 12',
    ]);
    expect(drawn.series['ADX 14:+DI']).toBeDefined();
    expect(drawn.series['ADX 14:−DI']).toBeDefined();
  });

  // Scenario «Период RSI» on the chart: the catalog changes the parameter (task 3.5).
  it('counts RSI again with the period changed, its label «RSI 7»', () => {
    const { rerender } = render(<PairChart {...props([item('rsi')])} />);

    rerender(<PairChart {...props([item('rsi', { period: 7 })])} />);

    expect(drawn.paneLabels[1]).toBe(`RSI 7 · ${last(rsi(closes, 7))!.toFixed(1)}`);
    expect(drawn.series['RSI 14']).toBeUndefined();
    expect(drawn.paneLabels).toHaveLength(2);
  });

  it('keeps the data of one of two SMA 20 when the other is taken off', () => {
    const { rerender } = render(
      <PairChart {...props([item('sma'), item('sma', undefined, 'sma#2')])} />,
    );
    const second = drawn.series['SMA 20#2'];

    rerender(<PairChart {...props([item('sma', undefined, 'sma#2')])} />);

    expect(drawn.series['SMA 20']).toBeUndefined();
    expect(drawn.series['SMA 20#2']).toBe(second);
    expect(drawn.series['SMA 20#2']).toHaveLength(281);
  });

  it('takes a line over the candles off with its series', () => {
    const { rerender } = render(<PairChart {...props([item('bollinger'), item('sma')])} />);
    const series = drawn.liveSeries;

    rerender(<PairChart {...props([item('sma')])} />);

    expect(drawn.series['Боллинджер 20 2']).toBeUndefined();
    expect(drawn.series['SMA 20']).toHaveLength(281);
    expect(drawn.liveSeries).toBe(series - 3);
  });
});

// Change redesign-pair-page, review of group 3: the drawing of the technical indicators.
describe('the technical indicators drawn as the library shows them', () => {
  const candle = (index: number, close: number, step = hour, from = fourteen - 300 * hour) => ({
    openTime: from + index * step,
    open: close,
    high: close + 1,
    low: close - 1,
    close,
    volume: 1_000,
    buyVolume: 500,
  });
  const props = (
    indicators: readonly SetItem[],
    change: Partial<ComponentProps<typeof PairChart>> = {},
  ): ComponentProps<typeof PairChart> => ({
    candles: Array.from({ length: 300 }, (_, index) =>
      candle(index, 100 + 10 * Math.sin(index / 7)),
    ),
    live: null,
    interest: [],
    funding: [],
    marks: [],
    selected: null,
    lines: [],
    onEdge: () => undefined,
    onPick: () => undefined,
    timeframe: '1h',
    indicators,
    ...change,
  });
  const on = (...ids: string[]): SetItem[] => ids.map((id) => ({ key: id, id }));

  // The library scales a panel by the data of its series only: a level drawn as a price line can fall outside it.
  it('keeps the levels 30 and 70 in the scale of RSI that stays between them', () => {
    const zigzag = Array.from({ length: 300 }, (_, index) => candle(index, 100 + (index % 2)));
    render(<PairChart {...props(on('rsi'), { candles: zigzag })} />);
    const values = (drawn.series['RSI 14'] as { value: number }[]).map((point) => point.value);

    expect(Math.min(...values)).toBeGreaterThan(30);
    expect(Math.max(...values)).toBeLessThan(70);
    expect(priceRangeOf('RSI 14')).toEqual({ minValue: 30, maxValue: 70 });
  });

  it('keeps the levels 20 and 80 in the scales of Stochastic and Stoch RSI', () => {
    render(<PairChart {...props(on('stochastic', 'stoch-rsi'))} />);

    for (const key of ['Stochastic 14 3 3', 'Stoch RSI 14 14 3 3']) {
      const provider = drawn.seriesOptions[key]!.autoscaleInfoProvider as (
        base: () => { priceRange: { minValue: number; maxValue: number } },
      ) => { priceRange: { minValue: number; maxValue: number } };
      expect(provider(() => ({ priceRange: { minValue: 40, maxValue: 60 } })).priceRange).toEqual({
        minValue: 20,
        maxValue: 80,
      });
    }
  });

  // The library joins the points around an empty one, and draws the step into a point in the color of the point before.
  it('breaks SuperTrend where it turns: the point before every turn is transparent', () => {
    render(<PairChart {...props(on('supertrend'))} />);
    const points = drawn.series['SuperTrend 10 3'] as { value?: number; color: string }[];
    const sideOf = (color: string) =>
      color === '#3FB37F' ? 'up' : color === '#E5484D' ? 'down' : null;

    const turns = points.flatMap((point, index) => (point.color === transparent ? [index] : []));
    expect(turns.length).toBeGreaterThan(1);
    expect(points.every((point) => point.value !== undefined)).toBe(true);
    turns.forEach((index) => {
      // The sides before and after the transparent point differ: the step from it would cross the candles.
      const before = sideOf(points[index - 1]!.color);
      const after = sideOf(points[index + 1]!.color);
      expect(before).not.toBeNull();
      expect(after).not.toBe(before);
    });
    expect(points.at(-1)!.color).not.toBe(transparent);
  });

  it('makes the point before the live candle transparent when SuperTrend turns on it', () => {
    const base = props(on('supertrend'));
    const lastCandle = base.candles.at(-1)!;
    const { rerender } = render(<PairChart {...base} />);
    const before = drawn.series['SuperTrend 10 3'] as { color: string }[];
    const up = before.at(-1)!.color === '#3FB37F';
    // A close far through the band in force turns the trend on the live candle.
    const close = Number(lastCandle.close) + (up ? -200 : 200);
    rerender(
      <PairChart
        {...base}
        live={{
          ...lastCandle,
          openTime: Number(lastCandle.openTime) + hour,
          close,
          high: Math.max(close, Number(lastCandle.close)) + 1,
          low: Math.min(close, Number(lastCandle.close)) - 1,
          closed: false,
          updatedAt: Number(lastCandle.openTime) + hour + 60_000,
        }}
      />,
    );

    const after = drawn.series['SuperTrend 10 3'] as { color: string }[];
    expect(after.at(-2)!.color).toBe(transparent);
    expect(after.at(-1)!.color).toBe(up ? '#E5484D' : '#3FB37F');
  });

  // The library writes a title on the scale even with the last value off: the names stand in the corner of the candles.
  it('writes the names of the lines over the candles in their corner, and no title on the scale without a value', () => {
    render(<PairChart {...props(on('sma', 'sar', 'ichimoku', 'bollinger'))} />);

    expect(drawn.paneLabels[0]).toBe(
      ['SMA 20', 'Parabolic SAR 0.02 0.2', 'Ichimoku 9 26 52', 'Боллинджер 20 2'].join('\n'),
    );
    Object.values(drawn.seriesOptions)
      .filter((options) => options?.lastValueVisible === false)
      .forEach((options) => expect(options?.title).toBeUndefined());
    expect(drawn.seriesOptions['SMA 20']).toMatchObject({ title: 'SMA 20' });
    expect(drawn.seriesOptions['Tenkan 9']).toMatchObject({ title: 'Tenkan 9' });
  });

  it('writes nothing in the corner of the candles without lines over them', () => {
    const { rerender } = render(<PairChart {...props(on('sma', 'rsi'))} />);

    rerender(<PairChart {...props(on('rsi'))} />);

    expect(drawn.paneLabels[0]).toBeUndefined();
  });

  // Ichimoku with the live candle: the last points put in place, the series not given again.
  it('puts the last points of Ichimoku in place on a tick of the live candle without giving its series again', () => {
    const base = props(on('ichimoku'));
    const lastCandle = base.candles.at(-1)!;
    const live = (close: number) => ({
      ...lastCandle,
      openTime: Number(lastCandle.openTime) + hour,
      close,
      high: close + 1,
      low: close - 1,
      closed: false,
      updatedAt: Number(lastCandle.openTime) + hour + 60_000,
    });
    const { rerender } = render(<PairChart {...base} live={live(100)} />);
    const given = { ...drawn.given };

    rerender(<PairChart {...base} live={live(130)} />);

    expect(drawn.given).toEqual(given);
    const liveTime = (Number(lastCandle.openTime) + hour) / 1000;
    const spanA = drawn.series['Kijun 26:1'] as { time: number }[];
    expect(spanA.at(-1)!.time).toBe(liveTime + 26 * 3600);
    const chikou = drawn.series['Kijun 26:3'] as { time: number; value: number }[];
    expect(chikou.at(-1)).toEqual({ time: liveTime - 26 * 3600, value: 130 });
  });

  // A share: the next candle comes after the night, not an hour after the last one.
  it('leaves no slot of the spans of Ichimoku between the last candle and a live one that comes after a break', () => {
    const base = props(on('ichimoku'));
    const lastCandle = base.candles.at(-1)!;
    const next = Number(lastCandle.openTime) + 16 * hour;
    const { rerender } = render(<PairChart {...base} />);

    rerender(
      <PairChart
        {...base}
        live={{ ...lastCandle, openTime: next, closed: false, updatedAt: next + 60_000 }}
      />,
    );

    const last = Number(lastCandle.openTime) / 1000;
    for (const key of ['Kijun 26:1', 'Kijun 26:2']) {
      const times = (drawn.series[key] as { time: number }[]).map((point) => point.time);
      expect(times.filter((time) => time > last && time < next / 1000)).toEqual([]);
      expect(times.at(-1)).toBe(next / 1000 + 26 * 3600);
    }
  });
});
