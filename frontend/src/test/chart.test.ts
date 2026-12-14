import { createChart, HistogramSeries, LineSeries, type UTCTimestamp } from 'lightweight-charts';

import { drawn, resetDrawn } from './chart';

beforeEach(() => resetDrawn());

// Change redesign-pair-page: the fake chart behaves as lightweight-charts 5.2 where the page leans on it.
describe('the fake chart of the tests', () => {
  const chart = () => createChart(document.createElement('div'));

  it('throws when a series it does not have is removed, as the library', () => {
    const made = chart();
    const series = made.addSeries(LineSeries, { title: 'SMA 20' });
    made.removeSeries(series);

    expect(() => made.removeSeries(series)).toThrow('Series not found');
  });

  it('takes the price lines of a series removed off with it', () => {
    const made = chart();
    const rsi = made.addSeries(LineSeries, {}, 1);
    rsi.createPriceLine({ price: 30 });
    rsi.createPriceLine({ price: 70 });
    made.addSeries(LineSeries, {}, 2).createPriceLine({ price: 20 });

    made.removeSeries(rsi);

    expect(drawn.lines.map((line) => line.price)).toEqual([20]);
  });

  it('keeps two series of the same title apart', () => {
    const made = chart();
    const first = made.addSeries(LineSeries, { title: 'SMA 20' });
    const second = made.addSeries(LineSeries, { title: 'SMA 20' });
    first.setData([{ time: 1 as UTCTimestamp, value: 10 }]);
    second.setData([{ time: 1 as UTCTimestamp, value: 20 }]);

    made.removeSeries(first);

    expect(drawn.series['SMA 20']).toBeUndefined();
    expect(drawn.series['SMA 20#2']).toEqual([{ time: 1, value: 20 }]);
  });

  it('removes the first pane when there are others, and keeps the only one', () => {
    const made = chart();
    made.addSeries(HistogramSeries, {}, 1);
    expect(() => made.removePane(3)).toThrow('Invalid pane index');

    made.removePane(0);
    expect(made.panes()).toHaveLength(1);

    made.removePane(0);
    expect(made.panes()).toHaveLength(1);
  });

  it('takes an empty pane off with its last series, the first one too, unless it was made to be kept', () => {
    const made = chart();
    const candles = made.addSeries(LineSeries, { title: 'a' });
    const kept = made.addPane(true);
    const series = made.addSeries(LineSeries, {}, kept.paneIndex());

    made.removeSeries(series);
    expect(made.panes()).toHaveLength(2);

    made.removeSeries(candles);
    expect(made.panes()).toHaveLength(1);
  });
});
