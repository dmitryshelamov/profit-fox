import type { UTCTimestamp } from 'lightweight-charts';

import { cloudPoints, cloudShapes } from './ichimokuCloud';

const at = (time: number) => time as UTCTimestamp;

// Change redesign-pair-page, review of group 3: the cloud of Ichimoku, counted apart from its drawing.
describe('the cloud of Ichimoku', () => {
  it('pairs the spans A and B by their time, those past the last candle too', () => {
    const points = cloudPoints(
      [
        { time: at(10), value: 5 },
        { time: at(20), value: 6 },
        { time: at(90), value: 7 },
      ],
      [
        { time: at(20), value: 4 },
        { time: at(90), value: 8 },
        { time: at(100), value: 9 },
      ],
    );

    expect(points).toEqual([
      { time: 20, a: 6, b: 4 },
      { time: 90, a: 7, b: 8 },
    ]);
  });

  it('fills green where A is over B, red where it is under, and turns the color where they cross', () => {
    const shapes = cloudShapes(
      [
        { time: at(0), a: 10, b: 8 },
        { time: at(1), a: 8, b: 10 },
        { time: at(2), a: 7, b: 11 },
      ],
      (time) => time * 100,
      (price) => price,
    );

    // The first step crosses in its middle: green up to x = 50, red after it; the second is red.
    expect(shapes).toEqual([
      {
        up: true,
        points: [
          [0, 10],
          [50, 9],
          [0, 8],
        ],
      },
      {
        up: false,
        points: [
          [50, 9],
          [100, 8],
          [100, 10],
        ],
      },
      {
        up: false,
        points: [
          [100, 8],
          [200, 7],
          [200, 11],
          [100, 10],
        ],
      },
    ]);
  });

  it('skips a point the chart cannot place', () => {
    const shapes = cloudShapes(
      [
        { time: at(0), a: 10, b: 8 },
        { time: at(1), a: 10, b: 8 },
        { time: at(2), a: 10, b: 8 },
      ],
      (time) => (time === 1 ? null : time * 100),
      (price) => price,
    );

    expect(shapes).toEqual([
      {
        up: true,
        points: [
          [0, 10],
          [200, 10],
          [200, 8],
          [0, 8],
        ],
      },
    ]);
  });
});
