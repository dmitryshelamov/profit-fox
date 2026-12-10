import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { ChartCandle, MarketPair } from '@/api/market';
import { drawn, resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { shareIdea } from '@/test/ideas';
import { putIndicators } from '@/test/indicators';
import { share, windowsOfSol } from '@/test/market';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

import { tradingText } from './format';

const hour = 3_600_000;
// Monday 2026-11-30, Moscow time (the zone of the tests).
const mondayAt = (hours: number, minutes = 0) => Date.UTC(2026, 10, 30, hours - 3, minutes);
const tuesdayTen = Date.UTC(2026, 11, 1, 7);

// Three candles of 4h a trading day, 10:00, 14:00 and 18:00 of Moscow, the last ending with the session.
const sessions: ChartCandle[] = Array.from({ length: 3 }, (_, day) =>
  [10, 14, 18].map((open) => ({
    openTime: Date.UTC(2026, 10, 26 + day, open - 3),
    open: 300,
    high: 302,
    low: 299,
    close: 301,
    volume: 10,
    buyVolume: null,
  })),
).flat();

function routes(sber: MarketPair, extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SBER': () => json(sber),
    'GET /api/market/pairs/SBER/chart': () =>
      json({
        symbol: 'SBER',
        timeframe: '4h',
        loading: false,
        candles: sessions,
        funding: [],
        historyEnd: true,
      }),
    'GET /api/market/pairs/SBER/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    ...extra,
  });
}

const sber = (trading: MarketPair['trading']) =>
  share('SBER', 'Сбер Банк', { price: 301.5, turnover24h: 12.4e9, trading });

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Change add-moex-shares, task 9.3: spec market-overview «Страница акции», «График акции» and «Живая свеча акции».
describe('the page of a share of MOEX', () => {
  // Scenario «Страница SBER».
  it('shows the name, «акция MOEX», roubles, the lot, the short and «идут торги» without OI and funding', async () => {
    const requests = routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    expect(await screen.findByLabelText('Название')).toHaveTextContent('Сбер Банк');
    expect(screen.getByLabelText('Вид пары')).toHaveTextContent('акция MOEX');
    expect(screen.getByLabelText('Цена')).toHaveTextContent('301.50 ₽');
    expect(screen.getByLabelText('Лот')).toHaveTextContent('10 шт');
    expect(screen.getByLabelText('Шорт')).toHaveTextContent('шорт разрешён');
    expect(screen.getByLabelText('Торги')).toHaveTextContent('идут торги');
    expect(screen.queryByLabelText('OI')).toBeNull();
    expect(screen.queryByLabelText('Фандинг')).toBeNull();
    expect(screen.queryByLabelText('До выплаты')).toBeNull();
    expect(screen.queryByLabelText('OI под графиком')).toBeNull();
    expect(screen.queryByLabelText('Фандинг под графиком')).toBeNull();
    await waitFor(() => expect(drawn.candles).toHaveLength(9));
    // A share has the volume under its candles, and no buys less sells, open interest or funding.
    expect(drawn.series.volume).toHaveLength(9);
    expect(drawn.series.delta).toBeUndefined();
    expect(drawn.series.interest).toBeUndefined();
    expect(drawn.series.funding).toBeUndefined();
    expect(
      requests.some((request) => new URL(request.url).pathname.endsWith('/open-interest')),
    ).toBe(false);
    // Design.md, decision 12: a share asks nothing of the liquidations (change redesign-pair-page, task 5.6).
    expect(drawn.series.liquidations).toBeUndefined();
    expect(
      requests.some((request) => new URL(request.url).pathname.includes('/liquidations')),
    ).toBe(false);
  });

  // Scenario «Свечи 4h акции»: the candles of the sessions one after another, 18:00 followed by 10:00 of the next day.
  it('draws the candles of the sessions in a row, without room for the night', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await waitFor(() => expect(drawn.candles).toHaveLength(9));
    const times = (drawn.candles as { time: number }[]).map((candle) => candle.time * 1000);
    expect(times.slice(0, 4)).toEqual([
      Date.UTC(2026, 10, 26, 7),
      Date.UTC(2026, 10, 26, 11),
      Date.UTC(2026, 10, 26, 15),
      Date.UTC(2026, 10, 27, 7),
    ]);
  });

  // Scenario «Вечером».
  it('says in the evening that the trading opens on Tuesday at 10:00', async () => {
    routes(sber({ open: false, nextOpen: tuesdayTen }));
    renderApp('/market/SBER?timeframe=4h');

    expect(await screen.findByLabelText('Торги')).toHaveTextContent(
      'торги закрыты · откроются во вторник в 10:00',
    );
    expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent('Торги закрыты');
  });

  // Scenario «Расписание не знает следующего дня».
  it('says only that the trading is closed when the schedule does not know the next day', async () => {
    routes(sber({ open: false, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    expect(await screen.findByLabelText('Торги')).toHaveTextContent(/^торги закрыты$/);
  });

  // Scenario «После закрытия».
  it('says that the trading is closed, not that the update stopped, once the last candle of the session closed', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');
    await screen.findByLabelText('Торги');
    await waitFor(() => expect(FakeEventSource.opened.length).toBeGreaterThan(0));

    act(() =>
      FakeEventSource.last().send('candle', {
        openTime: mondayAt(18),
        open: 300,
        high: 301,
        low: 299,
        close: 300.5,
        volume: 5,
        closed: true,
        updatedAt: mondayAt(19),
      }),
    );

    await waitFor(() =>
      expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent(
        'Торги закрыты',
      ),
    );
    expect(screen.getByRole('status', { name: 'Живая свеча' })).not.toHaveTextContent(
      'остановилось',
    );
  });

  // Third round, finding N2: the minute of the closing auction comes after 19:00, and the closed candle of 18:00 is sent
  // again with it — the chart keeps one candle of the window, with the close of the auction.
  it('takes a closed candle of the same window sent again as that candle, not as one more', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');
    await waitFor(() => expect(drawn.candles).toHaveLength(9));
    await waitFor(() => expect(FakeEventSource.opened.length).toBeGreaterThan(0));
    const tail = {
      openTime: mondayAt(18),
      open: 300,
      high: 301,
      low: 299,
      volume: 5,
      closed: true,
    };

    act(() =>
      FakeEventSource.last().send('candle', { ...tail, close: 300.5, updatedAt: mondayAt(19) }),
    );
    await waitFor(() => expect(drawn.candles).toHaveLength(10));
    act(() =>
      FakeEventSource.last().send('candle', {
        ...tail,
        high: 301.2,
        close: 301.2,
        volume: 9,
        updatedAt: mondayAt(19) + 4000,
      }),
    );

    await waitFor(() =>
      expect((drawn.candles as { close: number }[]).at(-1)).toMatchObject({ close: 301.2 }),
    );
    expect(drawn.candles).toHaveLength(10);
    expect(screen.getByRole('status', { name: 'Живая свеча' })).toHaveTextContent('Торги закрыты');
  });
});

