import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import {
  addPreview,
  manualTrade,
  riskSettings,
  riskState,
  shareRiskState,
  shareSettings,
  shareTrade,
  trade,
  tradeAdd,
  tradePage,
} from '@/test/trades';

function routes(extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/risk/bybit/state': () => json(riskState()),
    'GET /api/risk/bybit/settings': () => json(riskSettings()),
    'GET /api/trades': tradePage([trade()], { closed: 37 }),
    ...extra,
  });
}

const cells = (row: HTMLElement) =>
  within(row)
    .getAllByRole('cell')
    .map((cell) => cell.textContent);

// Change take-idea-trades, tasks 9.2 and 9.7: spec idea-trades «Раздел „Сделки“».
describe('the section «Сделки»', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Открытая сделка».
  it('shows an open trade with its pair, account, idea, side, amount, levels, time left, result now and state', async () => {
    routes();
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)).toEqual([
      'SOLUSDT',
      'Основной',
      'breakout-longv7 · 1h',
      'лонг',
      '100 · 3×',
      '237.42',
      '231.38',
      '245.54',
      '2 ч 12 мин',
      '+1.18 USDT+1.2 %',
      'Открыта',
      'ДобавитьЗакрыть',
    ]);
    expect(within(row).getByText('+1.18 USDT').parentElement).toHaveClass('text-ok');
    expect(screen.getByRole('tab', { name: /Открытые/ })).toHaveTextContent('1');
    expect(screen.getByRole('tab', { name: /Закрытые/ })).toHaveTextContent('37');
  });

  // Scenario «Итог закрытых сделок».
  it('shows beside the loss of the day the net outcome of the closed trades with their fees in brackets', async () => {
    routes({
      'GET /api/trades': tradePage([trade()], { closed: 37, closedResult: -12.5, closedFees: 8.4 }),
    });
    renderApp('/trades');

    const total = await screen.findByTestId('closed-result');
    expect(total).toHaveTextContent('-12.50 USDT (комиссия 8.40)');
    expect(within(total).getByText('-12.50 USDT')).toHaveClass('text-err');
  });

  // Scenario «Нереализованный PnL открытых сделок».
  it('shows the sum of the results now of the open trades beside the closed ones', async () => {
    routes({
      'GET /api/trades': tradePage([trade(), trade({ id: 't2', symbol: 'XRPUSDT' })], {
        openUnrealised: 3.25,
      }),
    });
    renderApp('/trades');

    const open = await screen.findByTestId('open-unrealised');
    expect(open).toHaveTextContent('+3.25 USDT');
    expect(open).toHaveClass('text-ok');
  });

  it('shows a losing result red and the stop at the limit with its percent', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({
          symbol: 'XRPUSDT',
          side: 'short',
          clickPrice: 1.4126,
          stop: 1.455,
          stopSource: 'limit',
          unrealised: -0.52,
        }),
      ]),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: /XRPUSDT/ });
    expect(within(row).getByText('-0.52 USDT').parentElement).toHaveClass('text-err');
    expect(within(row).getByText('-0.5 %')).toBeInTheDocument();
    expect(within(row).getByText('по пределу 3 %')).toBeInTheDocument();
    expect(within(row).getByText('шорт')).toBeInTheDocument();
  });

  it('follows the open trades every 5 seconds', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    let rows = [trade()];
    const requests = routes({ 'GET /api/trades': () => tradePage(rows)(new Request('http://x')) });
    renderApp('/trades');
    await screen.findByRole('row', { name: /SOLUSDT/ });

    rows = [trade({ unrealised: 2.5 })];
    await act(() => vi.advanceTimersByTimeAsync(5100));
    expect(await screen.findByText('+2.50 USDT')).toBeInTheDocument();
    expect(
      requests.filter((request) => new URL(request.url).pathname === '/api/trades').length,
    ).toBeGreaterThanOrEqual(2);
  });

  // Scenarios «Отменённая сделка» and the columns of the closed ones.
  it('lists a cancelled trade in «Закрытые» with its reason and no outcome', async () => {
    routes({
      'GET /api/trades': tradePage(
        [
          trade({
            id: 'cancelled',
            symbol: 'LINKUSDT',
            state: 'cancelled',
            reason: 'вход не ушёл вовремя',
            entryPrice: null,
            unrealised: null,
            openedAt: null,
            closedAt: Date.UTC(2026, 10, 26, 18, 30),
            ideaResult: -0.006,
          }),
          trade({
            id: 'won',
            symbol: 'AVAXUSDT',
            state: 'closed',
            closeReason: 'target',
            fees: 0.11,
            result: 2.74,
            resultShare: 0.027,
            ideaResult: 0.0289,
            openedAt: Date.UTC(2026, 10, 28, 8, 30),
            closedAt: Date.UTC(2026, 10, 28, 9, 2),
          }),
        ],
        { open: 1, closed: 2 },
      ),
    });
    renderApp('/trades?tab=closed');

    const cancelled = await screen.findByRole('row', { name: /LINKUSDT/ });
    expect(within(cancelled).getByText('отменена · вход не ушёл вовремя')).toBeInTheDocument();
    expect(cells(cancelled).slice(-3)).toEqual(['—', '—', '-0.60 %']);
    const won = screen.getByRole('row', { name: /AVAXUSDT/ });
    expect(cells(won)).toEqual(
      expect.arrayContaining([
        '28.11 11:30',
        '28.11 12:02',
        'по цели',
        '0.11',
        '+2.74',
        '+2.7 %',
        '+2.89 %',
      ]),
    );
    expect(screen.getByRole('columnheader', { name: /Вход, UTC\+3/ })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /Закрытые/ })).toHaveAttribute('aria-selected', 'true');
  });

  it('asks the closed trades when the tab «Закрытые» is chosen', async () => {
    const requests = routes();
    renderApp('/trades');
    await screen.findByRole('row', { name: /SOLUSDT/ });

    await userEvent.click(screen.getByRole('tab', { name: /Закрытые/ }));

    await waitFor(() =>
      expect(
        requests.some((request) => new URL(request.url).searchParams.get('state') === 'closed'),
      ).toBe(true),
    );
  });

  // Scenario «Сделок нет».
  it('says a trade opens with «Войти» at an idea and leads to «Идеи» when there were no trades', async () => {
    routes({ 'GET /api/trades': tradePage([], { open: 0, closed: 0 }) });
    const { history } = renderApp('/trades');

    const empty = await screen.findByRole('region', { name: 'Сделок нет' });
    expect(empty).toHaveTextContent('Сделка открывается кнопкой «Войти» у идеи');
    await userEvent.click(within(empty).getByRole('link', { name: 'Идеи' }));
    await waitFor(() => expect(history.location.pathname).toBe('/ideas'));
  });

  // Change add-trade-window, task 5.2: scenario «Клик по сделке» on both tabs — the window of the trade over «Сделки».
  it('opens the window of the trade over «Сделки» on a click on a row of either tab', async () => {
    const closed = trade({
      id: 'trade-xrp',
      symbol: 'XRPUSDT',
      state: 'closed',
      closeReason: 'target',
      result: 1,
      resultShare: 0.01,
      unrealised: null,
    });
    routes({
      'GET /api/trades': (request) =>
        new URL(request.url).searchParams.get('state') === 'closed'
          ? tradePage([closed], { open: 1, closed: 1 })(request)
          : tradePage([trade()], { closed: 1 })(request),
      'GET /api/trades/trade-sol': () => json(trade()),
      'GET /api/trades/trade-xrp': () => json(closed),
    });
    const app = renderApp('/trades');

    await userEvent.click(await screen.findByRole('row', { name: /SOLUSDT/ }));

    expect(await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    expect(app.history.location.pathname).toBe('/trades');
    expect(app.history.location.search).toContain('trade=trade-sol');
    expect(
      screen.getByRole('table', { name: 'Открытые сделки', hidden: true }),
    ).toBeInTheDocument();

    await userEvent.click(
      within(screen.getByRole('dialog')).getByRole('button', { name: 'Готово' }),
    );
    await userEvent.click(screen.getByRole('tab', { name: /Закрытые/ }));
    await userEvent.click(await screen.findByRole('row', { name: /XRPUSDT/ }));

    expect(await screen.findByRole('dialog', { name: 'Сделка XRPUSDT' })).toBeInTheDocument();
    expect(app.history.location.search).toContain('tab=closed');
    expect(app.history.location.search).toContain('trade=trade-xrp');
  });

  // Scenario «Окно после перезагрузки» on both tabs.
  it('opens the window of the trade named by the address after a reload', async () => {
    const closed = trade({
      state: 'closed',
      closeReason: 'stop',
      result: -2,
      resultShare: -0.02,
      unrealised: null,
    });
    routes({ 'GET /api/trades/trade-sol': () => json(trade()) });
    const open = renderApp('/trades?trade=trade-sol');
    expect(await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    open.unmount();
    vi.unstubAllGlobals();

    routes({
      'GET /api/trades': tradePage([closed], { open: 0, closed: 1 }),
      'GET /api/trades/trade-sol': () => json(closed),
    });
    renderApp('/trades?tab=closed&trade=trade-sol');
    const dialog = await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' });
    expect(dialog).toHaveTextContent('по стопу');
  });

  // Scenario «Возврат с графика».
  it('opens «Сделки» with the window of the same trade on «Назад» from the chart', async () => {
    routes({ 'GET /api/trades/trade-sol': () => json(trade()) });
    const app = renderApp('/trades');

    await userEvent.click(await screen.findByRole('row', { name: /SOLUSDT/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' });
    await userEvent.click(within(dialog).getByRole('link', { name: 'График пары →' }));
    await waitFor(() => expect(app.history.location.pathname).toBe('/market/SOLUSDT'));

    act(() => app.history.back());

    expect(await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    expect(app.history.location.pathname).toBe('/trades');
    expect(app.history.location.search).toContain('trade=trade-sol');
  });

  // Change add-trade-window, task 5.6: scenario «Клик по названию пары».
  it('opens the page of the pair on the timeframe of the idea with the idea chosen on a click on the name of the pair', async () => {
    const requests = routes();
    const app = renderApp('/trades');

    const row = await screen.findByRole('row', { name: /SOLUSDT/ });
    await userEvent.click(within(row).getByRole('link', { name: 'SOLUSDT' }));

    await waitFor(() => expect(app.history.location.pathname).toBe('/market/SOLUSDT'));
    expect(app.history.location.search).toContain('timeframe=1h');
    expect(app.history.location.search).toContain('idea=idea-sol');
    expect(app.history.location.search).not.toContain('trade=');
    expect(
      requests.some((request) => new URL(request.url).pathname === '/api/trades/trade-sol'),
    ).toBe(false);
  });

  // Scenario «Срок изменён»: only an open trade whose end is not the end of its idea.
  it('marks «срок изменён» under the time left of an open trade whose end is not the end of its idea', async () => {
    const until = Date.now() + 3 * 60 * 60_000;
    routes({
      'GET /api/trades': tradePage([
        trade({ until, ideaUntil: until - 2 * 60 * 60_000 }),
        trade({ id: 't2', symbol: 'XRPUSDT' }),
      ]),
    });
    renderApp('/trades');

    const moved = await screen.findByRole('row', { name: /SOLUSDT/ });
    expect(within(moved).getByText('срок изменён')).toHaveClass('text-warn');
    expect(
      within(screen.getByRole('row', { name: /XRPUSDT/ })).queryByText('срок изменён'),
    ).toBeNull();
  });

  it('says in the hint of the page that the bench closes a trade at its end', async () => {
    routes();
    renderApp('/trades');

    expect(
      await screen.findByText(
        'Реальные сделки по идеям на Bybit и по акциям через Т-Инвест. Стоп и цель стоят у биржи или брокера, в срок сделку закрывает стенд.',
      ),
    ).toBeInTheDocument();
  });

  // Scenario «Итог идеи рядом».
  it('shows the result of the idea beside the outcome of a closed trade', async () => {
    routes({
      'GET /api/trades': tradePage(
        [
          trade({
            state: 'closed',
            closeReason: 'stop',
            result: -2.33,
            resultShare: -0.023,
            ideaResult: -0.0211,
          }),
        ],
        { open: 0, closed: 1 },
      ),
    });
    renderApp('/trades?tab=closed');

    const row = await screen.findByRole('row', { name: /SOLUSDT/ });
    expect(within(row).getByText('-2.3 %')).toHaveClass('text-err');
    expect(within(row).getByText('-2.11 %')).toBeInTheDocument();
    expect(within(row).getByText('по стопу')).toBeInTheDocument();
  });
});

// Task 9.4: spec trade-risk «Риск в „Сделках“», «Стоп-кран на экране»; spec idea-trades «Связь с биржей на экране».
describe('the risk in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Полоса риска».
  it('shows the loss of the day, the open trades and the sum beside their limits and a link to «Риск»', async () => {
    routes();
    renderApp('/trades');

    const strip = await screen.findByRole('region', { name: 'Состояние риска' });
    expect(strip).toHaveTextContent('−4.20 из −50.00 USDT');
    expect(strip).toHaveTextContent('2 из 5');
    expect(strip).toHaveTextContent('300 из 1 000 USDT');
    expect(screen.getByRole('link', { name: 'Риск →' })).toHaveAttribute('href', '/risk');
  });

  // Scenario «Пределов нет».
  it('asks to set the limits instead of the strip when they are not set', async () => {
    routes({ 'GET /api/risk/bybit/state': () => json(riskState({ limitsSet: false })) });
    renderApp('/trades');

    const note = await screen.findByRole('status');
    expect(note).toHaveTextContent('Задайте пределы в разделе Риск, чтобы входить в идеи');
    expect(within(note).getByRole('link', { name: 'Риск' })).toHaveAttribute('href', '/risk');
    expect(screen.queryByRole('region', { name: 'Состояние риска' })).toBeNull();
  });

  // Scenario «Баннер в „Сделках“».
  it('shows the halt with its moment, loss and limit, leading to «Риск» and with no button to lift it', async () => {
    routes({
      'GET /api/risk/bybit/state': () =>
        json(
          riskState({
            halt: {
              haltedAt: Date.UTC(2026, 10, 28, 12, 42),
              loss: 52.1,
              limit: 50,
              notClosed: ['DOGEUSDT'],
              liftedAt: null,
            },
          }),
        ),
    });
    renderApp('/trades');

    const banner = await screen.findByRole('region', { name: 'Баннер стоп-крана' });
    expect(banner).toHaveTextContent('28.11 15:42');
    expect(banner).toHaveTextContent('52.10');
    expect(banner).toHaveTextContent('50.00');
    expect(banner).toHaveTextContent('DOGEUSDT');
    expect(within(banner).getByRole('link', { name: 'Открыть «Риск» →' })).toHaveAttribute(
      'href',
      '/risk',
    );
    expect(within(banner).queryByRole('button', { name: 'Снять запрет' })).toBeNull();
  });

  // Scenario «Аккаунт на опросе».
  it('names the account polled instead of streamed and since when', async () => {
    routes({
      'GET /api/risk/bybit/state': () =>
        json(
          riskState({
            polled: [{ id: 'a1', name: 'Основной', since: Date.UTC(2026, 10, 28, 12, 42) }],
          }),
        ),
    });
    renderApp('/trades');

    expect(
      await screen.findByText('Основной ведётся опросом с 15:42: поток Bybit оборван'),
    ).toBeInTheDocument();
  });

  // Scenario «Все на потоке».
  it('has no line about the link when every stream is alive', async () => {
    routes();
    renderApp('/trades');

    await screen.findByRole('region', { name: 'Состояние риска' });
    expect(screen.queryByText(/ведётся опросом/)).toBeNull();
  });
});

// Task 9.7: spec idea-trades «Закрытие вручную», «Ошибку разбирает владелец».
describe('the actions of a row in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Закрыть по рынку».
  it('asks before closing by the market, naming the pair, the side, the amount and the result now', async () => {
    const requests = routes({
      'POST /api/trades/trade-sol/close': () => json(trade({ state: 'closing' })),
    });
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть SOLUSDT' }));

    const dialog = await screen.findByRole('dialog', { name: 'Закрыть SOLUSDT по рынку?' });
    expect(dialog).toHaveTextContent('Лонг на 100 USDT, сейчас +1.18 USDT');
    expect(requests.some((request) => request.method === 'POST')).toBe(false);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Закрыть по рынку' }));

    await waitFor(() =>
      expect(requests.some((request) => request.url.endsWith('/api/trades/trade-sol/close'))).toBe(
        true,
      ),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('closes nothing when the owner does not confirm', async () => {
    const requests = routes();
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть SOLUSDT' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Не закрывать' }));

    expect(screen.queryByRole('dialog')).toBeNull();
    expect(requests.some((request) => request.method === 'POST')).toBe(false);
  });

  it('shows the refusal of the server after a close', async () => {
    routes({
      'POST /api/trades/trade-sol/close': () =>
        json({ status: 409, detail: 'сделка уже закрывается' }, 409),
    });
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть SOLUSDT' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть по рынку' }));

    expect(await screen.findByText('SOLUSDT: сделка уже закрывается')).toHaveAttribute(
      'role',
      'alert',
    );
  });

  // Scenario «Сделка ещё ждёт входа».
  it('has no close button on a trade that waits for its entry', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({ state: 'pending', entryPrice: null, unrealised: null }),
      ]),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: /SOLUSDT/ });
    expect(within(row).getByText('Ждёт входа')).toBeInTheDocument();
    expect(within(row).queryByRole('button')).toBeNull();
  });

  // Review R1: Bybit no longer takes the key — «Разобрана» asks «Позиция на Bybit закрыта?» and resolves without the check;
  // R6: the button is off while its request goes.
  it('asks whether the position on Bybit is closed when the server cannot check it, and resolves without the check', async () => {
    let answer: (() => void) | null = null;
    const requests = routes({
      'GET /api/trades': tradePage([
        trade({
          id: 'doge',
          symbol: 'DOGEUSDT',
          state: 'error',
          reason: 'позиция на бирже больше сделки',
        }),
      ]),
      'POST /api/trades/doge/resolve': (request) =>
        new URL(request.url).searchParams.get('unchecked') === 'true'
          ? json(trade({ state: 'closed' }))
          : new Promise<Response>((resolve) => {
              answer = () =>
                resolve(
                  json(
                    {
                      status: 409,
                      detail:
                        'Позицию не проверить: Bybit не принимает ключ аккаунта (API key is invalid.).',
                      canSkipCheck: true,
                    },
                    409,
                  ),
                );
            }),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: /DOGEUSDT/ });
    await userEvent.click(within(row).getByRole('button', { name: 'Разобрана DOGEUSDT' }));
    await waitFor(() =>
      expect(within(row).getByRole('button', { name: 'Разобрана DOGEUSDT' })).toBeDisabled(),
    );
    act(() => answer!());

    const dialog = within(await screen.findByRole('dialog', { name: 'Позиция на Bybit закрыта?' }));
    expect(dialog.getByText(/Bybit не принимает ключ аккаунта/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole('button', { name: 'Позиция закрыта — разобрать' }));

    await waitFor(() =>
      expect(
        requests.filter((request) => request.url.includes('/doge/resolve?unchecked=true')),
      ).toHaveLength(1),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  // Review of add-trade-window: one dialog at a time — the question «Позиция на Bybit закрыта?» goes before the window of a
  // trade opened while the check was pending, and the window of the trade in the address comes back after it.
  it('puts the question whether the position on Bybit is closed before the window of a trade and brings the window back after it', async () => {
    let answer: (() => void) | null = null;
    routes({
      'GET /api/trades': tradePage([
        trade({
          id: 'doge',
          symbol: 'DOGEUSDT',
          state: 'error',
          reason: 'позиция на бирже больше сделки',
        }),
        trade(),
      ]),
      'GET /api/trades/trade-sol': () => json(trade()),
      'POST /api/trades/doge/resolve': () =>
        new Promise<Response>((resolve) => {
          answer = () =>
            resolve(
              json(
                {
                  status: 409,
                  detail:
                    'Позицию не проверить: Bybit не принимает ключ аккаунта (API key is invalid.).',
                  canSkipCheck: true,
                },
                409,
              ),
            );
        }),
    });
    const app = renderApp('/trades');

    const doge = await screen.findByRole('row', { name: /DOGEUSDT/ });
    await userEvent.click(within(doge).getByRole('button', { name: 'Разобрана DOGEUSDT' }));
    await waitFor(() =>
      expect(within(doge).getByRole('button', { name: 'Разобрана DOGEUSDT' })).toBeDisabled(),
    );
    await userEvent.click(screen.getByRole('row', { name: /SOLUSDT/ }));
    expect(await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    act(() => answer!());

    const question = await screen.findByRole('dialog', {
      name: 'Позиция на Bybit закрыта?',
      hidden: true,
    });
    expect(screen.getAllByRole('dialog', { hidden: true })).toEqual([question]);
    expect(app.history.location.search).toContain('trade=trade-sol');

    await userEvent.click(within(question).getByRole('button', { name: 'Не разбирать' }));

    expect(await screen.findByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    expect(screen.getAllByRole('dialog', { hidden: true })).toHaveLength(1);
    expect(app.history.location.search).toContain('trade=trade-sol');
  });

  // Scenarios «Позиция ещё есть» and «Позиции нет».
  it('shows the error of a trade and marks it resolved, or shows why the server refused', async () => {
    let refused = true;
    const requests = routes({
      'GET /api/trades': tradePage([
        trade({
          id: 'doge',
          symbol: 'DOGEUSDT',
          state: 'error',
          reason: 'позиция на бирже больше сделки',
          unrealised: -5.9,
        }),
      ]),
      'POST /api/trades/doge/resolve': () =>
        refused
          ? json({ status: 409, detail: 'сначала закройте позицию на Bybit' }, 409)
          : json(trade({ state: 'closed' })),
    });
    renderApp('/trades');

    expect(
      await screen.findByText('Ошибка · DOGEUSDT: позиция на бирже больше сделки'),
    ).toBeInTheDocument();
    const row = screen.getByRole('row', { name: /DOGEUSDT/ });
    expect(within(row).queryByRole('button', { name: /Закрыть/ })).toBeNull();
    await userEvent.click(within(row).getByRole('button', { name: 'Разобрана DOGEUSDT' }));
    expect(
      await screen.findByText('DOGEUSDT: сначала закройте позицию на Bybit'),
    ).toBeInTheDocument();

    refused = false;
    await userEvent.click(within(row).getByRole('button', { name: 'Разобрана DOGEUSDT' }));
    await waitFor(() =>
      expect(requests.filter((request) => request.url.endsWith('/doge/resolve'))).toHaveLength(2),
    );
  });
});

// Change add-profit-protection, task 8.3: spec trade-profit-protection «Фиксация прибыли в „Сделках“».
describe('the protection of the profit in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  const levels = [
    {
      level: 1,
      price: 239.77,
      quantity: 0.2,
      status: 'filled',
      refusal: null,
      trigger: null,
      share: null,
    },
    {
      level: 2,
      price: 242.15,
      quantity: 0.2,
      status: 'sent',
      refusal: null,
      trigger: null,
      share: null,
    },
  ];

  // Scenario «Стоп в ноль».
  it('shows the stop moved to the breakeven at its price marked «в ноль»', async () => {
    routes({ 'GET /api/trades': tradePage([trade({ activeStop: 237.67, breakeven: true })]) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[6]).toBe('237.67в ноль');
    expect(within(row).getByText('в ноль')).toHaveClass('text-ok');
  });

  // Change edit-trade-stop-and-plan, task 7.4 (design.md, decision 11): the label comes from the source of the stop.
  it('shows the stop of the idea in the profit nearer than the breakeven without «в ноль»', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({
          stop: 240,
          activeStop: 240,
          stopSource: 'idea',
          breakeven: false,
          breakevenTrigger: 1,
          breakevenPrice: 237.68,
        }),
      ]),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[6]).toBe('240.00');
    expect(within(row).queryByText(/в ноль|по пределу/)).toBeNull();
  });

  it('marks the breakeven in force «в ноль» and the stop at the limit «по пределу 3 %»', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({ activeStop: 237.68, stop: 231.38, breakeven: true }),
        trade({
          id: 'trade-xrp',
          symbol: 'XRPUSDT',
          clickPrice: 237.4,
          stop: 230.28,
          activeStop: 230.28,
          stopSource: 'limit',
          breakeven: false,
        }),
      ]),
    });
    renderApp('/trades');

    const sol = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(sol)[6]).toBe('237.68в ноль');
    const xrp = screen.getByRole('row', { name: 'XRPUSDT breakout-long 1h' });
    expect(cells(xrp)[6]).toBe('230.28по пределу 3 %');
  });

  // Change hand-stop-over-loss-limit, task 5.3; spec idea-trades «Пометка в списке».
  it('marks the stop set by hand «руками», and the breakeven in force over it «в ноль»', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({ stop: 228, activeStop: 228, stopSource: 'hand', breakeven: false }),
        trade({
          id: 'trade-xrp',
          symbol: 'XRPUSDT',
          stop: 228,
          activeStop: 237.68,
          stopSource: 'hand',
          breakeven: true,
        }),
      ]),
    });
    renderApp('/trades');

    const sol = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(sol)[6]).toBe('228.00руками');
    expect(within(sol).getByText('руками')).toHaveClass('text-warn');
    const xrp = screen.getByRole('row', { name: 'XRPUSDT breakout-long 1h' });
    expect(cells(xrp)[6]).toBe('237.68в ноль');
  });

  // Scenario «Рубеж исполнен».
  it('shows the levels filled of those placed under the target and the share left under the amount', async () => {
    routes({ 'GET /api/trades': tradePage([trade({ levels, heldShare: 0.5 })]) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[4]).toBe('100 · 3×осталось 50 %');
    expect(cells(row)[7]).toBe('245.54рубежи 1 из 2');
  });

  // Scenario «Сделка без плана».
  it('shows a trade without a plan as before', async () => {
    routes();
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row).slice(4, 8)).toEqual(['100 · 3×', '237.42', '231.38', '245.54']);
    expect(within(row).queryByText(/в ноль|рубежи|осталось/)).toBeNull();
    expect(screen.queryByText(/не поставлен/)).toBeNull();
  });

  it('tells a level and a trailing not placed by lines under the table with their reasons', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({
          levels: [
            levels[0]!,
            {
              level: 2,
              price: 242.15,
              quantity: 0,
              status: 'rejected',
              refusal: 'меньше минимума пары 0.1',
              trigger: null,
              share: null,
            },
          ],
        }),
        trade({
          id: 'trade-xrp',
          symbol: 'XRPUSDT',
          trailing: 'refused',
          trailingRefusal:
            'Bybit: TrailingStop set for Buy position should be lower than base_price',
        }),
      ]),
    });
    renderApp('/trades');

    await screen.findByRole('row', { name: /XRPUSDT/ });
    const lines = screen.getAllByRole('alert').map((line) => line.textContent);
    expect(lines).toContain('SOLUSDT · рубеж 2 не поставлен: меньше минимума пары 0.1 SOL');
    expect(lines).toContain(
      'XRPUSDT · трейлинг не поставлен: Bybit: TrailingStop set for Buy position should be lower than base_price. Стоп сделки стоит.',
    );
    expect(
      within(await screen.findByRole('row', { name: /SOLUSDT/ })).getByText('рубежи 1 из 1'),
    ).toBeInTheDocument();
  });

  // Review of the main session, finding 7: a close Bybit refused leaves the trade open with its levels cancelled; they
  // are not counted as placed and a line says why they no longer stand.
  it('tells the levels cancelled before a refused close by a line and does not count them', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({
          reason: 'Bybit: reduce-only order has same side with current position',
          levels: [
            {
              level: 1,
              price: 239.77,
              quantity: 0.2,
              status: 'filled',
              refusal: null,
              trigger: null,
              share: null,
            },
            {
              level: 2,
              price: 242.15,
              quantity: 0.1,
              status: 'cancelled',
              refusal: 'снят перед закрытием по рынку',
              trigger: null,
              share: null,
            },
          ],
        }),
      ]),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(within(row).getByText('рубежи 1 из 1')).toBeInTheDocument();
    expect(screen.getAllByRole('alert').map((line) => line.textContent)).toContain(
      'SOLUSDT · рубеж 2 не стоит: снят перед закрытием по рынку',
    );
  });

  // The new reasons of a close are told by their words.
  it.each([
    ['breakeven', 'в безубыток'],
    ['trailing', 'по трейлингу'],
    ['milestone', 'по рубежу'],
  ])('names the close %s «%s» in «Закрытые»', async (closeReason, words) => {
    routes({
      'GET /api/trades': tradePage(
        [trade({ state: 'closed', closeReason, result: 0.02, resultShare: 0.0002 })],
        {
          open: 0,
          closed: 1,
        },
      ),
    });
    renderApp('/trades?tab=closed');

    const row = await screen.findByRole('row', { name: /SOLUSDT/ });
    expect(within(row).getByText(words)).toBeInTheDocument();
  });
});

