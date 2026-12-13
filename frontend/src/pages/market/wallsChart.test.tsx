import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { UTCTimestamp } from 'lightweight-charts';

import type { BookWall, ChartCandle, ChartWall } from '@/api/market';
import { chartColors } from '@/preview/CandleChart';
import { drawn, resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { putIndicators } from '@/test/indicators';
import { pair } from '@/test/market';
import { bookNow, endedWall, orderBookOf, wall, wallsPageOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

import { momentText } from './format';
import { addIndicator, type SetItem } from './indicators/catalog';
import { WallCard, wallCardDollars, wallCardHeight } from './pair/WallCard';
import {
  hiddenCancelledKey,
  placeTime,
  wallColor,
  wallSegments,
  WallSegmentsPrimitive,
  wallWidth,
} from './pair/wallSegments';

const hour = 3_600_000;

function candlesBefore(before: number, count: number): ChartCandle[] {
  return Array.from({ length: count }, (_, index) => ({
    openTime: before - (count - index) * hour,
    open: 237,
    high: 239,
    low: 236,
    close: 238,
    volume: 10,
    buyVolume: 6,
  }));
}

/** A wall on the chart as the API gives it: from the candle `from` to the candle `until`, null while it stands. */
function chartWall(item: ChartWall['wall'], from: number, until: number | null = null): ChartWall {
  return { time: from, until, wall: item };
}

/** The walls of the first page of the chart: an ask of 2.4 million standing, a bid cancelled. */
const firstWalls = [
  chartWall(wall('ask', 246.5, 2_400_000, 180), bookNow - 3 * hour),
  chartWall(
    endedWall('bid', 233, 1_000_000, 300, 120, 'cancelled'),
    bookNow - 5 * hour,
    bookNow - 3 * hour,
  ),
];

function wallsRoute(): FakeRoute {
  return (request) => {
    const before = new URL(request.url).searchParams.get('before');
    return json({
      symbol: 'SOLUSDT',
      timeframe: '1h',
      wallThreshold: 812_400,
      walls:
        before === null
          ? firstWalls
          : [
              chartWall(
                endedWall('ask', 250, 900_000, 600, 300, 'filled'),
                Number(before) - 10 * hour,
                Number(before) - 5 * hour,
              ),
            ],
    });
  };
}

function routes(extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': (request) => {
      const query = new URL(request.url).searchParams;
      const before = Number(query.get('before') ?? bookNow);
      return json({
        symbol: 'SOLUSDT',
        timeframe: query.get('timeframe'),
        loading: false,
        candles: candlesBefore(before, 500),
        funding: [],
        historyEnd: false,
      });
    },
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/order-book': () => json(orderBookOf()),
    'GET /api/market/pairs/SOLUSDT/order-book/walls': () => json(wallsPageOf([])),
    'GET /api/market/pairs/SOLUSDT/chart/walls': wallsRoute(),
    ...extra,
  });
}

/** The walls the primitive of the walls on the chart was given last, after the choice of «Снятые стены». */
const shownWalls = () =>
  (
    Object.values(drawn.primitives).find(
      (primitive) => (primitive as { walls?: unknown }).walls !== undefined,
    ) as { walls: readonly ChartWall[] } | undefined
  )?.walls ?? [];

const onChart = () => screen.queryByRole('group', { name: 'На графике' });

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Change add-pair-order-book, task 6.3: spec pair-indicators «Пункты стакана в каталоге».
describe('the walls in the catalog', () => {
  // Scenario «Десять линий и стены».
  it('adds the walls over ten lines', () => {
    const ids = [
      'sma',
      'sma',
      'sma',
      'ema',
      'ema',
      'ema',
      'bollinger',
      'vwap',
      'donchian',
      'supertrend',
    ];
    const lines: SetItem[] = ids.map((id, index) => {
      const copy = ids.slice(0, index).filter((other) => other === id).length + 1;
      return { key: copy === 1 ? id : `${id}#${copy}`, id };
    });
    expect(addIndicator(lines, 'sar')).toEqual({ refused: 'lines' });

    const result = addIndicator(lines, 'walls');

    expect('set' in result && result.set.some((item) => item.id === 'walls')).toBe(true);
  });
});

