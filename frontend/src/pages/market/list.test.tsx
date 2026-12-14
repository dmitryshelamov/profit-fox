import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { fakeApi, json } from '@/test/fakeApi';
import { marketList, marketQueries, pair, share } from '@/test/market';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

function routes(total = 831) {
  return {
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs': marketList(total),
  };
}

const last = (requests: readonly Request[]) => marketQueries(requests).at(-1)!;
const head = (name: string) => screen.getByRole('columnheader', { name: new RegExp(`^${name}`) });

// Spec bench-ui «Сортировка по колонке».
describe('the sort of a list on the server', () => {
  // Scenario «Первое нажатие».
  it('sorts a column of numbers from the largest on the first click and marks only its head', async () => {
    const requests = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    expect(head('Оборот 24 ч')).toHaveAttribute('aria-sort', 'descending');

    await userEvent.click(within(head('Фандинг')).getByRole('button'));

    await waitFor(() => expect(last(requests).get('sort')).toBe('fundingRate'));
    expect(last(requests).get('direction')).toBe('desc');
    expect(head('Фандинг')).toHaveAttribute('aria-sort', 'descending');
    expect(within(head('Фандинг')).getByRole('button')).toHaveTextContent('↓');
    expect(head('Оборот 24 ч')).not.toHaveAttribute('aria-sort');
  });

  // Scenarios «Повторное нажатие» and «Текстовая колонка».
  it('turns the direction on a second click and sorts text from A', async () => {
    const requests = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });

    await userEvent.click(within(head('Оборот 24 ч')).getByRole('button'));
    await screen.findByRole('row', { name: 'P001USDT' });
    expect(last(requests).get('direction')).toBe('asc');
    expect(within(head('Оборот 24 ч')).getByRole('button')).toHaveTextContent('↑');

    await userEvent.click(within(head('Пара')).getByRole('button'));
    await waitFor(() => expect(last(requests).get('sort')).toBe('symbol'));
    expect(last(requests).get('direction')).toBe('asc');
  });

  // Scenario «Выбор после перезагрузки».
  it('keeps the sort of the table in the browser', async () => {
    const requests = fakeApi(routes());
    const first = renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    await userEvent.click(within(head('Фандинг')).getByRole('button'));
    await userEvent.click(within(head('Фандинг')).getByRole('button'));
    await waitFor(() => expect(last(requests).get('direction')).toBe('asc'));
    first.unmount();

    const again = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P001USDT' });
    expect(marketQueries(again)[0]!.get('sort')).toBe('fundingRate');
    expect(marketQueries(again)[0]!.get('direction')).toBe('asc');
  });
});

describe('the choices of «Рынок» kept in the browser', () => {
  it('opens with the search, the timeframe and «Только с идеями» chosen last', async () => {
    const requests = fakeApi(routes());
    const first = renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    await userEvent.type(screen.getByRole('textbox', { name: 'Поиск по символу' }), 'P8');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Таймфрейм идеи' }), '1h');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Только с идеями' }));
    await waitFor(() => expect(last(requests).get('ideasOnly')).toBe('true'));
    first.unmount();

    const again = fakeApi(routes());
    renderApp('/market');
    await waitFor(() => expect(marketQueries(again)).not.toHaveLength(0));
    expect(screen.getByRole('textbox', { name: 'Поиск по символу' })).toHaveValue('P8');
    expect(screen.getByRole('combobox', { name: 'Таймфрейм идеи' })).toHaveValue('1h');
    expect(screen.getByRole('checkbox', { name: 'Только с идеями' })).toBeChecked();
    const query = marketQueries(again)[0]!;
    expect([query.get('search'), query.get('timeframe'), query.get('ideasOnly')]).toEqual([
      'P8',
      '1h',
      'true',
    ]);
  });

  it('starts with no choices when the browser keeps something broken', async () => {
    localStorage.setItem('profit-fox.choices.market', '{not json');
    const requests = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    expect(screen.getByRole('textbox', { name: 'Поиск по символу' })).toHaveValue('');
    expect(marketQueries(requests)[0]!.get('search')).toBeNull();
  });
});