/** The routes of both exchanges: the state and the set of Bybit and of T-Invest. */
function bothRoutes(extra: Record<string, FakeRoute> = {}) {
  return routes({
    'GET /api/risk/tinvest/state': () => json(shareRiskState()),
    'GET /api/risk/tinvest/settings': () => json(shareSettings()),
    ...extra,
  });
}

const eveningOpens = () => {
  const opens = new Date();
  opens.setDate(opens.getDate() + 1);
  opens.setHours(10, 0, 0, 0);
  return opens.getTime();
};

// Change take-moex-idea-trades, task 10.2: spec trade-risk «Полосы риска по биржам».
describe('the strips of the risk by exchange in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Две полосы».
  it('shows a strip of Bybit in USDT and a strip of T-Invest in roubles, each linking to its tab of «Риск»', async () => {
    bothRoutes({
      'GET /api/trades': tradePage([trade(), shareTrade()], {
        closed: 3,
        closedResult: -12.5,
        closedFees: 8.4,
        openUnrealised: 1.18,
        shareClosedResult: 540,
        shareClosedFees: 18.4,
        shareOpenUnrealised: 120,
      }),
    });
    renderApp('/trades');

    const bybit = await screen.findByRole('region', { name: 'Состояние риска' });
    const shares = await screen.findByRole('region', { name: 'Состояние риска Т-Инвест' });
    expect(bybit).toHaveTextContent('−4.20 из −50.00 USDT');
    expect(bybit).toHaveTextContent('-12.50 USDT');
    expect(bybit).toHaveTextContent('+1.18 USDT');
    expect(shares).toHaveTextContent('−1 200 из −5 000 ₽');
    expect(shares).toHaveTextContent('9 201 из 100 000 ₽');
    expect(within(shares).getByTestId('closed-result')).toHaveTextContent(
      '+540.00 ₽ (комиссия 18.40)',
    );
    expect(within(shares).getByTestId('open-unrealised')).toHaveTextContent('+120.00 ₽');
    expect(within(bybit).getByRole('link', { name: 'Риск Bybit →' })).toHaveAttribute(
      'href',
      '/risk',
    );
    expect(within(shares).getByRole('link', { name: 'Риск Т-Инвест →' })).toHaveAttribute(
      'href',
      '/risk?exchange=tinvest',
    );
  });

  // Scenario «Только Bybit».
  it('has the one strip as before when the set of T-Invest is not given and there are no trades of shares', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () =>
        json(shareRiskState({ limitsSet: false, exchangeAccounts: 0, openTrades: 0, accounts: 0 })),
    });
    renderApp('/trades');

    await screen.findByRole('region', { name: 'Состояние риска' });
    expect(screen.queryByRole('region', { name: 'Состояние риска Т-Инвест' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Риск Bybit →' })).toBeNull();
    expect(screen.queryByText(/Задайте пределы Т-Инвест/)).toBeNull();
  });

  it('asks to set the limits of T-Invest when there is an account of it and no set', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () =>
        json(shareRiskState({ limitsSet: false, openTrades: 0 })),
    });
    renderApp('/trades');

    const note = await screen.findByText(/Задайте пределы Т-Инвест в разделе/);
    expect(within(note).getByRole('link', { name: 'Риск' })).toHaveAttribute(
      'href',
      '/risk?exchange=tinvest',
    );
  });

  // Scenario «Баннер называет биржу».
  it('names T-Invest in its halt banner with the moment, the loss and the limit in roubles, leading to its tab', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () =>
        json(
          shareRiskState({
            halt: {
              haltedAt: Date.UTC(2026, 10, 28, 12, 42),
              loss: 5200,
              limit: 5000,
              notClosed: [],
              liftedAt: null,
            },
          }),
        ),
    });
    renderApp('/trades');

    const banner = await screen.findByRole('region', { name: 'Баннер стоп-крана' });
    expect(banner).toHaveTextContent('Стоп-кран Т-Инвест · 28.11 15:42');
    expect(banner).toHaveTextContent('Убыток за день 5200.00 ₽ при пределе 5000.00');
    expect(within(banner).getByRole('link', { name: 'Открыть «Риск» →' })).toHaveAttribute(
      'href',
      '/risk?exchange=tinvest',
    );
    expect(within(banner).queryByRole('button', { name: 'Снять запрет' })).toBeNull();
  });
});

