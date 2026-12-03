import { act, render } from '@testing-library/react';
import { StrictMode } from 'react';

import { drawn, nextFrame, resetDrawn } from '@/test/chart';

import { PairChart } from './PairChart';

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
