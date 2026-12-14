import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Candidate, CandidateFunnel, CandidateSummary } from '@/api/candidates';
import { fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { idea, ideaPage, scannerState } from '@/test/ideas';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

const funnel = (overrides: Partial<CandidateFunnel> = {}): CandidateFunnel => ({
  ideas: 10,
  groups: 8,
  pending: 0,
  admitted: 5,
  skipped: 3,
  duplicates: 2,
  conflicts: 0,
  late: 0,
  waiting: 0,
  filled: 4,
  unfilled: 1,
  expired: 0,
  open: 0,
  closed: 3,
  insufficient: 1,
  wins: 2,
  fillRate: 0.8,
  sumNet: 9.5,
  meanNet: 3.17,
  meanNetBps: 12.5,
  meanNetR: 0.4,
  sumNetAfterReserve: 7.5,
  ...overrides,
});

const at = Date.UTC(2026, 10, 22, 13);

function candidate(overrides: Partial<Candidate> = {}): Candidate {
  return {
    ideaId: 'idea-sol',
    symbol: 'SOLUSDT',
    strategyId: 'strategy-breakout',
    strategy: 'breakout-long',
    strategyVersion: 7,
    timeframe: '1h',
    side: 'long',
    moment: at,
    availableAt: at,
    score: 1,
    profileVersion: 'p1',
    decision: 'admitted',
    reasonCode: null,
    reason: null,
    decidedAt: at,
    representativeId: null,
    related: [],
    state: 'closed',
    attempt: null,
    ...overrides,
  };
}

const closedAttempt = {
  id: 'a1',
  state: 'closed',
  exiting: false,
  exitReason: 'target',
  entryPrice: 236.1,
  exitPrice: 245.5,
  net: 4.25,
  netBps: 18.5,
  netR: 0.62,
  entryExchangeAt: at,
} as unknown as Candidate['attempt'];

function summary(overrides: Partial<CandidateSummary> = {}): CandidateSummary {
  return {
    pilot: { enabled: true, live: true, worker: 'worker-a', version: 'v1', reportedAt: at },
    versions: ['v1'],
    funnel: funnel(),
    byVersion: [{ version: 'v1', funnel: funnel() }],
    rows: [],
    reasons: [{ code: 'spread', reason: 'Спред шире допустимого', count: 3 }],
    ...overrides,
  };
}

function routes(items: Candidate[], sum: CandidateSummary, extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/ideas/state': () => json(scannerState()),
    'GET /api/ideas': ideaPage([idea()]),
    'GET /api/ideas/candidates': () => json({ items, total: items.length, page: 1, pageSize: 50 }),
    'GET /api/ideas/candidates/summary': () => json(sum),
    'GET /api/market/pairs/SOLUSDT': () => json({ symbol: 'SOLUSDT', ideas: [] }),
    ...extra,
  });
}