// Spec bench-ui «Страницы списка».
describe('the pages of a list', () => {
  // Scenario «Вторая страница».
  it('shows rows 51 to 100 of 831 on the next page and puts the page in the address', async () => {
    fakeApi(routes());
    const { history } = renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    const pages = screen.getByRole('navigation', { name: 'Страницы' });
    expect(pages).toHaveTextContent('1–50 из 831');

    await userEvent.click(within(pages).getByRole('button', { name: 'Следующая страница' }));

    await screen.findByRole('row', { name: 'P781USDT' });
    expect(pages).toHaveTextContent('51–100 из 831');
    expect(pages).toHaveTextContent('2 из 17');
    expect(history.location.search).toContain('page=2');
  });

  // Scenario «Смена размера».
  it('opens the first of five pages when the size becomes 200 on the third', async () => {
    const requests = fakeApi(routes());
    const { history } = renderApp('/market?page=3');
    await screen.findByRole('row', { name: 'P731USDT' });

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'На странице' }), '200');

    await screen.findByRole('row', { name: 'P632USDT' });
    expect(screen.getByRole('navigation', { name: 'Страницы' })).toHaveTextContent('1 из 5');
    expect(last(requests).get('pageSize')).toBe('200');
    expect(screen.getAllByRole('row')).toHaveLength(201);
    expect(history.location.search).not.toContain('page=');
  });

  // Scenario «Смена сортировки на второй странице».
  it('opens the first page when another column is sorted on the second', async () => {
    const requests = fakeApi(routes());
    const { history } = renderApp('/market?page=2');
    await screen.findByRole('row', { name: 'P781USDT' });

    await userEvent.click(within(head('Цена')).getByRole('button'));

    await waitFor(() => expect(last(requests).get('sort')).toBe('price'));
    expect(last(requests).get('page')).toBe('1');
    expect(history.location.search).not.toContain('page=');
  });

  // Scenario «Последняя страница».
  it('has no next page on page 17 of 17', async () => {
    fakeApi(routes());
    renderApp('/market?page=17');
    await screen.findByRole('row', { name: 'P001USDT' });

    const pages = screen.getByRole('navigation', { name: 'Страницы' });
    expect(pages).toHaveTextContent('801–831 из 831');
    expect(within(pages).getByRole('button', { name: 'Следующая страница' })).toBeDisabled();
    expect(within(pages).getByRole('button', { name: 'Предыдущая страница' })).toBeEnabled();
  });
});

// Spec market-overview «Раздел «Рынок»» (change add-ideas-and-market, task 14.1).
describe('the section «Рынок»', () => {
  afterEach(() => vi.unstubAllGlobals());

  const page =
    (items: unknown[], updatedAt = Date.now()) =>
    () =>
      json({ items, total: items.length, page: 1, pageSize: 50, filterGone: false, updatedAt });

  // Scenario «Строка пары».
  it('shows the price, a green rise and a green badge of a long idea', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([
        pair('SOLUSDT', {
          price: 238.42,
          change24h: 0.0437,
          ideas: [{ strategy: 'breakout-long', timeframe: '1h', side: 'long' }],
        }),
      ]),
    });
    renderApp('/market');

    const row = within(await screen.findByRole('row', { name: 'SOLUSDT' }));
    expect(row.getByText('238.42')).toBeInTheDocument();
    expect(row.getByText('+4.37 %')).toHaveClass('text-ok');
    expect(row.getByText('▲ breakout-long 1h')).toHaveAttribute('data-tone', 'ok');
  });

  // Scenario «Две идеи».
  it('shows the badge of the first idea and «+1»', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([
        pair('XRPUSDT', {
          change24h: -0.01,
          fundingRate: 0.000412,
          ideas: [
            { strategy: 'funding-short', timeframe: '1h', side: 'short' },
            { strategy: 'funding-short', timeframe: '4h', side: 'short' },
          ],
        }),
      ]),
    });
    renderApp('/market');

    const row = within(await screen.findByRole('row', { name: 'XRPUSDT' }));
    expect(row.getByText('▼ funding-short 1h')).toHaveAttribute('data-tone', 'err');
    expect(row.getByText('+1')).toBeInTheDocument();
    expect(row.getByText('-1.00 %')).toHaveClass('text-err');
    expect(row.getByText('0.0412 %')).toHaveClass('text-warn');
  });

  // Scenario «Клик по паре».
  it('opens the page of the pair on a click on its row', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([pair('SOLUSDT')]),
      'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT')),
    });
    const { history } = renderApp('/market');

    await userEvent.click(await screen.findByRole('row', { name: 'SOLUSDT' }));

    await waitFor(() => expect(history.location.pathname).toBe('/market/SOLUSDT'));
  });

  // Scenario «Снимок устарел».
  it('warns that the data are stale when the snapshot is older than three minutes', async () => {
    const updated = Date.now() - 4 * 60_000;
    fakeApi({ ...routes(), 'GET /api/market/pairs': page([pair('SOLUSDT')], updated) });
    renderApp('/market');

    const warning = await screen.findByRole('alert', { name: 'Снимок устарел' });
    expect(warning).toHaveTextContent(
      `Данные устарели: снимок не обновлялся с ${new Date(updated + 3 * 3_600_000).toISOString().slice(11, 19)}`,
    );
  });

  // Task 18.19: the warning comes on an open page once the snapshot gets old, without a new answer of the server.
  it('warns on an open page once the snapshot gets older than three minutes', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const updated = Date.now() - 2 * 60_000;
      fakeApi({ ...routes(), 'GET /api/market/pairs': page([pair('SOLUSDT')], updated) });
      renderApp('/market');
      await screen.findByRole('row', { name: 'SOLUSDT' });
      expect(screen.queryByRole('alert', { name: 'Снимок устарел' })).toBeNull();

      await act(() => vi.advanceTimersByTimeAsync(70_000));

      expect(await screen.findByRole('alert', { name: 'Снимок устарел' })).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });

  it('does not warn about a fresh snapshot and shows when it was taken', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([pair('SOLUSDT')], Date.UTC(2099, 0, 1, 14, 32, 5)),
    });
    renderApp('/market');

    expect(await screen.findByText('обновлено 17:32:05')).toBeInTheDocument();
    expect(screen.queryByRole('alert', { name: 'Снимок устарел' })).toBeNull();
  });

  // Task 18.27: a page past the last one is brought to the last one.
  it('brings a page past the last one to the last one', async () => {
    const requests = fakeApi({ ...routes(), 'GET /api/market/pairs': marketList(831) });
    const { history } = renderApp('/market?page=99');

    const pager = await screen.findByRole('navigation', { name: 'Страницы' });
    await waitFor(() => expect(history.location.search).toContain('page=17'));
    await waitFor(() => expect(pager).toHaveTextContent('801–831 из 831'));
    expect(pager).toHaveTextContent('17 из 17');
    expect(marketQueries(requests).at(-1)!.get('page')).toBe('17');
  });
});