// Spec pair-indicators «Стены стакана на графике», «Вид отрезка стены».
describe('the segments of the walls', () => {
  const x = (time: UTCTimestamp) => (Number(time) - bookNow / 1000) / 36 + 800;
  const y = (price: number) => 1000 - price;

  // Scenario «Стена на часовом графике».
  it('stands a wall from the candle it started in to the candle it ended in, on its price', () => {
    const nine = bookNow - 5 * hour;
    const item = chartWall(
      endedWall('ask', 246.5, 1_000_000, 300, 260, 'filled'),
      nine,
      nine + 4 * hour,
    );

    const [segment] = wallSegments([item], 812_400, { x, y, right: 900, hideCancelled: false });

    expect(segment).toMatchObject({
      x1: x((nine / 1000) as UTCTimestamp),
      x2: x(((nine + 4 * hour) / 1000) as UTCTimestamp),
      y: y(246.5),
    });
  });

  // Scenario «Свежая открытая стена».
  it('stands an open wall to the right edge', () => {
    const [segment] = wallSegments(
      [chartWall(wall('bid', 236, 900_000, 6), bookNow - hour)],
      812_400,
      {
        x,
        y,
        right: 900,
        hideCancelled: false,
      },
    );

    expect(segment?.x2).toBe(900);
  });

  // Scenario «Крупная открытая стена покупок».
  it('draws a large open bid green, 6 pixels thick, with its size at the right edge', () => {
    const [segment] = wallSegments(
      [chartWall(wall('bid', 233, 4_100_000, 60), bookNow - hour)],
      800_000,
      {
        x,
        y,
        right: 900,
        hideCancelled: false,
      },
    );

    expect(segment).toMatchObject({ color: chartColors.up, width: 6, label: '4.1 млн' });
  });

  it('is 2, 4 or 6 pixels thick up to two thresholds, up to five and from five', () => {
    expect([1.5, 2, 4.9, 5, 9].map((times) => wallWidth(times * 800_000, 800_000))).toEqual([
      2, 4, 4, 6, 6,
    ]);
  });

  // Scenario «Снятая стена».
  it('draws a cancelled ask yellow, and the asks red, the bids green, the lost and gone paler', () => {
    expect(wallColor(endedWall('ask', 240, 900_000, 60, 30, 'cancelled'))).toBe(chartColors.event);
    expect(wallColor(wall('ask', 240, 900_000))).toBe(chartColors.down);
    expect(wallColor(endedWall('bid', 230, 900_000, 60, 30, 'filled'))).toBe(chartColors.up);
    expect(wallColor(endedWall('bid', 230, 900_000, 60, 30, 'lost'))).toBe(`${chartColors.up}66`);
    expect(wallColor(endedWall('ask', 240, 900_000, 60, 30, 'outOfView'))).toBe(
      `${chartColors.down}66`,
    );
  });

  it('leaves out the cancelled walls when they are hidden, and the ended ones have no label', () => {
    const segments = wallSegments(firstWalls, 812_400, { x, y, right: 900, hideCancelled: true });

    expect(segments.map((segment) => segment.wall.wall.price)).toEqual([246.5]);
    expect(
      wallSegments(firstWalls, 812_400, { x, y, right: 900, hideCancelled: false })[1]?.label,
    ).toBeUndefined();
  });
});

describe('the walls on the chart of a pair', () => {
  it('gives the walls of the chart to their drawing while «Стены стакана» is on', async () => {
    putIndicators('volume', 'walls');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    await waitFor(() => expect(shownWalls()).toHaveLength(2));
  });

  // Scenario «Прокрутка назад»: the walls of an earlier page come with its candles.
  it('reads the walls of an earlier page of the chart with its end', async () => {
    putIndicators('walls');
    const requests = routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));
    const { scrollChart } = await import('@/test/chart');

    await scrollChart({ from: 3, to: 120 });
    act(() => drawn.rangeChange?.({ from: 3, to: 120 }));
    await waitFor(() => expect(drawn.candles).toHaveLength(1000));

    await waitFor(() => expect(shownWalls()).toHaveLength(3));
    expect(
      requests
        .map((request) => new URL(request.url))
        .some((url) => url.pathname.endsWith('/chart/walls') && url.searchParams.has('before')),
    ).toBe(true);
  });
});