// Change add-moex-ideas, task 7.2: spec strategy-ideas «Идеи акций в разделе «Идеи»» in the table of the page of a share.
describe('the ideas of a share on its page', () => {
  it('shows prices in roubles, the trading time left with «торги закрыты» and a disabled «Войти»', async () => {
    routes(sber({ open: false, nextOpen: tuesdayTen }), {
      'GET /api/market/pairs/SBER/ideas': () =>
        json({
          items: [shareIdea({ until: tuesdayTen + 3 * hour, tradingClosed: true })],
          total: 1,
          page: 1,
          pageSize: 50,
          filterGone: false,
        }),
    });
    renderApp('/market/SBER?timeframe=4h');

    await screen.findByRole('row', { name: /breakout-long 1h открыта/ });
    await waitFor(() => {
      const row = within(screen.getByRole('row', { name: /breakout-long 1h открыта/ }));
      expect(row.getByText('301.50 ₽')).toBeInTheDocument();
      expect(row.getByText(/открыта · 2 ч торгов · до вт 13:00/)).toBeInTheDocument();
      expect(row.getByText('торги закрыты')).toBeInTheDocument();
      expect(row.getByRole('button', { name: 'Войти SBER' })).toBeDisabled();
    });
  });
});

/** The names of the tabs of the page, without the count of the ideas. */
function tabNames(): string[] {
  return within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
    .getAllByRole('tab')
    .map((tab) => (tab.textContent ?? '').replace(/\s*\d+$/, '').trim());
}

/** The name of the tab open now. */
function openTab(): string {
  return (
    within(screen.getByRole('tablist', { name: 'Вкладки пары' }))
      .getAllByRole('tab')
      .find((item) => item.getAttribute('aria-selected') === 'true')
      ?.textContent?.replace(/\s*\d+$/, '')
      .trim() ?? ''
  );
}