// Change add-moex-shares, task 9.2: spec market-overview «Акции в разделе «Рынок»».
describe('the shares of MOEX in «Рынок»', () => {
  const page = (items: unknown[]) => () =>
    json({
      items,
      total: items.length,
      page: 1,
      pageSize: 50,
      filterGone: false,
      updatedAt: Date.now(),
    });

  // Scenario «Строка акции».
  it('shows the ticker with the name of the company, roubles and dashes of OI and funding', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([
        share('SBER', 'Сбер Банк', { price: 301.5, turnover24h: 12.4e9 }),
        pair('BTCUSDT'),
      ]),
    });
    renderApp('/market');

    const row = within(await screen.findByRole('row', { name: 'SBER' }));
    expect(row.getByText('Сбер Банк')).toBeInTheDocument();
    expect(row.getByText('301.50 ₽')).toBeInTheDocument();
    expect(row.getByText('12.4 млрд ₽')).toBeInTheDocument();
    expect(row.getAllByText('—').length).toBeGreaterThanOrEqual(2);
    expect(row.queryByText(/млн$|тыс$/)).toBeNull();
    expect(row.queryByText(/^0\.\d{4} %$/)).toBeNull();
    const btc = within(screen.getByRole('row', { name: 'BTCUSDT' }));
    expect(btc.getByText('100.00')).toBeInTheDocument();
    expect(btc.queryByText(/₽/)).toBeNull();
  });

  // Scenario «Клик по акции».
  it('opens the page of the share on a click on its row', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([share('SBER', 'Сбер Банк')]),
      'GET /api/market/pairs/SBER': () => json(share('SBER', 'Сбер Банк')),
    });
    const { history } = renderApp('/market');

    await userEvent.click(await screen.findByRole('row', { name: 'SBER' }));

    await waitFor(() => expect(history.location.pathname).toBe('/market/SBER'));
  });

  // The search by name: the text goes to the server, which looks in the ticker and the name.
  it('sends the search «сбер» to the server and says it looks in the names too', async () => {
    const requests = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });

    const search = screen.getByRole('textbox', { name: 'Поиск по символу' });
    expect(search).toHaveAttribute('placeholder', 'Поиск по символу или названию');
    await userEvent.type(search, 'сбер');

    await waitFor(() => expect(last(requests).get('search')).toBe('сбер'));
  });
});