// Change add-idea-candidate-shadow, spec «Журнал и сводка во вкладке «Кандидаты»».
describe('the tab «Кандидаты»', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('says the collection is off and that every position is virtual', async () => {
    routes(
      [],
      summary({
        pilot: { enabled: false, live: false, worker: null, version: null, reportedAt: null },
      }),
    );
    renderApp('/ideas?tab=candidates');

    const status = await screen.findByRole('status', { name: 'Сбор кандидатов' });
    expect(status).toHaveTextContent('Сбор выключен');
    expect(status).toHaveTextContent('Candidates:Enabled');
    expect(screen.getByText(/виртуальные: реальных заявок нет/)).toBeInTheDocument();
    expect(await screen.findByText(/сбор выключен, кандидаты не записываются/)).toBeInTheDocument();
  });

  it('says an enabled pilot has no candidates yet', async () => {
    routes([], summary({ funnel: funnel({ ideas: 0 }) }));
    renderApp('/ideas?tab=candidates');

    expect(await screen.findByText(/Сбор идёт, версия v1/)).toBeInTheDocument();
    expect(await screen.findByText(/Сбор идёт, но кандидатов/)).toBeInTheDocument();
  });

  it('warns when the collection is on but nobody holds it', async () => {
    routes(
      [],
      summary({
        pilot: { enabled: true, live: false, worker: 'w', version: 'v1', reportedAt: at },
      }),
    );
    renderApp('/ideas?tab=candidates');

    expect(await screen.findByRole('status', { name: 'Сбор кандидатов' })).toHaveTextContent(
      'никто не ведёт',
    );
  });

  it('is reachable from the empty state of the section', async () => {
    routes([], summary(), {
      'GET /api/ideas/state': () => json(scannerState({ open: 0, closed: 0 })),
    });
    renderApp('/ideas');

    await userEvent.click(await screen.findByRole('button', { name: 'Кандидаты' }));
    expect(await screen.findByRole('tab', { name: 'Кандидаты' })).toHaveAttribute(
      'aria-selected',
      'true',
    );
  });

  it('shows the reason of a rejected row and no result', async () => {
    routes(
      [
        candidate({
          state: 'rejected',
          decision: 'skipped',
          reason: 'Спред шире допустимого',
        }),
      ],
      summary(),
    );
    renderApp('/ideas?tab=candidates');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(within(row).getByText('Пропущена')).toBeInTheDocument();
    expect(within(row).getByText('Спред шире допустимого')).toBeInTheDocument();
    expect(within(row).getByText('Отклонена')).toBeInTheDocument();
  });

  it('shows the net, bps and R of a closed position and the denominators of the funnel', async () => {
    routes([candidate({ attempt: closedAttempt })], summary());
    renderApp('/ideas?tab=candidates');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(within(row).getByText('+4.25 USDT')).toBeInTheDocument();
    expect(within(row).getByText(/\+18\.50 bps · \+0\.62 R/)).toBeInTheDocument();
    expect(within(row).getByText('по цели')).toBeInTheDocument();

    expect(screen.getByText(/Исполнено 4 из 5 допусков, доля 80\.0 %/)).toBeInTheDocument();
    expect(screen.getByText(/по 3 завершённым позициям с полными данными/)).toBeInTheDocument();
    expect(screen.getByText(/Допущено 5 из 8 групп/)).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'По версиям правила' })).toBeInTheDocument();
    expect(screen.getByText('Спред шире допустимого')).toBeInTheDocument();
  });

  it('says «Недостаточно данных» for an insufficient position, not nought', async () => {
    routes(
      [
        candidate({
          state: 'insufficient',
          attempt: {
            ...closedAttempt,
            state: 'closed',
            net: null,
            netBps: null,
            netR: null,
          } as never,
        }),
      ],
      summary(),
    );
    renderApp('/ideas?tab=candidates');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(within(row).getAllByText('Недостаточно данных')).not.toHaveLength(0);
    expect(row).not.toHaveTextContent('0.00');
  });

  // Change use-live-book-in-candidate-pilot, task 5.2 (spec «Решение объяснимо оператору»).
  it('unfolds the trade of the trigger and the books of the decision, the entry and the exit', async () => {
    const book = (bid: number, ask: number, exchangeAt: number) => ({
      exchangeAt,
      receivedAt: exchangeAt + 40,
      bids: [
        { price: bid, size: 1.5 },
        { price: bid - 0.01, size: 3 },
      ],
      asks: [
        { price: ask, size: 2 },
        { price: ask + 0.01, size: 4 },
      ],
    });
    const attempt = {
      ...closedAttempt,
      exitReason: 'stop',
      triggerAt: Date.UTC(2026, 10, 22, 14, 5, 7),
      triggerPrice: 230.4,
      watchedUntil: Date.UTC(2026, 10, 22, 14, 5, 7),
      decisionBook: book(236.0, 236.02, at),
      entryBook: book(236.08, 236.1, at + 2_000),
      exitBook: null,
    } as unknown as Candidate['attempt'];
    routes(
      [
        candidate({ attempt }),
        candidate({
          ideaId: 'idea-dup',
          strategy: 'dup',
          decision: 'duplicate',
          state: 'rejected',
        }),
      ],
      summary(),
    );
    const { history } = renderApp('/ideas?tab=candidates');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(screen.queryByRole('region', { name: 'Книги моментов' })).not.toBeInTheDocument();
    expect(
      within(screen.getByRole('row', { name: 'SOLUSDT dup 1h' })).queryByRole('button'),
    ).not.toBeInTheDocument();

    await userEvent.click(within(row).getByRole('button', { name: 'Книги моментов SOLUSDT' }));

    const books = await screen.findByRole('region', { name: 'Книги моментов' });
    expect(history.location.pathname).toBe('/ideas');
    expect(within(row).getByRole('button', { name: 'Книги моментов SOLUSDT' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
    expect(books).toHaveTextContent(/Сделка на уровне стопа: 230\.40/);
    const decision = within(books).getByRole('table', { name: 'Книга: Решение' });
    expect(within(decision).getAllByRole('row')).toHaveLength(3);
    expect(decision).toHaveTextContent('236.00');
    expect(decision).toHaveTextContent('236.02');
    expect(within(books).getByRole('table', { name: 'Книга: Вход' })).toHaveTextContent('236.10');
    expect(within(books).getByText('Книги нет')).toBeInTheDocument();

    await userEvent.click(within(row).getByRole('button', { name: 'Книги моментов SOLUSDT' }));
    expect(screen.queryByRole('region', { name: 'Книги моментов' })).not.toBeInTheDocument();
  });

  it('opens the idea of a row on the page of its pair', async () => {
    routes([candidate({ attempt: closedAttempt })], summary());
    const { history } = renderApp('/ideas?tab=candidates');

    await userEvent.click(await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' }));

    await waitFor(() => expect(history.location.pathname).toBe('/market/SOLUSDT'));
    expect(history.location.search).toContain('timeframe=1h');
    expect(history.location.search).toContain('idea=idea-sol');
  });
});