// Change redesign-pair-page, task 1.1: spec pair-page-layout «Раскладка страницы акции» and «Строка управления графиком».
describe('the layout of the page of a share of MOEX', () => {
  // Scenario «Вкладки акции».
  it('has two tabs, «Идеи» and «Окна», under the chart', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await screen.findByLabelText('Название');
    await screen.findByRole('tablist', { name: 'Вкладки пары' });
    expect(tabNames()).toEqual(['Идеи', 'Окна']);
    expect(follows(screen.getByRole('region', { name: 'График' }), tablist())).toBe(true);
  });

  // Scenario «Адрес с вкладкой пары».
  it('opens «Идеи» when the address names the tab «Фандинг» of a pair', async () => {
    routes(sber({ open: true, nextOpen: null }));
    const { history } = renderApp('/market/SBER?timeframe=4h&tab=funding');

    await screen.findByLabelText('Название');
    await waitFor(() => expect(openTab()).toBe('Идеи'));
    expect(screen.getByRole('tabpanel', { name: 'Идеи' })).toBeInTheDocument();
    await waitFor(() => expect(history.location.search).not.toContain('tab='));
  });

  it('opens «Окна» of the address', async () => {
    routes(sber({ open: true, nextOpen: null }));
    const { history } = renderApp('/market/SBER?timeframe=4h&tab=windows');

    // The tab is checked once the share answered: it stays after the answer, not only before it.
    await screen.findByLabelText('Название');
    expect(openTab()).toBe('Окна');
    expect(history.location.search).toContain('tab=windows');
  });

  // Scenario «Акция» of «Строка управления графиком».
  it('has «Индикаторы» and the timeframe in the row of the chart, and no «Лонг» and «Шорт»', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await screen.findByLabelText('Название');
    const controls = within(screen.getByRole('toolbar', { name: 'Управление графиком' }));
    expect(controls.getByRole('button', { name: /^Индикаторы/ })).toBeInTheDocument();
    expect(controls.getByRole('radiogroup', { name: 'Таймфрейм' })).toBeInTheDocument();
    expect(controls.queryByRole('button', { name: 'Лонг' })).toBeNull();
    expect(controls.queryByRole('button', { name: 'Шорт' })).toBeNull();
  });

  it('has the same three blocks in the column, and no tiles of liquidations and longs', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await screen.findByLabelText('Название');
    const column = screen.getByRole('complementary', { name: 'Колонка пары' });
    expect(
      within(column)
        .getAllByRole('region')
        .map((block) => block.getAttribute('aria-label')),
    ).toEqual(['Сводка за 24 ч', 'Ключевые уровни', 'Индикаторы сейчас']);
    expect(screen.queryByLabelText('Ликвидации 24 ч')).toBeNull();
    expect(screen.queryByLabelText('Лонги / шорты')).toBeNull();
  });

  function tablist() {
    return screen.getByRole('tablist', { name: 'Вкладки пары' });
  }

  function follows(first: Element, second: Element): boolean {
    return Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING);
  }
});

describe('the words of the state of the trading', () => {
  it('names the day and the time of the next open in the zone of the browser', () => {
    expect(tradingText({ open: true })).toBe('идут торги');
    expect(tradingText({ open: false, nextOpen: tuesdayTen })).toBe(
      'торги закрыты · откроются во вторник в 10:00',
    );
    expect(tradingText({ open: false, nextOpen: tuesdayTen + 3 * 24 * hour })).toBe(
      'торги закрыты · откроются в пятницу в 10:00',
    );
    expect(tradingText({ open: false, nextOpen: null })).toBe('торги закрыты');
  });
});

// Change add-pair-window-stats, task 4.1; change redesign-pair-page, task 4.7: spec pair-windows «Окна акции» — «Строки
// акции».
describe('the windows of a share of MOEX', () => {
  it('shows the rows of the price, the turnover, the volume, the share of buys and the net buys, and no others', async () => {
    const windows = windowsOfSol().map((window) => ({
      ...window,
      openInterestChange: null,
      fundingSum: null,
      status: null,
    }));
    routes(share('SBER', 'Сбер Банк', { price: 301.5, turnover24h: 12.4e9, windows }));
    renderApp('/market/SBER?timeframe=4h&tab=windows');

    const table = await screen.findByRole('table', { name: 'Окна пары' });
    expect(
      within(table)
        .getAllByRole('rowheader')
        .map((cell) => cell.textContent),
    ).toEqual(['Цена', 'Оборот, ₽', 'Объём', 'Доля покупок', 'Чистые покупки, ₽']);
    expect(within(table).getAllByRole('columnheader')).toHaveLength(11);
    expect(screen.queryByLabelText('OI')).toBeNull();
  });
});

