import { screen, waitFor, within } from '@testing-library/react';

import { resetDrawn } from '@/test/chart';
import { FakeEventSource } from '@/test/eventSource';
import { fakeApi, json } from '@/test/fakeApi';
import { pair } from '@/test/market';
import { orderBookOf } from '@/test/orderBook';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

/** The spot of SOLUSDT with the books of scenarios «Спред двух рынков» and «Глубина двух рынков». */
function spotOf(overrides: Record<string, unknown> = {}) {
  return {
    symbol: 'SOLUSDT',
    loading: false,
    spotSymbol: 'SOLUSDT',
    coin: 'SOL',
    basis: -0.00021,
    basisMinute: Date.UTC(2026, 10, 22, 14, 36),
    contractTurnover: 3.1e9,
    spotTurnover: 420e6,
    periods: [],
    interest: [{ symbol: 'SOLUSDT', quote: 'USDT', coins: 4_784_000, usd: 1.14e9, share: null }],
    spotSpread: 0.000169,
    spotDepth: 910_000 + 880_000,
    spotReach: null,
    contractSpread: 0.000042,
    contractDepth: 11_500_000 + 21_400_000,
    contractReach: null,
    ...overrides,
  };
}

function routes(spot: unknown) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT', { price: 238.42 })),
    'GET /api/market/pairs/SOLUSDT/chart': () =>
      json({
        symbol: 'SOLUSDT',
        timeframe: '1h',
        loading: false,
        candles: [],
        funding: [],
        historyEnd: true,
      }),
    'GET /api/market/pairs/SOLUSDT/ideas': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/market/pairs/SOLUSDT/order-book': () => json(orderBookOf()),
    'GET /api/market/pairs/SOLUSDT/spot': () => json(spot),
  });
}

/** The tile of the tab «Спот и монета» named `name`: its value and the line under it. */
async function tile(name: string): Promise<[string, string]> {
  const panel = await screen.findByRole('tabpanel', { name: 'Спот и монета' });
  const group = await within(panel).findByRole('group', { name });
  const [, value, note] = [...group.children].map((child) => child.textContent ?? '');
  return [value ?? '', note ?? ''];
}

beforeEach(() => {
  resetDrawn();
  FakeEventSource.reset();
  vi.stubGlobal('EventSource', FakeEventSource);
});

afterEach(() => vi.unstubAllGlobals());

// Change add-pair-order-book, task 4.5: spec pair-spot «Спред спота» and «Глубина спота», mockup 42.
describe('the spread and the depth of the spot', () => {
  it('stands the five tiles of mockup 42 in their order', async () => {
    routes(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    const panel = await screen.findByRole('tabpanel', { name: 'Спот и монета' });
    await waitFor(() =>
      expect(
        within(panel)
          .getAllByRole('group')
          .map((group) => group.getAttribute('aria-label')),
      ).toEqual([
        'Базис, фьючерс − спот',
        'Оборот, фьючерс / спот',
        'Спред спота',
        'Глубина спота ±1 %',
        'OI по монете, Bybit',
      ]),
    );
  });

  // Scenario «Спред двух рынков».
  it('writes the spread of the spot and under it that of the contract', async () => {
    routes(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    expect(await tile('Спред спота')).toEqual(['0.02 %', 'фьючерса 0.004 %']);
  });

  // Scenario «Книга спота не пришла».
  it('writes a dash for a book of the spot that did not come, and the other tiles and the table', async () => {
    routes(spotOf({ spotSpread: null, spotDepth: null }));
    renderApp('/market/SOLUSDT?tab=spot');

    expect(await tile('Спред спота')).toEqual(['—', 'фьючерса 0.004 %']);
    expect((await tile('Глубина спота ±1 %'))[0]).toBe('—');
    expect((await tile('Оборот, фьючерс / спот'))[0]).toBe('×7.4');
    expect(
      screen.getByRole('table', { name: 'Чистые покупки: фьючерс и спот' }),
    ).toBeInTheDocument();
  });

  // Scenario «Глубина двух рынков».
  it('writes the depth of 1 % of the spot and under it that of the contract', async () => {
    routes(spotOf());
    renderApp('/market/SOLUSDT?tab=spot');

    expect(await tile('Глубина спота ±1 %')).toEqual(['1.8 млн $', 'фьючерса 32.9 млн $']);
  });

  // Scenario «Книга контракта короче полосы».
  it('writes the reach of a book that does not reach 1 % in place of its depth', async () => {
    routes(spotOf({ contractDepth: null, contractReach: 0.0021, spotReach: null }));
    renderApp('/market/SOLUSDT?tab=spot');

    expect(await tile('Глубина спота ±1 %')).toEqual(['1.8 млн $', 'фьючерса: книга до ±0.21 %']);
  });

  // Tightening of the second review: scenario «У монеты нет спота» of spec «Спред спота» — no tile.
  it('has no tiles of the spot for a coin without a spot pair', async () => {
    routes(spotOf({ spotSymbol: null, spotSpread: null, spotDepth: null }));
    renderApp('/market/SOLUSDT?tab=spot');

    const panel = await screen.findByRole('tabpanel', { name: 'Спот и монета' });
    await within(panel).findByText('У монеты нет спота на Bybit');
    expect(within(panel).queryByRole('group', { name: 'Спред спота' })).toBeNull();
    expect(within(panel).queryByRole('group', { name: 'Глубина спота ±1 %' })).toBeNull();
  });

  it('writes the reach of the spot in place of its depth too', async () => {
    routes(spotOf({ spotDepth: null, spotReach: 0.005 }));
    renderApp('/market/SOLUSDT?tab=spot');

    expect((await tile('Глубина спота ±1 %'))[0]).toBe('книга до ±0.5 %');
  });
});