// Spec pair-indicators «Ряд «На графике»».
describe('the row «На графике»', () => {
  // Scenario «Спрятать снятые».
  it('hides the cancelled walls and keeps the choice after a reload', async () => {
    putIndicators('walls');
    routes();
    const { unmount } = renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(shownWalls()).toHaveLength(2));
    const row = await screen.findByRole('group', { name: 'На графике' });

    await userEvent.click(within(row).getByRole('button', { name: 'Снятые стены' }));

    await waitFor(() => expect(shownWalls().map((item) => item.wall.status)).toEqual(['standing']));
    expect(within(row).getByRole('button', { name: 'Снятые стены' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    expect(localStorage.getItem(hiddenCancelledKey)).not.toBeNull();
    unmount();
    resetDrawn();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(shownWalls()).toHaveLength(1));
  });

  it('has «Стены стакана», «Снятые стены» and «Карта стакана», the map not on before its piece', async () => {
    putIndicators('walls');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');

    const row = await screen.findByRole('group', { name: 'На графике' });
    expect(
      within(row)
        .getAllByRole('button')
        .map((button) => button.textContent),
    ).toEqual(['Стены стакана', 'Снятые стены', 'Карта стакана']);
    expect(within(row).getByRole('button', { name: 'Стены стакана' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
  });

  // Scenario «Ни одного рисунка стакана».
  it('is not over the chart without the walls and the map in the set', async () => {
    putIndicators('volume');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(drawn.candles).toHaveLength(500));

    expect(onChart()).toBeNull();
  });

  it('takes the walls off the set by its button', async () => {
    putIndicators('walls');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h');
    const row = await screen.findByRole('group', { name: 'На графике' });

    await userEvent.click(within(row).getByRole('button', { name: 'Стены стакана' }));

    await waitFor(() => expect(onChart()).toBeNull());
  });
});

// Spec pair-order-book «Кнопки «На графике»», scenario «Включить стены с вкладки».
describe('the buttons «На графике» of the tab «Стакан»', () => {
  it('puts the walls on the chart, and the catalog shows them on', async () => {
    putIndicators('volume');
    routes();
    renderApp('/market/SOLUSDT?timeframe=1h&tab=book');
    const panel = await screen.findByRole('tabpanel', { name: 'Стакан' });
    const buttons = await within(panel).findByRole('group', { name: 'Стакан на графике' });
    expect(within(buttons).getByRole('button', { name: 'Стены' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );

    await userEvent.click(within(buttons).getByRole('button', { name: 'Стены' }));

    await waitFor(() => expect(shownWalls()).toHaveLength(2));
    expect(within(buttons).getByRole('button', { name: 'Стены' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    const controls = screen.getByRole('toolbar', { name: 'Управление графиком' });
    await userEvent.click(within(controls).getByRole('button', { name: /^Индикаторы/ }));
    const dialog = screen.getByRole('dialog', { name: 'Индикаторы' });
    expect(within(dialog).getByRole('listitem', { name: 'Стены стакана' })).toHaveTextContent(
      'включён',
    );
    // Group 7: the map is on the chart, its button no more off.
    expect(within(buttons).getByRole('button', { name: 'Карта стакана' })).toBeEnabled();
  });
});

// Spec pair-indicators «Карточка стены»; its layout after the owner's word «Да, делать» 2026-12-13.
describe('the card of a wall', () => {
  const card = () => screen.getByRole('dialog', { name: 'Стена' });
  /** The rows of the shares: the name, the dollars and the share of what was placed. */
  const shareRows = () =>
    within(card())
      .getAllByRole('row')
      .map((row) =>
        within(row)
          .getAllByRole('cell')
          .map((cell) => cell.textContent),
      );
  /** The widths of the three parts of the bar, in percents of it. */
  const barWidths = () => {
    const bar = within(card()).getByRole('img', { name: 'Полоса стены' });
    return ['remaining', 'filled', 'cancelled'].map((part) =>
      parseFloat((bar.querySelector(`[data-part="${part}"]`) as HTMLElement).style.width),
    );
  };

  // Scenario «Открытая стена без сделок».
  it('tells an open ask without trades', () => {
    const item = wall('ask', 240, 800_000, 6, {
      placed: 3333,
      remaining: 3333,
      placedUsd: 3333 * 240,
      remainingUsd: 3333 * 240,
    });

    render(<WallCard symbol="SOLUSDT" wall={item} digits={2} />);

    expect(within(card()).getByText('Стена продаж')).toHaveClass('text-err');
    expect(within(card()).getByLabelText('Цена стены')).toHaveTextContent(/^240\.00$/);
    expect(card()).toHaveTextContent('+0.7 % от цены');
    expect(within(card()).getByLabelText('Статус')).toHaveTextContent(/^стоит 6 мин$/);
    expect(shareRows()).toEqual([
      ['Осталось', '0.80 млн $', '100 %'],
      ['Исполнено · 0 сделок', '0 $', '0 %'],
      ['Снято', '0 $', '0 %'],
    ]);
    expect(barWidths()).toEqual([100, 0, 0]);
    expect(card()).toHaveTextContent('Поставлено0.80 млн $ · 3 333 SOL');
    expect(card()).toHaveTextContent(`Bybit · бессрочныйс ${momentText(item.startedAt)}`);
    // The page is of one pair: the card does not repeat it; «Было» is «Поставлено» now.
    expect(card()).not.toHaveTextContent('SOLUSDT');
    expect(card()).not.toHaveTextContent('Было');
  });

  it('writes the side of a bid green', () => {
    render(<WallCard symbol="SOLUSDT" wall={wall('bid', 231, 1_000_000)} digits={2} />);

    expect(within(card()).getByText('Стена покупок')).toHaveClass('text-ok');
  });

  // Owner's word 2026-12-12 «Да, показывать»: an ended wall tells what remained of it, so was = remained + filled +
  // cancelled.
  it('tells what remained of a cancelled wall, its share and its part of the bar', () => {
    const item = endedWall('ask', 240, 1_000_000, 60, 30, 'cancelled', {
      remaining: 500,
      remainingUsd: 120_000,
      cancelled: 1_000_000 / 240 - 500,
      cancelledUsd: 880_000,
    });

    render(<WallCard symbol="SOLUSDT" wall={item} digits={2} />);

    const status = within(card()).getByLabelText('Статус');
    expect(status).toHaveTextContent(/^снята · простояла 30 мин$/);
    expect(status).toHaveClass('text-warn');
    expect(shareRows()).toEqual([
      ['Осталось', '0.12 млн $', '12 %'],
      ['Исполнено · 0 сделок', '0 $', '0 %'],
      ['Снято', '0.88 млн $', '88 %'],
    ]);
    expect(barWidths()).toEqual([12, 0, 88]);
    expect(card()).toHaveTextContent('Поставлено1.00 млн $');
  });

  it('splits the bar of a wall filled in part by its trades', () => {
    const coins = 1_000_000 / 240;
    const item = endedWall('bid', 240, 1_000_000, 60, 12, 'filled', {
      filled: coins * 0.6,
      filledUsd: 600_000,
      cancelled: coins * 0.4,
      cancelledUsd: 400_000,
      fills: 123,
    });

    render(<WallCard symbol="SOLUSDT" wall={item} digits={2} />);

    expect(within(card()).getByLabelText('Статус')).toHaveTextContent(
      /^исполнена · простояла 12 мин$/,
    );
    expect(shareRows()[1]).toEqual(['Исполнено · 123 сделки', '0.60 млн $', '60 %']);
    expect(barWidths()).toEqual([0, 60, 40]);
  });

  // Scenario «Потерянная стена» in the card: the word, its tone and its hint stay.
  it('keeps the hint of a lost wall on its status', () => {
    render(
      <WallCard
        symbol="SOLUSDT"
        wall={endedWall('ask', 240, 1_000_000, 60, 30, 'lost')}
        digits={2}
      />,
    );

    const status = within(card()).getByLabelText('Статус');
    expect(status).toHaveTextContent(/^потеряна · простояла 30 мин$/);
    expect(status).toHaveClass('text-faint');
    expect(status).toHaveAttribute('title', 'сбор книги прерывался, конец стены не виден');
  });

  it('draws no bar for a wall placed at nothing', () => {
    const item = wall('ask', 240, 0, 6, { placed: 0, remaining: 0 });

    render(<WallCard symbol="SOLUSDT" wall={item} digits={2} />);

    expect(within(card()).queryByRole('img', { name: 'Полоса стены' })).toBeNull();
    expect(shareRows().map((row) => row[2])).toEqual(['0 %', '0 %', '0 %']);
  });

  // The service keeps remaining + filled + cancelled = placed; the bar holds should it not.
  it('keeps the bar within its width when the parts are more than was placed', () => {
    const item = wall('ask', 240, 1_000_000, 6, {
      remaining: (1_000_000 / 240) * 1.5,
      remainingUsd: 1_500_000,
      cancelled: (1_000_000 / 240) * 0.5,
      cancelledUsd: 500_000,
    });

    render(<WallCard symbol="SOLUSDT" wall={item} digits={2} />);

    const widths = barWidths();
    expect(widths.reduce((sum, width) => sum + width, 0)).toBeCloseTo(100, 6);
    expect(widths).toEqual([75, 0, 25]);
  });

  // Owner's look at the stand 2026-12-13: «Исполнено 13 тыс $ · 45 %», «Снято 16 тыс $ · 54 %», «Поставлено 30 тыс $» —
  // the parts did not add up to what was placed, nor the shares to 100 %.
  const coins = { placed: 1_000_000, remaining: 3211, filled: 452_842, cancelled: 543_947 };
  const added = (overrides: Partial<BookWall> = {}) =>
    endedWall('bid', 0.0299, 29_900, 90, 60, 'cancelled', {
      ...coins,
      remainingUsd: coins.remaining * 0.0299,
      filledUsd: coins.filled * 0.0299,
      cancelledUsd: coins.cancelled * 0.0299,
      fills: 57,
      distance: -0.073,
      ...overrides,
    });

  // Scenario «Суммы и доли стены сходятся».
  it('writes the parts so that they add up to what was placed, and the shares to 100 %', () => {
    render(<WallCard symbol="FIGHTUSDT" wall={added()} digits={4} />);

    expect(shareRows()).toEqual([
      ['Осталось', '96 $', '0 %'],
      ['Исполнено · 57 сделок', '13.5 тыс $', '45 %'],
      ['Снято', '16.3 тыс $', '55 %'],
    ]);
    expect(card()).toHaveTextContent('Поставлено29.9 тыс $ · 1 000 000 FIGHT');
    // The bar stays exact: its parts are not rounded.
    const [remaining, filled, cancelled] = barWidths();
    expect(remaining).toBeCloseTo(0.3211, 6);
    expect(filled).toBeCloseTo(45.2842, 6);
    expect(cancelled).toBeCloseTo(54.3947, 6);
  });

  // The domain keeps the parts adding up to what was placed; should they not, the card does not fit the shares to 100 %.
  it('gives honest shares of what was placed when the parts do not add up to it', () => {
    render(
      <WallCard symbol="FIGHTUSDT" wall={added({ remaining: 0, remainingUsd: 0 })} digits={4} />,
    );

    expect(shareRows().map((row) => row[2])).toEqual(['0 %', '45 %', '54 %']);
  });

  it('writes the dollars of the card: thousands with one digit, millions with two, less whole', () => {
    expect(
      [
        0, 96.0089, 999, 999.6, 6_499.9, 13_400, 13_449.9, 99_940, 99_960, 100_000, 1_234_000,
        2_500_000_000,
      ].map(wallCardDollars),
    ).toEqual([
      '0 $',
      '96 $',
      '999 $',
      '1.0 тыс $',
      '6.5 тыс $',
      '13.4 тыс $',
      '13.4 тыс $',
      '99.9 тыс $',
      '0.10 млн $',
      '0.10 млн $',
      '1.23 млн $',
      '2.50 млрд $',
    ]);
  });

  // Scenario «Стена дешёвой монеты»: the owner's picture from the production (FIGHTUSDT at 0.031783) had «0.03».
  it('writes the price of a wall of a cheap coin to its last digit', async () => {
    const cheap = chartWall(wall('ask', 0.032712, 12_000, 34, { distance: 0.029 }), bookNow - hour);
    putIndicators('walls');
    routes({
      'GET /api/market/pairs/SOLUSDT/chart/walls': () =>
        json({ symbol: 'SOLUSDT', timeframe: '1h', wallThreshold: 10_000, walls: [cheap] }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(shownWalls()).toHaveLength(1));
    const primitive = Object.values(drawn.primitives).find(
      (item) => (item as { walls?: unknown }).walls !== undefined,
    ) as WallSegmentsPrimitive;
    vi.spyOn(primitive, 'at').mockReturnValue(cheap);

    act(() => drawn.move?.({ point: { x: 100, y: 100 } }));

    await waitFor(() => expect(card()).toHaveTextContent('0.032712'));
    expect(within(card()).getByLabelText('Цена стены')).toHaveTextContent(/^0\.032712$/);
  });

  // The card is taller now: at the bottom of the chart it stands above the edge, not past it.
  it('keeps the card above the bottom edge of the chart', async () => {
    const low = chartWall(wall('bid', 231, 1_000_000, 34), bookNow - hour);
    putIndicators('walls');
    routes({
      'GET /api/market/pairs/SOLUSDT/chart/walls': () =>
        json({ symbol: 'SOLUSDT', timeframe: '1h', wallThreshold: 812_400, walls: [low] }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');
    await waitFor(() => expect(shownWalls()).toHaveLength(1));
    const primitive = Object.values(drawn.primitives).find(
      (item) => (item as { walls?: unknown }).walls !== undefined,
    ) as WallSegmentsPrimitive;
    vi.spyOn(primitive, 'at').mockReturnValue(low);
    const height = parseFloat(screen.getByTestId('chart').style.height);

    act(() => drawn.move?.({ point: { x: 100, y: height - 5 } }));

    const placed = (await screen.findByRole('dialog', { name: 'Стена' })).parentElement!;
    expect(parseFloat(placed.style.top)).toBe(height - wallCardHeight);
  });
});

// Second review of the main session.
describe('the review of the walls on the chart', () => {
  // Finding A: an open wall gone from the first page read again is gone; an ended one stays.
  it('drops an open wall the first page read again no longer has, and keeps an ended one', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const fresh = chartWall(wall('bid', 231, 1_000_000, 10), bookNow - hour);
      const ended = chartWall(
        endedWall('ask', 249, 1_000_000, 300, 120, 'filled'),
        bookNow - 5 * hour,
        bookNow - 3 * hour,
      );
      let walls = [fresh, ended, ...firstWalls];
      putIndicators('walls');
      routes({
        'GET /api/market/pairs/SOLUSDT/chart/walls': () =>
          json({ symbol: 'SOLUSDT', timeframe: '1h', wallThreshold: 812_400, walls }),
      });
      renderApp('/market/SOLUSDT?timeframe=1h');
      await waitFor(() => expect(shownWalls()).toHaveLength(4));

      walls = [...firstWalls];
      await act(() => vi.advanceTimersByTimeAsync(15_100));

      await waitFor(() => expect(shownWalls().map((item) => item.wall.price)).not.toContain(231));
      expect(shownWalls().map((item) => item.wall.price)).toContain(249);
    } finally {
      vi.useRealTimers();
    }
  });

  // Finding B: a wall that started before the first candle stands from the left edge; a time between candles takes the
  // next candle, one past the last the last.
  it('places a time before the first candle at the first, between candles at the next, past the last at the last', () => {
    const times = [1000, 2000, 3000];
    const at = (index: number) => index * 10;

    expect([500, 1000, 1500, 3000, 9000].map((time) => placeTime(times, time, at))).toEqual([
      0, 0, 10, 20, 20,
    ]);
    expect(placeTime([], 1000, at)).toBeNull();
  });

  it('draws an open wall started before the loaded candles from the left edge', () => {
    const times = [bookNow - 2 * hour, bookNow - hour].map((time) => time / 1000);
    const [segment] = wallSegments(
      [chartWall(wall('bid', 233, 2_000_000, 2 * 24 * 60), bookNow - 48 * hour)],
      812_400,
      {
        x: (time) => placeTime(times, Number(time), (index) => 100 + index * 10),
        y: (price) => 1000 - price,
        right: 900,
        hideCancelled: false,
      },
    );

    expect(segment).toMatchObject({ x1: 100, x2: 900 });
  });

  // Finding E: no more than 300 segments on the screen, the largest staying; those off the screen do not count.
  it('draws the 300 largest of the segments on the screen', () => {
    const walls = Array.from({ length: 350 }, (_, index) =>
      chartWall(wall('ask', 240 + index / 100, 900_000 + index * 1000, 60), bookNow - hour),
    );
    const off = chartWall(
      wall('ask', 300, 90_000_000, 60),
      bookNow - 900 * hour,
      bookNow - 800 * hour,
    );

    const segments = wallSegments([...walls, off], 812_400, {
      x: (time) => (Number(time) * 1000 >= bookNow - 10 * hour ? 500 : -100),
      y: (price) => 1000 - price,
      right: 900,
      hideCancelled: false,
    });

    expect(segments).toHaveLength(300);
    expect(Math.min(...segments.map((segment) => Number(segment.wall.wall.size)))).toBe(
      900_000 + 50 * 1000,
    );
  });
});

// Stand of group 8, owner's word «да» 2026-12-13: the labels of neighbouring open walls fell on each other and on the
// lines (a market maker's ladder 1–3 px apart on 1h); of labels that would overlap, that of the larger wall stays, on equal
// sizes that of the wall nearer the price; each is written on a backing of the colour of the chart.
describe('the labels of neighbouring walls', () => {
  // 1 pixel a cent from 240.
  const y = (price: number) => Math.round((250 - price) * 100);
  const x = () => 0;
  const labelled = (items: readonly ChartWall[]) =>
    wallSegments(items, 812_400, { x, y, right: 900, hideCancelled: false })
      .filter((segment) => segment.label !== undefined)
      .map((segment) => Number(segment.wall.wall.price));

  // Scenario «Соседние стены».
  it('keeps one label of four walls 2 pixels apart, that of the largest', () => {
    const ladder = [
      wall('ask', 58.55, 2_100_000, 10),
      wall('ask', 58.57, 2_800_000, 10),
      wall('ask', 58.59, 2_400_000, 10),
      wall('ask', 58.62, 2_200_000, 10),
    ].map((item) => chartWall(item, bookNow - hour));

    expect(labelled(ladder)).toEqual([58.57]);
  });

  it('keeps both labels of two walls 40 pixels apart', () => {
    const apart = [wall('ask', 240.0, 2_000_000, 10), wall('ask', 240.4, 3_000_000, 10)].map(
      (item) => chartWall(item, bookNow - hour),
    );

    expect(labelled(apart).sort()).toEqual([240.0, 240.4]);
  });

  it('keeps the label of the larger of a bid and an ask side by side, of the nearer to the price on equal sizes', () => {
    const sides = [wall('bid', 238.0, 2_000_000, 10), wall('ask', 238.03, 2_600_000, 10)].map(
      (item) => chartWall(item, bookNow - hour),
    );
    const equal = [wall('bid', 238.0, 2_000_000, 10), wall('ask', 238.03, 2_000_000, 10)].map(
      (item) => chartWall(item, bookNow - hour),
    );

    expect(labelled(sides)).toEqual([238.03]);
    // The mid is 238.42: the ask at 238.03 is nearer than the bid at 238.00.
    expect(labelled(equal)).toEqual([238.03]);
  });

  it('writes a label on a backing of the colour of the chart', () => {
    const painted: { op: string; style: string }[] = [];
    let style = '';
    const context = {
      set fillStyle(value: string) {
        style = value;
      },
      font: '',
      textAlign: '',
      textBaseline: '',
      measureText: () => ({ width: 30 }),
      fillRect: () => painted.push({ op: 'rect', style }),
      fillText: () => painted.push({ op: 'text', style }),
    };
    const primitive = new WallSegmentsPrimitive();
    primitive.attached({
      chart: { timeScale: () => ({ logicalToCoordinate: (index: number) => index * 10 }) },
      series: {
        data: () => [{ time: (bookNow - hour) / 1000 }],
        priceToCoordinate: (price: number) => y(price),
      },
      requestUpdate: () => undefined,
    } as never);
    primitive.setWalls({
      threshold: 812_400,
      hideCancelled: false,
      items: [chartWall(wall('ask', 240, 2_000_000, 10), bookNow - hour)],
    });

    primitive
      .paneViews()[0]!
      .renderer()!
      .draw({
        useMediaCoordinateSpace: (paint: (scope: unknown) => void) =>
          paint({ context, mediaSize: { width: 900, height: 400 } }),
      } as never);

    const text = painted.findIndex((item) => item.op === 'text');
    expect(text).toBeGreaterThan(0);
    expect(painted[text - 1]).toEqual({ op: 'rect', style: `${chartColors.background}CC` });
  });
});