// Change take-moex-idea-trades, task 10.2: spec idea-trades «Раздел „Сделки“», «Закрытие вне основной сессии»,
// «Комиссия брокера после исполнения», «Плата за перенос позиции», «Парная стоп-заявка снимается».
describe('the trades of shares in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Открытая сделка по акции».
  it('shows the ticker with the company, the amount in roubles with the lots, the trading time left and «сессия закрыта»', async () => {
    bothRoutes({
      'GET /api/trades': tradePage(
        [
          shareTrade({
            id: 'trade-gazp',
            symbol: 'GAZP',
            company: 'Газпром',
            side: 'short',
            amount: 3690,
            quantity: 30,
            lot: 10,
            entryPrice: 123,
            stop: 126,
            target: 118,
            unrealised: -45,
            tradingLeft: 150 * 60_000,
          }),
        ],
        { sessionOpen: false },
      ),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'GAZP breakout-long 1h' });
    expect(cells(row)).toEqual([
      'GAZPГазпром',
      'Акции',
      'breakout-longv7 · 1h',
      'шорт',
      '3 690 ₽ · 3 лота',
      '123.00',
      '126.00',
      '118.00',
      '2 ч 30 мин торговсессия закрыта',
      '−45.00 ₽-1.2 %',
      'Открыта',
      'Закрыть',
    ]);
    expect(within(row).queryByText(/×/)).toBeNull();
    expect(within(row).queryByText('срок изменён')).toBeNull();
  });

  it('has no «сессия закрыта» while the main session is open', async () => {
    bothRoutes({ 'GET /api/trades': tradePage([shareTrade()], { sessionOpen: true }) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SBER breakout-long 1h' });
    expect(cells(row)[8]).toBe('1 ч 30 мин торгов');
    expect(within(row).queryByText('сессия закрыта')).toBeNull();
  });

  // Scenario «„Закрыть по рынку“ вечером».
  it('marks a close that waits for the main session with the time the server gives', async () => {
    bothRoutes({
      'GET /api/trades': tradePage(
        [
          shareTrade({
            state: 'closing',
            waiting: 'ждёт открытия основной сессии, завтра 10:00',
            waitingUntil: eveningOpens(),
          }),
        ],
        { sessionOpen: false },
      ),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SBER breakout-long 1h' });
    expect(within(row).getByText('Закрывается')).toBeInTheDocument();
    expect(
      within(row).getByText('ждёт открытия основной сессии, завтра 10:00'),
    ).toBeInTheDocument();
  });

  it('says in the question of a close at night that the order goes after the opening', async () => {
    bothRoutes({
      'GET /api/trades': tradePage([shareTrade()], { sessionOpen: false, opens: eveningOpens() }),
      'POST /api/trades/trade-sber/close': () => json(shareTrade({ state: 'closing' })),
    });
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть SBER' }));

    const dialog = await screen.findByRole('dialog', { name: 'Закрыть SBER по рынку?' });
    expect(dialog).toHaveTextContent('Лонг на 9 201 ₽ · 3 лота, сейчас +120.00 ₽');
    expect(dialog).toHaveTextContent(
      'Основная сессия закрыта: заявка уйдёт после открытия, завтра в 10:00',
    );
  });

  // Scenarios «Комиссия пришла позже», «Комиссии ещё нет», «Брокер комиссию не подтвердил», «Шорт через ночь».
  it('marks the fee still estimated, or not confirmed, and names the carry charge of a closed trade of a share', async () => {
    bothRoutes({
      'GET /api/trades': tradePage(
        [
          shareTrade({
            id: 'est',
            state: 'closed',
            closeReason: 'target',
            fees: 9.2,
            feeEstimated: true,
            result: 120,
            resultShare: 0.013,
            ideaResult: 0.03,
            funding: 0,
            openedAt: Date.UTC(2026, 10, 28, 8, 30),
            closedAt: Date.UTC(2026, 10, 28, 9, 2),
          }),
          shareTrade({
            id: 'unc',
            symbol: 'GAZP',
            state: 'closed',
            closeReason: 'manual',
            side: 'short',
            fees: 4.6,
            feeUnconfirmed: true,
            result: -1500,
            resultShare: -0.016,
            ideaResult: 0.01,
            funding: -28,
            openedAt: Date.UTC(2026, 10, 27, 8, 30),
            closedAt: Date.UTC(2026, 10, 28, 9, 2),
          }),
        ],
        { open: 0, closed: 2 },
      ),
    });
    renderApp('/trades?tab=closed');

    const estimated = await screen.findByRole('row', { name: /SBER/ });
    expect(within(estimated).getByText('комиссия уточняется')).toBeInTheDocument();
    expect(within(estimated).getByText('+120.00 ₽')).toBeInTheDocument();
    expect(within(estimated).queryByText(/плата за перенос/)).toBeNull();
    const unconfirmed = screen.getByRole('row', { name: /GAZP/ });
    expect(within(unconfirmed).getByText('комиссия не подтверждена брокером')).toBeInTheDocument();
    expect(within(unconfirmed).getByText('плата за перенос 28.00 ₽')).toBeInTheDocument();
    expect(within(unconfirmed).getByText('−1 500.00 ₽')).toBeInTheDocument();
  });

  // Scenario «Снять не удаётся».
  it('tells above the table that a stop order of a closed trade still stands at the broker', async () => {
    bothRoutes({
      'GET /api/trades': tradePage(
        [
          shareTrade({
            id: 'left',
            state: 'closed',
            closeReason: 'target',
            fees: 9.2,
            result: 120,
            resultShare: 0.013,
            ideaResult: 0.03,
            stopOrders: [
              { kind: 'stop', price: 298, quantity: 30, status: 'sent', refusal: null },
              { kind: 'target', price: 318, quantity: 30, status: 'filled', refusal: null },
            ],
          }),
        ],
        { open: 0, closed: 1 },
      ),
    });
    renderApp('/trades?tab=closed');

    const lines = await screen.findByRole('list', { name: 'Брокер' });
    expect(lines).toHaveTextContent(
      'У закрытой сделки SBER у брокера ещё стоит стоп-заявка; стенд повторяет снятие',
    );
  });

  // Scenario «Оставшаяся заявка сработала».
  it('names above the table a position of the account that no trade opened', async () => {
    bothRoutes({
      'GET /api/trades': tradePage(
        [
          shareTrade({
            id: 'left',
            state: 'closed',
            closeReason: 'target',
            stopOrders: [
              {
                kind: 'stop',
                price: 298,
                quantity: 30,
                status: 'filled',
                refusal: 'исполнилась после закрытия сделки: куплено 30 акций',
              },
            ],
          }),
        ],
        { open: 0, closed: 1 },
      ),
    });
    renderApp('/trades?tab=closed');

    const lines = await screen.findByRole('list', { name: 'Брокер' });
    expect(lines).toHaveTextContent(
      'Позиция SBER на счёте «Акции» открыта не сделкой: исполнилась после закрытия сделки: куплено 30 акций. Вход по SBER этим счётом невозможен.',
    );
  });

  it('has no line about stop orders for an open trade that has its stop orders standing', async () => {
    bothRoutes({ 'GET /api/trades': tradePage([shareTrade()]) });
    renderApp('/trades');

    await screen.findByRole('row', { name: 'SBER breakout-long 1h' });
    expect(screen.queryByRole('list', { name: 'Брокер' })).toBeNull();
  });

  it('tells above the table a token the broker does not take, leading to the accounts', async () => {
    const reason = 'Т-Инвест не принимает токен аккаунта «Акции»: замените токен';
    bothRoutes({
      'GET /api/trades': tradePage([shareTrade({ state: 'error', reason })]),
    });
    renderApp('/trades');

    const lines = await screen.findByRole('list', { name: 'Брокер' });
    expect(lines).toHaveTextContent(reason);
    expect(within(lines).getByRole('link', { name: 'Аккаунты →' })).toHaveAttribute(
      'href',
      '/accounts',
    );
    expect(screen.queryByText(/Ошибка · SBER/)).toBeNull();
  });
});

// Change add-manual-trades, task 6.4: spec manual-trades «Ручная сделка в „Сделках“».
describe('a trade by hand in «Сделки»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Открытая ручная сделка».
  it('shows «вручную · без идеи» in place of the idea and «без срока» in place of the time left', async () => {
    routes({ 'GET /api/trades': tradePage([manualTrade({ target: 248 })]) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT вручную' });
    expect(cells(row)).toEqual([
      'SOLUSDT',
      'Основной',
      'вручнуюбез идеи',
      'лонг',
      '100 · 3×',
      '238.42',
      '231.27по пределу 3 %',
      '248.00',
      'без срока',
      '+1.18 USDT+1.2 %',
      'Открыта',
      'ДобавитьЗакрыть',
    ]);
  });

  // Scenario «Закрытая ручная сделка».
  it('shows the exit, «по стопу», the outcome and «—» for the result of the idea', async () => {
    routes({
      'GET /api/trades': tradePage(
        [
          manualTrade({
            state: 'closed',
            closeReason: 'stop',
            exitPrice: 227.92,
            result: -4.2,
            resultShare: -0.042,
            closedAt: Date.UTC(2026, 10, 28, 9, 2),
          }),
        ],
        { open: 0, closed: 1 },
      ),
    });
    renderApp('/trades?tab=closed');

    const row = await screen.findByRole('row', { name: 'SOLUSDT вручную' });
    expect(within(row).getByText('по стопу')).toBeInTheDocument();
    expect(cells(row).slice(-3)).toEqual(['-4.20', '-4.2 %', '—']);
    expect(within(row).getByText('вручную')).toBeInTheDocument();
  });

  // Scenario «Стоп по пределу», and the sort by the time left keeps working with a trade without an end.
  it('says «по пределу 3 %» under the stop by the limit, as for a trade by an idea', async () => {
    routes({
      'GET /api/trades': tradePage([
        manualTrade({ symbol: 'XRPUSDT', side: 'short', stop: 1.455, clickPrice: 1.4126 }),
      ]),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'XRPUSDT вручную' });
    expect(within(row).getByText('по пределу 3 %')).toBeInTheDocument();
  });
});

// Change add-to-trade, tasks 6.3 and 6.4 (design.md, decisions 7 and 11): the amount of a trade with its adds and spec
// idea-trades «Добавка из строки „Сделок“».
describe('the add from the row of «Сделки»', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  const added = trade({ totalAmount: 205, adds: [tradeAdd({ state: 'filled', price: 105000 })] });

  // 6.3: the row shows the amount with the adds.
  it('shows the amount of a trade with its adds in the row', async () => {
    routes({ 'GET /api/trades': tradePage([added], { closed: 37 }) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[4]).toBe('205 · 3×вход 100 + добавка 105');
  });

  // Two adds, one of them cancelled, are «добавка»; two that count are «добавки».
  it('says «добавки» when more than one add counts in the amount', async () => {
    const twice = trade({
      totalAmount: 250,
      adds: [
        tradeAdd({ state: 'filled', price: 105000 }),
        tradeAdd({ at: 2, amount: 45, state: 'pending' }),
        tradeAdd({ at: 3, amount: 10, state: 'cancelled', reason: 'добавка не ушла вовремя' }),
      ],
    });
    routes({ 'GET /api/trades': tradePage([twice], { closed: 37 }) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[4]).toBe('250 · 3×вход 100 + добавки 150');
  });

  // Scenario «Добавка из строки» and «Кнопка не открывает окно сделки».
  it('opens the window of the add over the section, not the window of the trade, adds and closes it', async () => {
    let page = tradePage([trade()], { closed: 37 });
    const requests = routes({
      'GET /api/trades': (request) => page(request),
      'POST /api/trades/trade-sol/add/preview': () =>
        json(addPreview({ amount: 105, amountAfter: 205 })),
      'POST /api/trades/trade-sol/add': () => {
        page = tradePage([trade({ totalAmount: 205, adds: [tradeAdd()] })], { closed: 37 });
        return json(trade({ totalAmount: 205, adds: [tradeAdd()] }));
      },
    });
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Добавить SOLUSDT' }));

    const dialog = await screen.findByRole('dialog', { name: 'Добавить к SOLUSDT по рынку' });
    expect(screen.queryByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeNull();
    expect(window.location.search).not.toContain('trade=');
    expect(dialog).toHaveTextContent(
      'Лонг на 100 USDT · 3×, сейчас +1.18 USDT. Срок, цель и плечо прежние.',
    );
    expect(within(dialog).getByRole('button', { name: 'Не добавлять' })).toBeInTheDocument();

    await userEvent.type(within(dialog).getByLabelText('Сумма добавки'), '105');
    const add = within(dialog).getByRole('button', { name: 'Добавить по рынку' });
    await waitFor(() => expect(add).toBeEnabled());
    expect(within(dialog).getByLabelText('Расчёт добавки')).toHaveTextContent(
      'Сумма сделки100 → 205 USDT',
    );
    await userEvent.click(add);

    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'Добавить к SOLUSDT по рынку' })).toBeNull(),
    );
    expect(await bodiesOf(requests, 'POST', '/api/trades/trade-sol/add')).toEqual([
      { amount: 105 },
    ]);
    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    await waitFor(() => expect(cells(row)[4]).toBe('205 · 3×вход 100 + добавка 105'));
  });

  // Scenario «Проверка не пройдена в окне добавки».
  it('shows a check not passed in the window of the add and keeps «Добавить по рынку» disabled', async () => {
    routes({
      'POST /api/trades/trade-sol/add/preview': () =>
        json(
          addPreview({
            amount: 250,
            amountAfter: 350,
            passed: false,
            checks: [
              {
                code: 'amount',
                passed: false,
                text: 'Сделка стала бы 350 USDT при пределе 300; добавить можно до 200 USDT',
              },
            ],
          }),
        ),
    });
    renderApp('/trades');
    await userEvent.click(await screen.findByRole('button', { name: 'Добавить SOLUSDT' }));
    const dialog = await screen.findByRole('dialog', { name: 'Добавить к SOLUSDT по рынку' });

    await userEvent.type(within(dialog).getByLabelText('Сумма добавки'), '250');

    expect(
      await within(dialog).findByText(
        'Сделка стала бы 350 USDT при пределе 300; добавить можно до 200 USDT',
      ),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Добавить по рынку' })).toBeDisabled();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Не добавлять' }));
    expect(screen.queryByRole('dialog', { name: 'Добавить к SOLUSDT по рынку' })).toBeNull();
  });

  it('names the whole position, with the adds, in the question before closing by the market', async () => {
    routes({
      'GET /api/trades': tradePage(
        [trade({ totalAmount: 205, adds: [tradeAdd({ state: 'filled', price: 105000 })] })],
        { closed: 37 },
      ),
    });
    renderApp('/trades');

    await userEvent.click(await screen.findByRole('button', { name: 'Закрыть SOLUSDT' }));

    const dialog = await screen.findByRole('dialog', { name: 'Закрыть SOLUSDT по рынку?' });
    expect(dialog).toHaveTextContent('Лонг на 205 USDT, сейчас');
  });

  it('divides the result now by the amount with the adds, as the window does', async () => {
    routes({
      'GET /api/trades': tradePage(
        [
          trade({
            totalAmount: 200,
            unrealised: 2,
            adds: [tradeAdd({ amount: 100, state: 'filled', price: 241 })],
          }),
        ],
        { closed: 37 },
      ),
    });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(row).toHaveTextContent('+2.00 USDT+1.0 %');
  });

  it('counts an add sent to the exchange as «добавка» and hides «Добавить» while an add waits', async () => {
    const sent = trade({
      totalAmount: 250,
      adds: [
        tradeAdd({ state: 'filled', price: 105000 }),
        tradeAdd({ at: 2, amount: 45, state: 'sent' }),
      ],
    });
    routes({ 'GET /api/trades': tradePage([sent], { closed: 37 }) });
    renderApp('/trades');

    const row = await screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
    expect(cells(row)[4]).toBe('250 · 3×вход 100 + добавки 150');
    expect(within(row).queryByRole('button', { name: 'Добавить SOLUSDT' })).toBeNull();
    expect(within(row).getByRole('button', { name: 'Закрыть SOLUSDT' })).toBeInTheDocument();
  });

  it('closes the window of the add with «×», says «без срока» of a trade by hand and outlines the amount not passed', async () => {
    routes({
      'GET /api/trades': tradePage([manualTrade({ symbol: 'XRPUSDT', side: 'short' })]),
      'POST /api/trades/trade-manual/add/preview': () =>
        json(
          addPreview({
            passed: false,
            checks: [{ code: 'amount', passed: false, text: 'Сделка стала бы больше предела' }],
          }),
        ),
    });
    renderApp('/trades');
    await userEvent.click(await screen.findByRole('button', { name: 'Добавить XRPUSDT' }));
    const dialog = await screen.findByRole('dialog', { name: 'Добавить к XRPUSDT по рынку' });

    expect(dialog).toHaveTextContent('вручную · без идеи, без срока');
    expect(dialog).not.toHaveTextContent('Срок, цель и плечо прежние');

    const field = within(dialog).getByLabelText('Сумма добавки');
    await userEvent.type(field, '250');
    await within(dialog).findByText('Сделка стала бы больше предела');
    expect(field).toBeInvalid();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Закрыть окно' }));
    expect(screen.queryByRole('dialog', { name: 'Добавить к XRPUSDT по рынку' })).toBeNull();
  });

  it('reads the count again after a refusal of the add, so the checks match it', async () => {
    let refused = false;
    routes({
      'POST /api/trades/trade-sol/add/preview': () =>
        json(
          refused
            ? addPreview({
                passed: false,
                checks: [{ code: 'open', passed: false, text: 'Ждёт другая добавка' }],
              })
            : addPreview(),
        ),
      'POST /api/trades/trade-sol/add': () => {
        refused = true;
        return json(
          {
            reasons: ['Ждёт другая добавка'],
            checks: [{ code: 'open', passed: false, text: 'Ждёт другая добавка' }],
          },
          409,
        );
      },
    });
    renderApp('/trades');
    await userEvent.click(await screen.findByRole('button', { name: 'Добавить SOLUSDT' }));
    const dialog = await screen.findByRole('dialog', { name: 'Добавить к SOLUSDT по рынку' });
    await userEvent.type(within(dialog).getByLabelText('Сумма добавки'), '105');
    const add = within(dialog).getByRole('button', { name: 'Добавить по рынку' });
    await waitFor(() => expect(add).toBeEnabled());

    await userEvent.click(add);

    const failed = await within(dialog).findByRole('list', { name: 'Проверки добавки' });
    await waitFor(() =>
      expect(within(failed).getByText('Ждёт другая добавка').closest('li')).toHaveAttribute(
        'data-passed',
        'false',
      ),
    );
    expect(within(dialog).queryByText('Сделка открыта, ждущей добавки нет')).toBeNull();
    expect(add).toBeDisabled();
  });

  // Scenario «Сделка ждёт входа»; a trade on a share has no add yet, a trade by hand has it.
  it('gives «Добавить» to an open trade of Bybit by an idea or by hand only', async () => {
    routes({
      'GET /api/trades': tradePage([
        trade({
          id: 't-pending',
          symbol: 'ARBUSDT',
          state: 'pending',
          entryPrice: null,
          unrealised: null,
        }),
        manualTrade({ symbol: 'XRPUSDT' }),
        shareTrade(),
      ]),
    });
    renderApp('/trades');

    expect(await screen.findByRole('button', { name: 'Добавить XRPUSDT' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Добавить ARBUSDT' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Добавить SBER' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Закрыть SBER' })).toBeInTheDocument();
  });
});