// Change add-pump-events, task 6.1: spec pump-events «Колонка „Памп“ в „Рынке“» and «Галочка „Только пампы“».
describe('the pump in «Рынок»', () => {
  afterEach(() => vi.unstubAllGlobals());

  const snapshot = Date.UTC(2026, 11, 3, 14, 32, 5);
  const page = (items: unknown[]) => () =>
    json({
      items,
      total: items.length,
      page: 1,
      pageSize: 50,
      filterGone: false,
      updatedAt: snapshot,
    });
  const pumped = (symbol: string, ago: number, overrides: Record<string, unknown> = {}) =>
    pair(symbol, {
      updatedAt: snapshot,
      pump: { moment: snapshot - ago, price: 0.00402, rise: 0.34 },
      ...overrides,
    });

  // Scenarios «Значок», «Часы», «Только что» and «Пампа нет».
  it('shows the badge with the rise and the age of the event, and nothing without one', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([
        pumped('FIGHTUSDT', 12 * 60_000),
        pumped('WIFUSDT', (3 * 60 + 20) * 60_000),
        pumped('PEPEUSDT', 40_000),
        pair('BTCUSDT', { updatedAt: snapshot }),
      ]),
    });
    renderApp('/market');

    const cell = async (symbol: string) => {
      const row = await screen.findByRole('row', { name: symbol });
      const index = screen
        .getAllByRole('columnheader')
        .findIndex((head) => head.textContent?.startsWith('Памп'));
      return within(row).getAllByRole('cell')[index]!;
    };
    expect(await cell('FIGHTUSDT')).toHaveTextContent('🚀 +34 % · 12 мин');
    expect(await cell('WIFUSDT')).toHaveTextContent(/· 3 ч$/);
    expect(await cell('PEPEUSDT')).toHaveTextContent(/· сейчас$/);
    expect(await cell('BTCUSDT')).toHaveTextContent(/^$/);
  });

  // Scenario «Подсказка».
  it('tells the time of the event, its price and the change since in the hint of the badge', async () => {
    fakeApi({
      ...routes(),
      'GET /api/market/pairs': page([pumped('FIGHTUSDT', 12 * 60_000, { price: 0.0045 })]),
    });
    renderApp('/market');

    const badge = await screen.findByText('🚀 +34 % · 12 мин');
    // 14:20:05 UTC is 17:20 in the zone of the tests (Europe/Moscow).
    expect(badge).toHaveAttribute('title', '03.12 17:20 · цена 0.00402 · с тех пор +11,9 %');
  });

  it('sorts by the head «Памп» on the server', async () => {
    const requests = fakeApi(routes());
    renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });

    await userEvent.click(within(head('Памп')).getByRole('button'));

    await waitFor(() => expect(last(requests).get('sort')).toBe('pump'));
    expect(last(requests).get('direction')).toBe('desc');
  });

  // Scenario «Галочку ставят».
  it('asks for the pairs with a fresh pump from the first page and counts them', async () => {
    const requests = fakeApi({
      ...routes(),
      'GET /api/market/pairs': (request) =>
        new URL(request.url).searchParams.get('pumpsOnly') === 'true'
          ? page([pumped('AUSDT', 60_000), pumped('BUSDT', 120_000), pumped('CUSDT', 180_000)])()
          : marketList(831)(request),
    });
    const { history } = renderApp('/market?page=3');
    await screen.findByRole('row', { name: 'P731USDT' });

    await userEvent.click(screen.getByRole('checkbox', { name: 'Только пампы' }));

    await screen.findByRole('row', { name: 'AUSDT' });
    expect(last(requests).get('pumpsOnly')).toBe('true');
    expect(last(requests).get('page')).toBe('1');
    expect(screen.getAllByRole('row')).toHaveLength(4);
    expect(screen.getByText('3 пар')).toBeInTheDocument();
    expect(history.location.search).not.toContain('page=');
  });

  // Scenario «Галочка помнится».
  it('keeps «Только пампы» over a reload', async () => {
    const requests = fakeApi(routes());
    const first = renderApp('/market');
    await screen.findByRole('row', { name: 'P831USDT' });
    await userEvent.click(screen.getByRole('checkbox', { name: 'Только пампы' }));
    await waitFor(() => expect(last(requests).get('pumpsOnly')).toBe('true'));
    first.unmount();

    const again = fakeApi(routes());
    renderApp('/market');
    await waitFor(() => expect(marketQueries(again)).not.toHaveLength(0));
    expect(screen.getByRole('checkbox', { name: 'Только пампы' })).toBeChecked();
    expect(marketQueries(again)[0]!.get('pumpsOnly')).toBe('true');
  });

  // Scenario «Пампов нет».
  it('says that there are no fresh pumps instead of rows', async () => {
    localStorage.setItem('profit-fox.choices.market', JSON.stringify({ pumpsOnly: true }));
    fakeApi({ ...routes(), 'GET /api/market/pairs': page([]) });
    renderApp('/market');

    expect(await screen.findByText('Свежих пампов нет')).toBeInTheDocument();
  });

  // Review of add-pump-events, task 9.5: a page past the last one has no rows but the pumps are there — the page is
  // corrected as without the choice, and the words of an empty list are not shown.
  it('goes back to the last page of the pumps from a page past it', async () => {
    localStorage.setItem('profit-fox.choices.market', JSON.stringify({ pumpsOnly: true }));
    fakeApi({ ...routes(), 'GET /api/market/pairs': marketList(3) });
    renderApp('/market?page=2');

    expect(await screen.findByRole('row', { name: 'P003USDT' })).toBeInTheDocument();
    expect(screen.queryByText('Свежих пампов нет')).not.toBeInTheDocument();
  });
});