// Change redesign-pair-page, task 4.9: spec pair-page-layout «Раскладка страницы акции» — the summary of a share has no
// rows about the open interest and the funding, and no status, which is by the open interest.
describe('the summary of 24 hours of a share of MOEX', () => {
  it('shows the price and the net buys of the day, without a status', async () => {
    const windows = windowsOfSol().map((window) => ({
      ...window,
      openInterestChange: null,
      fundingSum: null,
      status: null,
    }));
    routes(share('SBER', 'Сбер Банк', { price: 301.5, turnover24h: 12.4e9, windows }));
    renderApp('/market/SBER?timeframe=4h');

    // The body of the page is made again once the pair answers as a share: the block is asked anew.
    const summary = () =>
      within(screen.getByRole('complementary', { name: 'Колонка пары' })).getByRole('region', {
        name: 'Сводка за 24 ч',
      });
    await waitFor(() => expect(within(summary()).queryAllByRole('term')).not.toHaveLength(0));
    expect(
      within(summary())
        .getAllByRole('term')
        .map((term) => [term.textContent, term.nextElementSibling?.textContent]),
    ).toEqual([
      ['Цена', '+4.37 %'],
      ['Чистые покупки', '+124 млн ₽'],
    ]);
    expect(within(summary()).queryByLabelText('Статус за 24 ч')).toBeNull();
  });
});

// Change redesign-pair-page, task 2.7: spec pair-indicators «Каталог акции», «Шаблоны».
describe('the indicators of the chart of a share', () => {
  const panelNames = () => drawn.paneLabels.slice(1).map((label) => label?.split(' · ')[0]);

  // Scenario «Набор пары на акции», with «CVD» in place of RSI, which comes with the technical indicators (task 3.4).
  it('draws of the set of a pair only what a share has, and counts that on the button', async () => {
    putIndicators('volume', 'interest', 'cvd');
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await waitFor(() => expect(drawn.candles).toHaveLength(9));
    expect(panelNames()).toEqual(['Объём']);
    expect(drawn.series.interest).toBeUndefined();
    expect(drawn.series.cvd).toBeUndefined();
    expect(screen.getByRole('toolbar', { name: 'Управление графиком' })).toHaveTextContent(
      'Индикаторы · 1',
    );
  });

  // Scenario «Набор пары на акции».
  it('draws «Объём» and RSI of «Объём», «OI» and RSI on a share, «Индикаторы · 2» on the button', async () => {
    putIndicators('volume', 'interest', 'rsi');
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');

    await waitFor(() => expect(drawn.candles).toHaveLength(9));
    expect(panelNames()).toEqual(['Объём', 'RSI 14']);
    expect(drawn.series.interest).toBeUndefined();
    expect(screen.getByRole('toolbar', { name: 'Управление графиком' })).toHaveTextContent(
      'Индикаторы · 2',
    );
  });

  // Scenario «Шаблон на акции».
  it('puts on only «Объём» of «Охота за ликвидациями»', async () => {
    routes(sber({ open: true, nextOpen: null }));
    renderApp('/market/SBER?timeframe=4h');
    await waitFor(() => expect(drawn.candles).toHaveLength(9));

    await userEvent.click(
      within(screen.getByRole('toolbar', { name: 'Управление графиком' })).getByRole('button', {
        name: /^Индикаторы/,
      }),
    );
    const catalog = screen.getByRole('dialog', { name: 'Индикаторы' });
    await userEvent.click(
      within(within(catalog).getByRole('region', { name: 'Шаблоны' })).getByRole('button', {
        name: /^Охота за ликвидациями/,
      }),
    );

    expect(panelNames()).toEqual(['Объём']);
    expect(screen.getByRole('toolbar', { name: 'Управление графиком' })).toHaveTextContent(
      'Индикаторы · 1',
    );
    expect(within(catalog).queryByRole('listitem', { name: 'OI' })).toBeNull();
  });
});
