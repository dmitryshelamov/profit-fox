import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Trade, TradeEvent } from '@/api/trades';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import {
  addPreview,
  manualTrade,
  riskSettings,
  riskState,
  shareRiskState,
  shareTrade,
  trade,
  tradeAdd,
  tradePage,
} from '@/test/trades';

const minute = 60_000;
const hour = 60 * minute;

/** A moment a whole number of minutes from now. */
const atMinutes = (minutes: number) => Math.floor(Date.now() / minute) * minute + minutes * minute;

/** A moment as the field of the end shows it in the zone of the browser: «2026-11-29T18:00». */
function local(ms: number): string {
  const at = new Date(ms);
  const two = (value: number) => String(value).padStart(2, '0');
  return `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())}T${two(at.getHours())}:${two(at.getMinutes())}`;
}

function routes(one: Trade | null, extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/risk/bybit/state': () => json(riskState()),
    'GET /api/risk/bybit/settings': () => json(riskSettings()),
    'GET /api/trades': tradePage(
      one === null || one.state === 'closed' || one.state === 'cancelled' ? [] : [one],
      {
        closed: 1,
      },
    ),
    ...(one === null
      ? {}
      : {
          [`GET /api/trades/${one.id}`]: () => json(one),
          // Change add-trade-events: the feed of the window, empty unless the test gives it.
          [`GET /api/trades/${one.id}/events`]: () => json({ events: [], fees: 0, funding: 0 }),
        }),
    ...extra,
  });
}

const window_ = (symbol = 'SOLUSDT') => screen.findByRole('dialog', { name: `Сделка ${symbol}` });
const endField = (dialog: HTMLElement) =>
  within(dialog).getByLabelText<HTMLInputElement>('Срок сделки');

// Change add-trade-window, task 5.3: spec idea-trades «Окно сделки».
describe('the window of a trade', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Открытая сделка».
  it('shows the pair, side, state, idea, account, amount, levels, result now, fees, funding and both ends', async () => {
    const until = atMinutes(150);
    routes(trade({ until, ideaUntil: until, fees: 0.06, funding: 0 }));
    renderApp('/trades?trade=trade-sol');

    const dialog = await window_();
    expect(within(dialog).getByRole('heading', { name: 'SOLUSDT' })).toBeInTheDocument();
    expect(dialog).toHaveTextContent('лонг');
    expect(dialog).toHaveTextContent('Открыта');
    expect(dialog).toHaveTextContent('breakout-long v7 · 1h · Основной');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · плечо100 · 3×Вход237.42Стоп231.38Цель245.54Сейчас+1.18 USDT · +1.2 %Комиссии0.06 USDTФандинг0.00 USDT',
    );
    expect(within(dialog).getByTestId('trade-ends')).toHaveTextContent(
      `Срок идеи${String(new Date(until).getDate()).padStart(2, '0')}`,
    );
    expect(endField(dialog).value).toBe(local(until));
    expect(within(dialog).getByRole('button', { name: 'Закрыть по рынку' })).toBeInTheDocument();
  });

  // Scenario «Закрытая сделка».
  it('shows a closed trade with its entry and exit, reason, outcome, fees, funding and the result of the idea, read only', async () => {
    const closed = trade({
      state: 'closed',
      side: 'short',
      closeReason: 'target',
      entryPrice: 14.82,
      exitPrice: 14.412,
      openedAt: Date.UTC(2026, 10, 28, 8, 30),
      closedAt: Date.UTC(2026, 10, 28, 9, 2),
      result: 2.74,
      resultShare: 0.0274,
      fees: 0.11,
      ideaResult: 0.0289,
      unrealised: null,
    });
    routes(closed);
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · плечо100 · 3×Вход14.8200 · 28.11 11:30Выход14.4120 · 28.11 12:02Чем закрытапо целиИтог+2.74 USDT · +2.7 %Комиссии0.11 USDTФандинг0.00 USDTИтог идеи+2.89 %',
    );
    expect(within(dialog).queryByLabelText('Срок сделки')).toBeNull();
    expect(within(dialog).queryByRole('button', { name: 'Сохранить срок' })).toBeNull();
    expect(within(dialog).queryByRole('button', { name: 'Закрыть по рынку' })).toBeNull();
    expect(within(dialog).getByTestId('trade-ends')).toHaveTextContent('Срок сделки');
  });

  // Scenario «Отменённая сделка».
  it('shows a cancelled trade with its reason and no outcome', async () => {
    routes(
      trade({
        state: 'cancelled',
        reason: 'вход не ушёл вовремя',
        entryPrice: null,
        unrealised: null,
      }),
    );
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    expect(dialog).toHaveTextContent('Отменена');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · плечо100 · 3×Причина отменывход не ушёл вовремя',
    );
    expect(dialog).not.toHaveTextContent('Итог');
  });

  // A trade in «Ошибка» shows its reason, and its end as text.
  it('shows the reason of a trade in error and its end without the field', async () => {
    routes(trade({ state: 'error', reason: 'позиция на бирже больше сделки' }));
    renderApp('/trades?trade=trade-sol');

    const dialog = await window_();
    expect(within(dialog).getByText('позиция на бирже больше сделки')).toHaveClass('text-err');
    expect(within(dialog).queryByLabelText('Срок сделки')).toBeNull();
    expect(within(dialog).queryByRole('button', { name: 'Сохранить срок' })).toBeNull();
  });

  // Scenario «Фиксация прибыли в окне»: the marks of the row.
  it('shows the stop in the breakeven, the levels filled and the share left as the row does', async () => {
    routes(
      trade({
        breakeven: true,
        activeStop: 237.67,
        heldShare: 0.5,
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
            quantity: 0.2,
            status: 'sent',
            refusal: null,
            trigger: null,
            share: null,
          },
        ],
      }),
    );
    renderApp('/trades?trade=trade-sol');

    const summary = within(await window_()).getByTestId('trade-summary');
    expect(within(summary).getByText('в ноль')).toBeInTheDocument();
    expect(within(summary).getByText('237.67')).toBeInTheDocument();
    expect(within(summary).getByText('рубежи 1 из 2')).toBeInTheDocument();
    expect(within(summary).getByText('осталось 50 %')).toBeInTheDocument();
  });

  it('names a close by a level as the row does', async () => {
    routes(
      trade({
        state: 'closed',
        closeReason: 'milestone',
        result: 1.2,
        resultShare: 0.012,
        unrealised: null,
      }),
    );
    renderApp('/trades?tab=closed&trade=trade-sol');

    expect(within(await window_()).getByText('по рубежу')).toHaveClass('text-ok');
  });

  // Scenario «Сделка закрылась при открытом окне».
  it('shows within 5 seconds that the trade closed by its stop, and the field of the end goes', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    let current = trade();
    routes(current, { 'GET /api/trades/trade-sol': () => json(current) });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    expect(endField(dialog)).toBeInTheDocument();

    current = trade({
      state: 'closed',
      closeReason: 'stop',
      result: -2.33,
      resultShare: -0.0233,
      unrealised: null,
    });
    await act(() => vi.advanceTimersByTimeAsync(5100));

    await waitFor(() => expect(dialog).toHaveTextContent('Закрыта'));
    expect(dialog).toHaveTextContent('по стопу');
    expect(dialog).toHaveTextContent('-2.33 USDT');
    expect(within(dialog).queryByLabelText('Срок сделки')).toBeNull();
  });

  // Scenario «Ссылка на график».
  it('leads to the page of the pair on the timeframe of the idea with the idea chosen', async () => {
    routes(trade());
    const app = renderApp('/trades?trade=trade-sol');

    await userEvent.click(within(await window_()).getByRole('link', { name: 'График пары →' }));

    await waitFor(() => expect(app.history.location.pathname).toBe('/market/SOLUSDT'));
    expect(app.history.location.search).toContain('timeframe=1h');
    expect(app.history.location.search).toContain('idea=idea-sol');
  });

  // Scenario «Сделки нет».
  it('says the trade is not found and closes by its button', async () => {
    routes(null);
    const app = renderApp('/trades?trade=missing');

    const dialog = await screen.findByRole('dialog', { name: 'Сделка не найдена' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Закрыть окно' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(app.history.location.search).not.toContain('trade=');
  });

  it('closes by «Готово» and leaves «Сделки» under it', async () => {
    routes(trade());
    const app = renderApp('/trades?trade=trade-sol');

    await userEvent.click(within(await window_()).getByRole('button', { name: 'Готово' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(app.history.location.search).not.toContain('trade=');
    expect(screen.getByRole('row', { name: /SOLUSDT/ })).toBeInTheDocument();
  });
});

// Change add-trade-window, task 5.4: spec idea-trades «Срок в окне сделки».
describe('the end in the window of a trade', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Кнопка „+4 ч“».
  it('moves the end in the field by 4 hours and tells when the trade would close, saving nothing', async () => {
    const until = atMinutes(120);
    const requests = routes(trade({ until, ideaUntil: until }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+4 ч' }));

    expect(endField(dialog).value).toBe(local(until + 4 * hour));
    expect(within(dialog).getByTestId('end-state')).toHaveTextContent(
      /^закроется через 5 ч 5\d мин/,
    );
    expect(requests.some((request) => request.method === 'PUT')).toBe(false);
  });

  it('adds an hour and a day to the end in the field, not to now', async () => {
    const until = atMinutes(120);
    routes(trade({ until, ideaUntil: until }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: '+1 д' }));

    expect(endField(dialog).value).toBe(local(until + 25 * hour));
    expect(within(dialog).getByTestId('end-state')).toHaveTextContent(/^закроется через 1 д 2 ч/);
  });

  // Scenario «Сохранить срок».
  it('saves the end, stays open, and the row shows the time left to it and «срок изменён»', async () => {
    const until = atMinutes(30);
    let current = trade({ until, ideaUntil: until });
    const requests = routes(current, {
      'GET /api/trades': () => tradePage([current])(new Request('http://x')),
      'GET /api/trades/trade-sol': () => json(current),
      'PUT /api/trades/trade-sol/until': async (request) => {
        const body = (await request.clone().json()) as { until: number };
        current = trade({ until: body.until, ideaUntil: until });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/until')).toEqual([
      { until: until + 2 * hour },
    ]);
    await waitFor(() =>
      expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled(),
    );
    expect(endField(dialog).value).toBe(local(until + 2 * hour));
    expect(screen.getByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    const row = screen.getByRole('row', { name: /SOLUSDT/, hidden: true });
    expect(row).toHaveTextContent('срок изменён');
    expect(row).toHaveTextContent(/2 ч (29|30) мин/);
  });

  // Scenario «Срок не меняли».
  it('does not save an end equal to the end of the trade', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');

    expect(within(await window_()).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
  });

  // Scenario «Срок позже срока идеи».
  it('warns that an end later than the end of the idea runs outside its statistics', async () => {
    const until = atMinutes(30);
    routes(trade({ until, ideaUntil: until }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));

    expect(
      within(dialog).getByText(
        'на 2 ч позже срока идеи — это время сделка идёт вне статистики идеи',
      ),
    ).toHaveClass('text-warn');
  });

  // Scenario «Срок ближе минуты».
  it('says an end nearer than a minute or past is too near and does not save it', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(endField(dialog), { target: { value: local(Date.now()) } });

    expect(within(dialog).getByTestId('end-state')).toHaveTextContent(
      'срок ближе минуты — сделку закрывает «Закрыть по рынку»',
    );
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
  });

  // Review of add-trade-window: the field reports the year as it is typed digit by digit, «0002», «0020», «0202», «2026».
  it('keeps a year typed digit by digit in the field and takes the whole year as the end', async () => {
    const until = atMinutes(120);
    routes(trade({ until, ideaUntil: until }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    const later = local(until + 2 * hour);
    const typing = later.replace(/^\d{4}/, '0002');

    fireEvent.change(endField(dialog), { target: { value: typing } });

    expect(endField(dialog).value).toBe(typing);

    fireEvent.change(endField(dialog), { target: { value: later } });

    expect(endField(dialog).value).toBe(later);
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeEnabled();
  });

  // Scenario «Кнопка „Срок идеи“».
  it('puts the end of the idea in the field', async () => {
    const ideaUntil = atMinutes(30);
    routes(trade({ until: ideaUntil + 2 * hour, ideaUntil }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Срок идеи' }));

    expect(endField(dialog).value).toBe(local(ideaUntil));
  });

  // Scenario «Срок идеи прошёл».
  it('has no button «Срок идеи» once the end of the idea passed', async () => {
    routes(trade({ until: atMinutes(60), ideaUntil: atMinutes(-30) }));
    renderApp('/trades?trade=trade-sol');

    expect(within(await window_()).queryByRole('button', { name: 'Срок идеи' })).toBeNull();
  });

  // Scenario «Отказ сервера».
  it('shows the refusal of the server and stays open', async () => {
    routes(trade(), {
      'PUT /api/trades/trade-sol/until': () =>
        json({ status: 409, detail: 'Сделка уже закрывается.' }, 409),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Сделка уже закрывается.');
    expect(screen.getByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
  });

  // Scenario «Сделка в „Ошибке“» and the other states: the end as text.
  it('shows the end without the field for a trade not open', async () => {
    for (const state of ['pending', 'closing', 'error'] as const) {
      routes(trade({ state }));
      const app = renderApp('/trades?trade=trade-sol');
      const dialog = await window_();
      expect(within(dialog).queryByLabelText('Срок сделки')).toBeNull();
      expect(within(dialog).getByTestId('trade-ends')).toHaveTextContent('Срок сделки');
      app.unmount();
      vi.unstubAllGlobals();
    }
  });

  // The window reads the trade every 5 s; an end not saved stays in the field.
  it('keeps the end not saved in the field when the trade is read again', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const until = atMinutes(120);
    const requests = routes(trade({ until, ideaUntil: until }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await act(() => vi.advanceTimersByTimeAsync(5100));

    expect(
      requests.filter((request) => new URL(request.url).pathname === '/api/trades/trade-sol')
        .length,
    ).toBeGreaterThanOrEqual(2);
    expect(endField(dialog).value).toBe(local(until + hour));
  });
});

// Change add-trade-window, task 5.5: spec idea-trades «Закрытие из окна сделки».
describe('the close from the window of a trade', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Закрыть из окна».
  it('asks the question of the row and closes by the market on the answer; the window does not come back', async () => {
    const requests = routes(trade(), {
      'POST /api/trades/trade-sol/close': () => json(trade({ state: 'closing' })),
    });
    const app = renderApp('/trades?trade=trade-sol');

    await userEvent.click(
      within(await window_()).getByRole('button', { name: 'Закрыть по рынку' }),
    );

    const question = await screen.findByRole('dialog', { name: 'Закрыть SOLUSDT по рынку?' });
    expect(screen.queryByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeNull();
    expect(question).toHaveTextContent('Лонг на 100 USDT, сейчас +1.18 USDT');
    await userEvent.click(within(question).getByRole('button', { name: 'Закрыть по рынку' }));

    await waitFor(() =>
      expect(requests.some((request) => request.url.endsWith('/api/trades/trade-sol/close'))).toBe(
        true,
      ),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(app.history.location.search).not.toContain('trade=');
  });

  // Scenario «Передумали».
  it('closes nothing when the owner does not confirm, and the window does not come back', async () => {
    const requests = routes(trade());
    renderApp('/trades?trade=trade-sol');

    await userEvent.click(
      within(await window_()).getByRole('button', { name: 'Закрыть по рынку' }),
    );
    const question = await screen.findByRole('dialog', { name: 'Закрыть SOLUSDT по рынку?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Не закрывать' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(requests.some((request) => request.method === 'POST')).toBe(false);
  });

  // Scenario «Сделка не открыта».
  it('has no «Закрыть по рынку» for a trade not open', async () => {
    for (const state of ['pending', 'closing', 'error', 'closed', 'cancelled'] as const) {
      routes(trade({ state }));
      const app = renderApp(
        `/trades?${state === 'closed' || state === 'cancelled' ? 'tab=closed&' : ''}trade=trade-sol`,
      );
      expect(
        within(await window_()).queryByRole('button', { name: 'Закрыть по рынку' }),
        state,
      ).toBeNull();
      app.unmount();
      vi.unstubAllGlobals();
    }
  });
});

const stopField = (dialog: HTMLElement) =>
  within(dialog).getByLabelText<HTMLInputElement>('Стоп идеи');
const saveStop = (dialog: HTMLElement) =>
  within(dialog).getByRole('button', { name: 'Сохранить стоп' });
const savePlan = (dialog: HTMLElement) =>
  within(dialog).getByRole('button', { name: 'Сохранить план' });

/** The plan of the spec: breakeven after +1 % at 237.68, a level +2 % → 50 % standing, trailing after +3 % by 1 %. */
const planned = (overrides: Partial<Trade> = {}) =>
  trade({
    breakevenTrigger: 1,
    breakevenPrice: 237.68,
    levels: [
      {
        level: 1,
        price: 242.17,
        quantity: 0.2,
        status: 'sent',
        refusal: null,
        trigger: 2,
        share: 50,
      },
    ],
    trailing: 'placed',
    trailingTrigger: 3,
    trailingDistance: 1,
    ...overrides,
  });

// Change edit-trade-stop-and-plan, task 7.2: spec idea-trades «Защита в окне сделки», the stop.
describe('the stop in the protection of a trade', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Change hand-stop-over-loss-limit, task 5.2: a stop set by hand beyond the limit stands «руками» and goes to Bybit; its
  // field shows the stop by hand, not the stop of the idea at the click.
  it('tells a saved stop by hand beyond the limit as «руками» going to Bybit, its price in the field', async () => {
    routes(trade({ stop: 228, stopSource: 'hand', activeStop: 228, stopMoved: true }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
      'Стоп сделки228.00 · руками',
    );
    expect(stopField(dialog).value).toBe('228');
    expect(within(dialog).getByTestId('stop-state')).toHaveTextContent('ставится на бирже');
    expect(within(dialog).getByTestId('trade-protection')).not.toHaveTextContent('предел');
    expect(saveStop(dialog)).toBeDisabled();
  });

  // Scenario «Открытая сделка с планом»: the stop.
  it('shows the stop of the idea in its field and the stop in force with its source', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    const block = within(dialog).getByTestId('trade-protection');
    expect(within(block).getByRole('heading', { name: /Защита сделки/ })).toHaveTextContent(
      'только эта сделка: идея и «Риск» не меняются',
    );
    expect(block).toHaveTextContent('Стоп сделки231.38 · стоп идеи');
    expect(stopField(dialog).value).toBe('231.38');
  });

  it('names the stop at the limit and the stop in the breakeven by their sources', async () => {
    routes(trade({ stop: 230.28, activeStop: 230.28, stopSource: 'limit' }));
    renderApp('/trades?trade=trade-sol');
    expect(within(await window_()).getByTestId('trade-protection')).toHaveTextContent(
      'Стоп сделки230.28 · по пределу 3 %',
    );
  });

  // Scenario «Стоп дальше предела» (change hand-stop-over-loss-limit, task 5.2): nothing about the limit before the save,
  // and the stop stands as typed «руками» after it.
  it('does not write about the limit for a stop beyond it and shows it «руками» once saved', async () => {
    let current = trade();
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'PUT /api/trades/trade-sol/stop': () => {
        current = trade({ stop: 228, stopSource: 'hand', activeStop: 228, stopMoved: true });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(stopField(dialog), { target: { value: '228.00' } });

    expect(within(dialog).getByTestId('stop-state')).toBeEmptyDOMElement();
    expect(within(dialog).getByTestId('trade-protection')).not.toHaveTextContent('предел');
    expect(requests.some((request) => request.method === 'PUT')).toBe(false);

    await userEvent.click(saveStop(dialog));

    await waitFor(() =>
      expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
        'Стоп сделки228.00 · руками',
      ),
    );
  });

  it('does not write about the limit for a short either', async () => {
    routes(trade({ side: 'short', clickPrice: 237.4, limitStop: 244.52, ideaStop: 243 }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(stopField(dialog), { target: { value: '246' } });
    expect(within(dialog).getByTestId('stop-state')).toBeEmptyDOMElement();
  });

  // Scenario «Сохранить стоп».
  it('saves the stop, stays open and says the stop is being set at Bybit', async () => {
    let current = trade();
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'PUT /api/trades/trade-sol/stop': async (request) => {
        const body = (await request.clone().json()) as { stop: number };
        current = trade({
          stop: body.stop,
          stopSource: 'hand',
          activeStop: body.stop,
          stopMoved: true,
        });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(stopField(dialog), { target: { value: '233.00' } });
    await userEvent.click(saveStop(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/stop')).toEqual([{ stop: 233 }]);
    await waitFor(() =>
      expect(within(dialog).getByTestId('stop-state')).toHaveTextContent('ставится на бирже'),
    );
    expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
      'Стоп сделки233.00 · руками',
    );
    expect(stopField(dialog).value).toBe('233');
    expect(saveStop(dialog)).toBeDisabled();
    expect(screen.getByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
  });

  // Scenario «Стоп не меняли».
  it('does not save a stop equal to the stop of the idea, an empty one or a word', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(saveStop(dialog)).toBeDisabled();
    fireEvent.change(stopField(dialog), { target: { value: '231.380' } });
    expect(saveStop(dialog)).toBeDisabled();
    fireEvent.change(stopField(dialog), { target: { value: '' } });
    expect(saveStop(dialog)).toBeDisabled();
    fireEvent.change(stopField(dialog), { target: { value: 'abc' } });
    expect(saveStop(dialog)).toBeDisabled();
    fireEvent.change(stopField(dialog), { target: { value: '232' } });
    expect(saveStop(dialog)).toBeEnabled();
  });

  // Scenario «Стоп не меняли» for a stop set by hand: the field holds it, and the stop of the idea is another price.
  it('does not save a stop equal to the stop by hand', async () => {
    routes(trade({ stop: 228, stopSource: 'hand', activeStop: 228 }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(saveStop(dialog)).toBeDisabled();
    fireEvent.change(stopField(dialog), { target: { value: '231.38' } });
    expect(saveStop(dialog)).toBeEnabled();
    fireEvent.change(stopField(dialog), { target: { value: '228.0' } });
    expect(saveStop(dialog)).toBeDisabled();
  });

  // Scenario «Идея без стопа».
  it('leaves the field empty for an idea without a stop and takes the price typed as its stop', async () => {
    const requests = routes(
      trade({ ideaStop: null, stop: 230.28, activeStop: 230.28, stopSource: 'limit' }),
      {
        'PUT /api/trades/trade-sol/stop': () =>
          json(trade({ stop: 232, stopSource: 'hand', activeStop: 232 })),
      },
    );
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(stopField(dialog).value).toBe('');
    expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
      'Стоп сделки230.28 · по пределу 3 %',
    );
    fireEvent.change(stopField(dialog), { target: { value: '232' } });
    await userEvent.click(saveStop(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/stop')).toEqual([{ stop: 232 }]);
  });

  // Scenario «Биржа отказала»: the stop.
  it('shows the refusal of Bybit under the field of the stop', async () => {
    routes(trade({ stopRefusal: 'Bybit не принял стоп 233.00: на бирже прежний 231.38.' }));
    renderApp('/trades?trade=trade-sol');

    expect(within(await window_()).getByTestId('stop-state').firstChild).toHaveClass('text-err');
    expect(within(await window_()).getByTestId('stop-state')).toHaveTextContent(
      'Bybit не принял стоп 233.00: на бирже прежний 231.38.',
    );
  });

  it('shows the refusal of the server to a stop as an alert and stays open', async () => {
    routes(trade(), {
      'PUT /api/trades/trade-sol/stop': () =>
        json({ status: 409, detail: 'Сделка уже закрывается.' }, 409),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(stopField(dialog), { target: { value: '232' } });
    await userEvent.click(saveStop(dialog));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Сделка уже закрывается.');
    expect(stopField(dialog).value).toBe('232');
  });

  // Scenario «Сделка не открыта».
  it('shows the protection as text without the buttons for a trade not open', async () => {
    for (const state of ['pending', 'closing', 'error', 'closed', 'cancelled'] as const) {
      routes(
        planned({
          state,
          levels: [
            {
              level: 1,
              price: 239.79,
              quantity: 0.2,
              status: 'filled',
              refusal: null,
              trigger: 1,
              share: 50,
            },
            {
              level: 2,
              price: 244.54,
              quantity: 0.12,
              status: 'cancelled',
              refusal: 'снят',
              trigger: 3,
              share: 30,
            },
          ],
          trailingDistance: 0.7,
          trailingTrigger: 1.5,
        }),
      );
      const closed = state === 'closed' || state === 'cancelled';
      const app = renderApp(`/trades?${closed ? 'tab=closed&' : ''}trade=trade-sol`);
      const dialog = await window_();
      const block = within(dialog).getByTestId('trade-protection');

      expect(block, state).toHaveTextContent('Стоп идеи231.38');
      expect(block, state).toHaveTextContent('Безубытокпосле +1 % → 237.68');
      expect(block, state).toHaveTextContent('+1 % → 50 % исполнен · +3 % → 30 % снят');
      expect(block, state).toHaveTextContent('после +1.5 %, расстояние 0.7 %');
      expect(within(dialog).queryByRole('button', { name: 'Сохранить стоп' }), state).toBeNull();
      expect(within(dialog).queryByRole('button', { name: 'Вернуть к риску' }), state).toBeNull();
      expect(within(dialog).queryByRole('button', { name: 'Сохранить план' }), state).toBeNull();
      expect(within(dialog).queryByLabelText('Стоп идеи'), state).toBeNull();
      app.unmount();
      vi.unstubAllGlobals();
    }
  });
  // Change hand-stop-over-loss-limit, task 5.2: a trade closing with a stop by hand shows it as text, without the buttons.
  it('shows the stop by hand of a trade not open as text without «Вернуть к риску»', async () => {
    routes(trade({ state: 'closing', stop: 228, stopSource: 'hand', activeStop: 228 }));
    renderApp('/trades?trade=trade-sol');
    const block = within(await window_()).getByTestId('trade-protection');

    expect(block).toHaveTextContent('Стоп сделки228.00 · руками');
    expect(block).toHaveTextContent('Стоп идеи228.00');
    expect(within(block).queryByRole('button', { name: 'Вернуть к риску' })).toBeNull();
  });

  // Scenario «Вернуть к риску».
  it('takes the stop by hand back to the risk: the stop of the idea in the field, going to Bybit, no button', async () => {
    let current = trade({ stop: 228, stopSource: 'hand', activeStop: 228 });
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'DELETE /api/trades/trade-sol/stop': () => {
        current = trade({ stopMoved: true });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Вернуть к риску' }));

    await waitFor(() => expect(stopField(dialog).value).toBe('231.38'));
    expect(requests.filter((request) => request.method === 'DELETE')).toHaveLength(1);
    expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
      'Стоп сделки231.38 · стоп идеи',
    );
    expect(within(dialog).getByTestId('stop-state')).toHaveTextContent('ставится на бирже');
    expect(within(dialog).queryByRole('button', { name: 'Вернуть к риску' })).toBeNull();
  });

  // Scenario «Без стопа руками».
  it('has no «Вернуть к риску» for a stop of the idea or at the limit', async () => {
    for (const shown of [
      trade(),
      trade({ stop: 230.28, activeStop: 230.28, stopSource: 'limit' }),
    ]) {
      routes(shown);
      const app = renderApp('/trades?trade=trade-sol');

      expect(
        within(await window_()).queryByRole('button', { name: 'Вернуть к риску' }),
        shown.stopSource,
      ).toBeNull();
      app.unmount();
      vi.unstubAllGlobals();
    }
  });

  it('shows the refusal of «Вернуть к риску» under the field and keeps the stop by hand', async () => {
    routes(trade({ stop: 228, stopSource: 'hand', activeStop: 228 }), {
      'DELETE /api/trades/trade-sol/stop': () =>
        json({ status: 409, detail: 'Стоп по «Риску» 230.28 уже за ценой 229.90.' }, 409),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Вернуть к риску' }));

    const alert = await within(dialog).findByRole('alert');
    expect(alert).toHaveTextContent('Стоп по «Риску» 230.28 уже за ценой 229.90.');
    expect(alert.previousElementSibling).toHaveAttribute('data-testid', 'stop-state');
    expect(stopField(dialog).value).toBe('228');
    expect(screen.getByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
  });
});

// Change edit-trade-stop-and-plan, task 7.3: spec idea-trades «Защита в окне сделки», the breakeven, levels and trailing.
describe('the plan in the protection of a trade', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Открытая сделка с планом».
  it('shows the breakeven as text, the level with its price, quantity and state, and the trailing fields', async () => {
    routes(planned());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    const block = within(dialog).getByTestId('trade-protection');
    expect(block).toHaveTextContent('Безубытокпосле +1 % → 237.68');
    const row = within(block).getByTestId('level-row');
    expect(within(row).getByLabelText<HTMLInputElement>('Порог рубежа 1').value).toBe('2');
    expect(within(row).getByLabelText<HTMLInputElement>('Доля рубежа 1').value).toBe('50');
    expect(row).toHaveTextContent('242.17');
    expect(row).toHaveTextContent('0.2 SOL');
    expect(row).toHaveTextContent('стоит');
    expect(within(block).getByLabelText<HTMLInputElement>('Включить после, %').value).toBe('3');
    expect(within(block).getByLabelText<HTMLInputElement>('Расстояние, %').value).toBe('1');
    expect(block).toHaveTextContent('→ 244.54');
    expect(block).toHaveTextContent('= 2.37');
  });

  // Scenario «Исполненный рубеж».
  it('shows a level filled as «исполнен» with its fields and its removal disabled', async () => {
    routes(
      planned({
        levels: [
          {
            level: 1,
            price: 239.79,
            quantity: 0.2,
            status: 'filled',
            refusal: null,
            trigger: 1,
            share: 50,
          },
        ],
      }),
    );
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    const row = within(dialog).getByTestId('level-row');
    expect(row).toHaveTextContent('исполнен');
    expect(within(row).getByLabelText('Порог рубежа 1')).toBeDisabled();
    expect(within(row).getByLabelText('Доля рубежа 1')).toBeDisabled();
    expect(within(row).getByRole('button', { name: 'Убрать рубеж 1' })).toBeDisabled();
  });

  // Scenario «Добавить рубеж».
  it('adds a level with its price and quantity counted here, sends only the levels not filled, and shows its state', async () => {
    let current = trade({
      levels: [
        {
          level: 1,
          price: 239.79,
          quantity: 0.2,
          status: 'filled',
          refusal: null,
          trigger: 1,
          share: 50,
        },
      ],
    });
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'PUT /api/trades/trade-sol/plan': () => {
        current = trade({
          levels: [
            ...current.levels,
            {
              level: 2,
              price: 244.54,
              quantity: 0.12,
              status: 'pending',
              refusal: null,
              trigger: 3,
              share: 30,
            },
          ],
        });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    expect(savePlan(dialog)).toBeDisabled();

    await userEvent.click(within(dialog).getByRole('button', { name: '+ рубеж' }));
    fireEvent.change(within(dialog).getByLabelText('Порог рубежа 2'), { target: { value: '3' } });
    fireEvent.change(within(dialog).getByLabelText('Доля рубежа 2'), { target: { value: '30' } });

    const rows = within(dialog).getAllByTestId('level-row');
    expect(rows[1]).toHaveTextContent('244.54');
    expect(rows[1]).toHaveTextContent('0.12 SOL');
    await userEvent.click(savePlan(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/plan')).toEqual([
      { levels: [{ trigger: 3, share: 30 }], trailingTrigger: null, trailingDistance: null },
    ]);
    await waitFor(() =>
      expect(within(dialog).getAllByTestId('level-row')[1]).toHaveTextContent('ставится на бирже'),
    );
    expect(savePlan(dialog)).toBeDisabled();
  });

  it('counts the price of a level of a short below the entry', async () => {
    routes(trade({ side: 'short' }));
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+ рубеж' }));
    fireEvent.change(within(dialog).getByLabelText('Порог рубежа 1'), { target: { value: '2' } });

    expect(within(dialog).getByTestId('level-row')).toHaveTextContent('232.67');
  });

  it('removes a level not filled and sends the plan without it', async () => {
    const requests = routes(planned(), {
      'PUT /api/trades/trade-sol/plan': () => json(trade()),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Убрать рубеж 1' }));
    await userEvent.click(savePlan(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/plan')).toEqual([
      { levels: [], trailingTrigger: 3, trailingDistance: 1 },
    ]);
  });

  it('sends the trailing stop typed, and none when both fields are cleared', async () => {
    const requests = routes(planned(), {
      'PUT /api/trades/trade-sol/plan': () => json(trade()),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(within(dialog).getByLabelText('Включить после, %'), { target: { value: '' } });
    fireEvent.change(within(dialog).getByLabelText('Расстояние, %'), { target: { value: '' } });
    await userEvent.click(savePlan(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/plan')).toEqual([
      { levels: [{ trigger: 2, share: 50 }], trailingTrigger: null, trailingDistance: null },
    ]);
  });

  it('shows the state of the trailing stop: being cleared, refused', async () => {
    routes(planned({ trailing: 'clearing' }));
    const app = renderApp('/trades?trade=trade-sol');
    expect(within(await window_()).getByTestId('trade-protection')).toHaveTextContent(
      'снимается на бирже',
    );
    app.unmount();
    vi.unstubAllGlobals();

    routes(planned({ trailing: 'refused', trailingRefusal: 'Bybit отклонил трейлинг' }));
    renderApp('/trades?trade=trade-sol');
    expect(within(await window_()).getByText('Bybit отклонил трейлинг')).toHaveClass('text-err');
  });

  // Scenario «Сделка без плана».
  it('says the breakeven is not set, the levels are none with «+ рубеж», and leaves the trailing fields empty', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    const block = within(dialog).getByTestId('trade-protection');
    expect(block).toHaveTextContent('Безубытокне задан');
    expect(block).toHaveTextContent('рубежей нет');
    expect(within(block).getByRole('button', { name: '+ рубеж' })).toBeInTheDocument();
    expect(within(block).queryByTestId('level-row')).toBeNull();
    expect(within(block).getByLabelText<HTMLInputElement>('Включить после, %').value).toBe('');
    expect(within(block).getByLabelText<HTMLInputElement>('Расстояние, %').value).toBe('');
  });

  // Scenario «Отказ сервера».
  it('shows the refusal at the row of the level, stays open and keeps the input', async () => {
    routes(trade(), {
      'PUT /api/trades/trade-sol/plan': () =>
        json(
          {
            errors: [
              { code: 'passed', reason: 'цена 241.00 уже прошла рубеж 239.79', field: 'levels[0]' },
            ],
          },
          422,
        ),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: '+ рубеж' }));
    fireEvent.change(within(dialog).getByLabelText('Порог рубежа 1'), { target: { value: '1' } });
    fireEvent.change(within(dialog).getByLabelText('Доля рубежа 1'), { target: { value: '50' } });
    await userEvent.click(savePlan(dialog));

    expect(await within(dialog).findByText('цена 241.00 уже прошла рубеж 239.79')).toHaveClass(
      'text-err',
    );
    expect(screen.getByRole('dialog', { name: 'Сделка SOLUSDT' })).toBeInTheDocument();
    expect(within(dialog).getByLabelText<HTMLInputElement>('Порог рубежа 1').value).toBe('1');
    expect(within(dialog).getByLabelText<HTMLInputElement>('Доля рубежа 1').value).toBe('50');
  });

  it('shows the refusal of the state of a plan as an alert', async () => {
    routes(trade(), {
      'PUT /api/trades/trade-sol/plan': () =>
        json({ status: 409, detail: 'Сделка уже закрывается.' }, 409),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(within(dialog).getByLabelText('Включить после, %'), {
      target: { value: '2' },
    });
    await userEvent.click(savePlan(dialog));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Сделка уже закрывается.');
  });

  // Scenario «Биржа отказала»: the level.
  it('shows the refusal of Bybit at the row of the level', async () => {
    routes(
      planned({
        levels: [
          {
            level: 1,
            price: 242.17,
            quantity: 0.2,
            status: 'rejected',
            refusal: 'меньше минимума 0.1',
            trigger: 2,
            share: 50,
          },
        ],
      }),
    );
    renderApp('/trades?trade=trade-sol');

    expect(within(await window_()).getByText('меньше минимума 0.1')).toHaveClass('text-err');
  });

  // Scenario «Обновление не стирает ввод».
  it('keeps the stop, the levels and the trailing not saved when the trade is read again', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const requests = routes(planned());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    fireEvent.change(stopField(dialog), { target: { value: '232.5' } });
    fireEvent.change(within(dialog).getByLabelText('Порог рубежа 1'), { target: { value: '4' } });
    await userEvent.click(within(dialog).getByRole('button', { name: '+ рубеж' }));
    fireEvent.change(within(dialog).getByLabelText('Доля рубежа 2'), { target: { value: '10' } });
    fireEvent.change(within(dialog).getByLabelText('Расстояние, %'), { target: { value: '2' } });
    await act(() => vi.advanceTimersByTimeAsync(5100));

    expect(
      requests.filter((request) => new URL(request.url).pathname === '/api/trades/trade-sol')
        .length,
    ).toBeGreaterThanOrEqual(2);
    expect(stopField(dialog).value).toBe('232.5');
    expect(within(dialog).getByLabelText<HTMLInputElement>('Порог рубежа 1').value).toBe('4');
    expect(within(dialog).getByLabelText<HTMLInputElement>('Доля рубежа 2').value).toBe('10');
    expect(within(dialog).getByLabelText<HTMLInputElement>('Расстояние, %').value).toBe('2');
  });

  // The body scrolls, the header and the footer stay.
  it('scrolls the body of the window when it is taller than the screen, with the header and the footer pinned', async () => {
    routes(planned());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(dialog).toHaveClass('max-h-[calc(100dvh-2rem)]', 'overflow-hidden');
    const body = within(dialog).getByTestId('trade-body');
    expect(body).toHaveClass('overflow-y-auto', 'min-h-0');
    expect(body).toContainElement(within(dialog).getByTestId('trade-protection'));
    expect(body).not.toContainElement(dialog.querySelector('header'));
    expect(body).not.toContainElement(dialog.querySelector('footer'));
    expect(dialog.querySelector('footer')).toHaveClass('shrink-0');
  });
});

/** The routes of a window of a share trade: the risk of both exchanges and the trade. */
function shareRoutes(one: Trade, extra: Record<string, FakeRoute> = {}) {
  return routes(one, {
    'GET /api/risk/tinvest/state': () => json(shareRiskState()),
    ...extra,
  });
}

// Change take-moex-idea-trades, task 10.4: spec idea-trades «Сделка по акции в окне сделки»; change
// edit-share-trade-stop-and-end, tasks 5.1 and 5.2: «Стоп сделки по акции руками», «Срок сделки по акции продлевается»,
// «План сделки по акции не правится».
describe('the window of a trade of a share', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Окно открытой сделки по акции».
  it('shows the ticker with the company, the roubles with the lots without leverage, the carry charge and the time left', async () => {
    shareRoutes(shareTrade({ fees: 9.2, feeEstimated: true, funding: -28 }));
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByRole('heading', { name: 'SBER' })).toBeInTheDocument();
    expect(dialog).toHaveTextContent('Сбер Банк');
    expect(dialog).toHaveTextContent('лонг');
    expect(dialog).toHaveTextContent('Открыта');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · лоты9 201 ₽ · 3 лота',
    );
    expect(within(dialog).getByTestId('trade-summary')).not.toHaveTextContent('×');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent('Вход306.70');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сейчас+120.00 ₽ · +1.3 %',
    );
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent('Комиссии9.20 ₽');
    expect(within(dialog).getByText('комиссия уточняется')).toBeInTheDocument();
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Плата за перенос28.00 ₽',
    );
    expect(within(dialog).queryByText('Фандинг')).toBeNull();
    expect(within(dialog).getByTestId('trade-ends')).toHaveTextContent(
      'осталось 1 ч 30 мин торгов',
    );
    expect(within(dialog).getByRole('button', { name: 'Закрыть по рынку' })).toBeEnabled();
  });

  // Change edit-share-trade-stop-and-end, task 5.2: scenario «Плюс час торгового времени» — the end moves in trading time
  // by the buttons, with no field of a date, and the line tells the time left before and after the save.
  it('moves the end by an hour of trading time with no field and saves the duration in minutes', async () => {
    let current = shareTrade({
      ideaAfter: 240,
      tradingAfter: null,
      sessionMinutes: 520,
      tradingLeft: 163 * minute,
    });
    const requests = shareRoutes(current, {
      'GET /api/trades/trade-sber': () => json(current),
      'PUT /api/trades/trade-sber/until': async (request) => {
        const body = (await request.clone().json()) as { tradingAfter: number };
        current = shareTrade({
          ideaAfter: 240,
          tradingAfter: body.tradingAfter,
          sessionMinutes: 520,
          tradingLeft: 223 * minute,
        });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');
    const ends = within(dialog).getByTestId('trade-ends');
    expect(within(dialog).queryByLabelText('Срок сделки')).toBeNull();
    expect(ends).toHaveTextContent('осталось 2 ч 43 мин торгов');
    expect(ends).not.toHaveTextContent('в окне он не меняется');
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
    expect(within(dialog).getByRole('button', { name: 'Срок идеи' })).toBeDisabled();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    expect(within(dialog).getByTestId('end-state')).toHaveTextContent(
      'осталось 2 ч 43 мин торгов → станет 3 ч 43 мин торгов',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sber/until')).toEqual([
      { tradingAfter: 300 },
    ]);
    await waitFor(() =>
      expect(within(dialog).getByTestId('end-state')).toHaveTextContent(
        /^осталось 3 ч 43 мин торгов$/,
      ),
    );
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
    expect(screen.getByRole('dialog', { name: 'Сделка SBER' })).toBeInTheDocument();
  });

  // Scenario «Плюс день»: «+1 д» adds the length of the main session; «+4 ч» four hours; «Срок идеи» puts the idea back.
  it('adds a main session by «+1 д», four hours by «+4 ч» and puts the end of the idea back', async () => {
    const requests = shareRoutes(
      shareTrade({
        ideaAfter: 240,
        tradingAfter: 480,
        sessionMinutes: 520,
        tradingLeft: 90 * minute,
      }),
      { 'PUT /api/trades/trade-sber/until': () => json(shareTrade()) },
    );
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');
    const state = within(dialog).getByTestId('end-state');

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 д' }));
    expect(state).toHaveTextContent('→ станет 10 ч 10 мин торгов');
    await userEvent.click(within(dialog).getByRole('button', { name: '+4 ч' }));
    expect(state).toHaveTextContent('→ станет 14 ч 10 мин торгов');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Срок идеи' }));

    expect(state).toHaveTextContent('до срока меньше минуты торгового времени');
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
    await userEvent.click(within(dialog).getByRole('button', { name: '+4 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    expect(state).toHaveTextContent('→ станет 2 ч 30 мин торгов');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));
    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sber/until')).toEqual([
      { tradingAfter: 540 },
    ]);
  });

  it('has no «+1 д» while the length of the session is not known', async () => {
    shareRoutes(shareTrade({ ideaAfter: 240, sessionMinutes: null }));
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByRole('button', { name: '+1 д' })).toBeDisabled();
    expect(within(dialog).getByRole('button', { name: '+1 ч' })).toBeEnabled();
  });

  // Scenario «Срок идеи уже прошёл»: the refusal of the server stands under the buttons, the window stays.
  it('shows the refusal of the server to the end of a share and stays open', async () => {
    shareRoutes(shareTrade({ ideaAfter: 240, tradingAfter: 480, sessionMinutes: 520 }), {
      'PUT /api/trades/trade-sber/until': () =>
        json(
          {
            status: 409,
            detail:
              'До срока меньше минуты торгового времени: закройте сделку кнопкой „Закрыть по рынку“.',
          },
          409,
        ),
    });
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'До срока меньше минуты торгового времени',
    );
    expect(screen.getByRole('dialog', { name: 'Сделка SBER' })).toBeInTheDocument();
  });

  it('shows the end of a share not open as text without the buttons', async () => {
    shareRoutes(shareTrade({ state: 'closing', ideaAfter: 240 }));
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByTestId('trade-ends')).toHaveTextContent(
      'осталось 1 ч 30 мин торгов',
    );
    for (const name of ['+1 ч', '+4 ч', '+1 д', 'Срок идеи', 'Сохранить срок']) {
      expect(within(dialog).queryByRole('button', { name })).toBeNull();
    }
  });

  it('counts the events of a share in roubles, with the carry charge in place of the funding', async () => {
    // The events are of 1 December: the feed shows the time alone on their day, whatever day the test runs.
    vi.useFakeTimers({ shouldAdvanceTime: true, now: today(18, 0) });
    shareRoutes(shareTrade(), {
      'GET /api/trades/trade-sber/events': () =>
        json({
          events: [
            event('click', today(12, 0, 41), { amount: 9201, leverage: 1, price: 306.7 }),
            event('fill', today(12, 0, 42), { fill: fill('entry', 30, 306.7, 2.05) }),
            event('funding', today(16, 0), { funding: -28 }),
          ],
          fees: 2.05,
          funding: -28,
        }),
    });
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(3));
    expect(eventRows(dialog)[0]).toBe('12:00:41Вход по клику9 201 ₽');
    expect(eventRows(dialog)[2]).toBe('16:00:00Плата за перенос−28.00 ₽');
    const totals = within(dialog).getByTestId('trade-event-totals');
    expect(totals).toHaveTextContent('Комиссии 2.05 ₽');
    expect(totals).toHaveTextContent('Плата за перенос -28.00 ₽');
    expect(totals).not.toHaveTextContent('USDT');
  });

  it('says the session is closed with its opening when the main session is closed', async () => {
    const opens = new Date();
    opens.setDate(opens.getDate() + 1);
    opens.setHours(10, 0, 0, 0);
    shareRoutes(shareTrade(), {
      'GET /api/risk/tinvest/state': () =>
        json(shareRiskState({ sessionOpen: false, opens: opens.getTime() })),
    });
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(
      await within(dialog).findByText(/сессия закрыта, откроется завтра в 10:00/),
    ).toBeInTheDocument();
  });

  // Change edit-share-trade-stop-and-end, task 5.1: scenario «Окно без плана» — the stop of an open share is edited as on
  // Bybit, the stop orders at the broker and «без плана» stay, no plan and no «Добавить».
  it('edits the stop of an open share with the stop orders and no plan to edit', async () => {
    shareRoutes(shareTrade());
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    const protection = within(dialog).getByRole('region', { name: 'Защита' });
    expect(protection).toHaveTextContent('Стоп сделки298.00 · стоп идеи');
    expect(stopField(dialog).value).toBe('298');
    expect(protection).toHaveTextContent('сейчас 298.00 ₽');
    expect(saveStop(dialog)).toBeDisabled();
    expect(protection).toHaveTextContent('Цель318.00');
    expect(protection).toHaveTextContent('стоп-лосс 298.00 · 30 акц. · стоит');
    expect(protection).toHaveTextContent('тейк-профит 318.00 · 30 акц. · стоит');
    expect(protection).toHaveTextContent('без плана');
    expect(within(dialog).queryByTestId('trade-protection')).toBeNull();
    for (const name of ['Вернуть к риску', 'Сохранить план', '+ рубеж', 'Добавить']) {
      expect(within(dialog).queryByRole('button', { name })).toBeNull();
    }
    expect(within(dialog).queryByText(/Трейлинг/)).toBeNull();
    expect(within(dialog).queryByText(/Безубыток/)).toBeNull();
  });

  // Scenario «Стоп ближе у акции», «Стоп акции на шаг цены»: the price typed goes as it is; the server answers the stop on
  // the step of the share, set at the broker.
  it('saves the stop of a share, which the server puts on its step, and says it is being set at the broker', async () => {
    let current = shareTrade();
    const requests = shareRoutes(current, {
      'GET /api/trades/trade-sber': () => json(current),
      'PUT /api/trades/trade-sber/stop': () => {
        current = shareTrade({ stop: 300, stopSource: 'hand', activeStop: 300, stopMoved: true });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');

    fireEvent.change(stopField(dialog), { target: { value: '300,02' } });
    await userEvent.click(saveStop(dialog));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sber/stop')).toEqual([
      { stop: 300.02 },
    ]);
    await waitFor(() =>
      expect(within(dialog).getByTestId('stop-state')).toHaveTextContent('ставится у брокера'),
    );
    const protection = within(dialog).getByRole('region', { name: 'Защита' });
    expect(protection).toHaveTextContent('Стоп сделки300.00 · руками');
    expect(stopField(dialog).value).toBe('300');
    expect(within(dialog).getByRole('button', { name: 'Вернуть к риску' })).toBeEnabled();
  });

  // Scenario «Вернули к риску Т-Инвест».
  it('takes the stop of a share back to the risk', async () => {
    let current = shareTrade({ stop: 297, stopSource: 'hand', activeStop: 297 });
    const requests = shareRoutes(current, {
      'GET /api/trades/trade-sber': () => json(current),
      'DELETE /api/trades/trade-sber/stop': () => {
        current = shareTrade({ stopMoved: true });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Вернуть к риску' }));

    await waitFor(() =>
      expect(within(dialog).getByRole('region', { name: 'Защита' })).toHaveTextContent(
        'Стоп сделки298.00 · стоп идеи',
      ),
    );
    expect(requests.filter((request) => request.method === 'DELETE')).toHaveLength(1);
    expect(within(dialog).queryByRole('button', { name: 'Вернуть к риску' })).toBeNull();
  });

  // Scenario «Стоп акции за ценой»: the refusal of the server under the field; the refusal of the broker on the line.
  it('shows the refusal of the server and of the broker to the stop of a share', async () => {
    shareRoutes(shareTrade({ stopRefusal: 'Т-Инвест: брокер не принял цену (код 30017)' }), {
      'PUT /api/trades/trade-sber/stop': () =>
        json({ status: 409, detail: 'Стоп лонга должен быть ниже цены 299.5.' }, 409),
    });
    renderApp('/trades?trade=trade-sber');
    const dialog = await window_('SBER');
    expect(within(dialog).getByTestId('stop-state')).toHaveTextContent(
      'Т-Инвест: брокер не принял цену (код 30017)',
    );

    fireEvent.change(stopField(dialog), { target: { value: '300' } });
    await userEvent.click(saveStop(dialog));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Стоп лонга должен быть ниже цены 299.5.',
    );
  });

  it('shows the stop of a share not open as text without the field', async () => {
    shareRoutes(shareTrade({ state: 'closing', stopSource: 'hand', stop: 300 }));
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByRole('region', { name: 'Защита' })).toHaveTextContent(
      'Стоп300.00 · руками',
    );
    expect(within(dialog).queryByLabelText('Стоп идеи')).toBeNull();
    expect(within(dialog).queryByRole('button', { name: 'Сохранить стоп' })).toBeNull();
  });

  it('names a stop at the limit by its percent', async () => {
    shareRoutes(
      shareTrade({ stopSource: 'limit', clickPrice: 306.7, stop: 297.5, activeStop: 297.5 }),
    );
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByRole('region', { name: 'Защита' })).toHaveTextContent(
      'по пределу потери 3 %',
    );
  });

  it('shows a trade of a share without a target as such', async () => {
    shareRoutes(
      shareTrade({
        target: null,
        stopOrders: [{ kind: 'stop', price: 298, quantity: 30, status: 'sent', refusal: null }],
      }),
    );
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(within(dialog).getByRole('region', { name: 'Защита' })).toHaveTextContent('Цельнет');
    expect(within(dialog).queryByText(/тейк-профит/)).toBeNull();
  });

  // Scenario «Закрыть из окна вечером».
  it('shows «ждёт открытия основной сессии» with the time on a trade whose close waits, its orders standing', async () => {
    shareRoutes(
      shareTrade({
        state: 'closing',
        waiting: 'ждёт открытия основной сессии, завтра 10:00',
        waitingUntil: Date.now() + 13 * hour,
      }),
    );
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    expect(dialog).toHaveTextContent('Закрывается');
    expect(
      within(dialog).getByText('ждёт открытия основной сессии, завтра 10:00'),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('region', { name: 'Защита' })).toHaveTextContent('стоит');
  });

  it('asks the question of the row and closes a share by the market from the window', async () => {
    const requests = shareRoutes(shareTrade(), {
      'POST /api/trades/trade-sber/close': () => json(shareTrade({ state: 'closing' })),
    });
    renderApp('/trades?trade=trade-sber');

    await userEvent.click(
      within(await window_('SBER')).getByRole('button', { name: 'Закрыть по рынку' }),
    );
    const question = await screen.findByRole('dialog', { name: 'Закрыть SBER по рынку?' });
    expect(question).toHaveTextContent('Лонг на 9 201 ₽ · 3 лота, сейчас +120.00 ₽');
    await userEvent.click(within(question).getByRole('button', { name: 'Закрыть по рынку' }));

    await waitFor(() =>
      expect(requests.some((request) => request.url.endsWith('/api/trades/trade-sber/close'))).toBe(
        true,
      ),
    );
  });

  it('shows a closed trade of a share in roubles with the carry charge and the fee mark', async () => {
    shareRoutes(
      shareTrade({
        state: 'closed',
        closeReason: 'target',
        exitPrice: 318,
        fees: 9.26,
        feeUnconfirmed: true,
        funding: -28,
        result: 120,
        resultShare: 0.013,
        ideaResult: 0.037,
        openedAt: Date.UTC(2026, 10, 28, 8, 30),
        closedAt: Date.UTC(2026, 10, 28, 9, 2),
      }),
    );
    renderApp('/trades?trade=trade-sber');

    const dialog = await window_('SBER');
    const summary = within(dialog).getByTestId('trade-summary');
    expect(summary).toHaveTextContent('Итог+120.00 ₽ · +1.3 %');
    expect(summary).toHaveTextContent('Комиссии9.26 ₽');
    expect(summary).toHaveTextContent('Плата за перенос28.00 ₽');
    expect(within(dialog).getByText('комиссия не подтверждена брокером')).toBeInTheDocument();
  });

  // Scenario «Ссылка на график акции».
  it('leads to the page of the share on the timeframe of the idea with the idea chosen', async () => {
    shareRoutes(shareTrade());
    const app = renderApp('/trades?trade=trade-sber');

    await userEvent.click(
      within(await window_('SBER')).getByRole('link', { name: 'График пары →' }),
    );

    await waitFor(() => expect(app.history.location.pathname).toBe('/market/SBER'));
    expect(app.history.location.search).toContain('timeframe=1h');
    expect(app.history.location.search).toContain('idea=idea-sber');
  });
});

/** A moment of 1 December 2026 in the zone of the browser. */
const today = (hours: number, minutes: number, seconds = 0) =>
  new Date(2026, 11, 1, hours, minutes, seconds).getTime();

function event(kind: string, at: number, extra: Partial<TradeEvent> = {}): TradeEvent {
  return {
    at,
    kind,
    amount: null,
    leverage: null,
    price: null,
    order: null,
    fill: null,
    funding: null,
    reason: null,
    ...extra,
  };
}

function order(
  number: number,
  purpose: string,
  extra: Partial<NonNullable<TradeEvent['order']>> = {},
): NonNullable<TradeEvent['order']> {
  return {
    number,
    purpose,
    reason: null,
    level: null,
    quantity: 0.4,
    price: null,
    status: 'filled',
    attempts: 1,
    refusal: null,
    ...extra,
  };
}

function fill(
  kind: string,
  quantity: number,
  price: number,
  fee: number,
  extra: Partial<NonNullable<TradeEvent['fill']>> = {},
): NonNullable<TradeEvent['fill']> {
  return {
    side: kind === 'entry' ? 'long' : 'short',
    kind,
    reason: null,
    price,
    quantity,
    fee,
    snapshot: false,
    ...extra,
  };
}

/** The entry of scenario «Закрытая сделка с рубежом»: the click, the order of the entry and its fill. */
const entered: readonly TradeEvent[] = [
  event('click', today(12, 0, 41), { amount: 100, leverage: 1, price: 237.4 }),
  event('order-written', today(12, 0, 41), { order: order(1, 'entry', { status: 'sent' }) }),
  event('order-accepted', today(12, 0, 42), { order: order(1, 'entry', { status: 'sent' }) }),
  event('fill', today(12, 0, 42), { fill: fill('entry', 0.4, 237.4, 0.05) }),
];

/** The feed of scenario «Закрытая сделка с рубежом». */
const closedFeed = {
  events: [
    ...entered,
    event('funding', today(16, 0), { funding: -0.01 }),
    event('order-written', today(16, 0, 41), {
      order: order(2, 'milestone', { level: 1, quantity: 0.2, price: 241.1, reason: 'milestone' }),
    }),
    event('order-accepted', today(16, 0, 42), {
      order: order(2, 'milestone', { level: 1, quantity: 0.2, price: 241.1, reason: 'milestone' }),
    }),
    event('fill', today(16, 10), { fill: fill('exit', 0.2, 241.1, 0.03, { reason: 'milestone' }) }),
    event('fill', today(17, 0), { fill: fill('exit', 0.2, 239, 0.02, { reason: 'stop' }) }),
    event('closed', today(17, 0), { reason: 'stop' }),
  ],
  fees: 0.1,
  funding: -0.01,
};

const eventRows = (dialog: HTMLElement) =>
  within(within(dialog).getByTestId('trade-events'))
    .getAllByTestId('trade-event')
    .map((row) => row.textContent);

const closedTrade = (overrides: Partial<Trade> = {}) =>
  trade({
    state: 'closed',
    closeReason: 'stop',
    leverage: 1,
    fees: 0.1,
    funding: -0.01,
    unrealised: null,
    ...overrides,
  });

const eventsOf = (requests: readonly Request[]) =>
  requests.filter((request) => new URL(request.url).pathname === '/api/trades/trade-sol/events');

// Change add-trade-events, tasks 5.1 and 5.2: spec idea-trades «Лента событий сделки», «Итоги ленты событий», «Лента
// открытой сделки».
describe('the events of a trade in its window', () => {
  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: today(18, 0) });
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  // Scenario «Закрытая сделка с рубежом», «Итоги закрытой сделки».
  it('shows the events of a closed trade with a level in order, and the fees and the funding of the summary', async () => {
    routes(closedTrade(), { 'GET /api/trades/trade-sol/events': () => json(closedFeed) });
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(10));
    expect(eventRows(dialog)).toEqual([
      '12:00:41Вход по клику100 · 1×',
      '12:00:41Заявка #1 вход — записана0.4 · рынок',
      '12:00:42Заявка #1 вход — принята биржей',
      '12:00:42Исполнение · вход0.4 @ 237.400.05',
      '16:00:00Фандинг-0.01 USDT',
      '16:00:41Заявка #2 рубеж 1 — записана0.2 @ 241.10',
      '16:00:42Заявка #2 рубеж 1 — принята биржей',
      '16:10:00Исполнение · по рубежу0.2 @ 241.100.03',
      '17:00:00Исполнение · по стопу0.2 @ 239.000.02',
      '17:00:00Сделка закрыта · по стопу',
    ]);
    const totals = within(dialog).getByTestId('trade-event-totals');
    expect(totals).toHaveTextContent('Комиссии 0.10 USDT');
    expect(totals).toHaveTextContent('Фандинг -0.01 USDT');
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Комиссии0.10 USDTФандинг-0.01 USDT',
    );
    expect(within(dialog).getByTestId('trade-body')).toContainElement(
      within(dialog).getByTestId('trade-events'),
    );
  });

  // Scenario «Заявка отклонена».
  it('shows a refused order with its reason', async () => {
    routes(closedTrade(), {
      'GET /api/trades/trade-sol/events': () =>
        json({
          events: [
            ...entered,
            event('order-written', today(14, 5, 12), {
              order: order(4, 'milestone', {
                level: 3,
                quantity: 0.2,
                price: 241.1,
                status: 'rejected',
              }),
            }),
            event('order-rejected', today(14, 5, 12), {
              order: order(4, 'milestone', {
                level: 3,
                quantity: 0.2,
                price: 241.1,
                status: 'rejected',
                refusal: 'доля больше остатка',
              }),
            }),
          ],
          fees: 0.05,
          funding: 0,
        }),
    });
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(6));
    expect(eventRows(dialog).at(-1)).toBe(
      '14:05:12Заявка #4 рубеж 3 — отклоненадоля больше остатка',
    );
    expect(within(dialog).getByText('Заявка #4 рубеж 3 — отклонена')).toHaveClass('text-err');
  });

  // Scenario «Вход не состоялся».
  it('shows an entry the emergency stop cancelled without totals of fees', async () => {
    routes(
      closedTrade({
        state: 'cancelled',
        closeReason: null,
        reason: 'стоп-кран',
        fees: 0,
        funding: 0,
      }),
      {
        'GET /api/trades/trade-sol/events': () =>
          json({
            events: [
              event('click', today(9, 14, 2), { amount: 100, leverage: 3, price: 1.26 }),
              event('order-written', today(9, 14, 2), {
                order: order(1, 'entry', { quantity: 1.26, status: 'cancelled' }),
              }),
              event('order-cancelled', today(9, 14, 5), {
                order: order(1, 'entry', { quantity: 1.26, status: 'cancelled' }),
              }),
              event('cancelled', today(9, 14, 5), { reason: 'стоп-кран' }),
            ],
            fees: 0,
            funding: 0,
          }),
      },
    );
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(4));
    expect(eventRows(dialog)).toEqual([
      '09:14:02Вход по клику100 · 3×',
      '09:14:02Заявка #1 вход — записана1.26 · рынок',
      '09:14:05Заявка #1 вход — отменена',
      '09:14:05Сделка отменена · стоп-кран',
    ]);
    expect(within(dialog).queryByTestId('trade-event-totals')).toBeNull();
    expect(within(dialog).getByTestId('trade-events')).toHaveTextContent(
      'Исполнений нет — итогов комиссий и фандинга нет.',
    );
  });

  // Scenario «Вход по снимку позиции».
  it('marks an entry from the snapshot of the position', async () => {
    routes(trade({ fees: 0.16 }), {
      'GET /api/trades/trade-sol/events': () =>
        json({
          events: [
            event('fill', today(12, 0, 42), {
              fill: fill('entry', 1.26, 237.42, 0.16, { snapshot: true }),
            }),
          ],
          fees: 0.16,
          funding: 0,
        }),
    });
    renderApp('/trades?trade=trade-sol');

    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(1));
    expect(eventRows(dialog)[0]).toBe(
      '12:00:42Исполнение · входпо снимку позиции1.26 @ 237.420.16',
    );
    expect(within(dialog).getByTestId('trade-event-totals')).toHaveTextContent(
      'Комиссии 0.16 USDT',
    );
  });

  // Scenario «Событие другого дня», «Заявка до изменения».
  it('shows the day at the events of another day and the time alone today', async () => {
    vi.setSystemTime(today(10, 0));
    routes(closedTrade({ closeReason: 'target' }), {
      'GET /api/trades/trade-sol/events': () =>
        json({
          events: [
            event('order-state', new Date(2026, 10, 30, 22, 10, 3).getTime(), {
              order: order(1, 'entry', { quantity: 1.26 }),
            }),
            event('fill', new Date(2026, 10, 30, 22, 10, 4).getTime(), {
              fill: fill('entry', 1.26, 237.42, 0.16),
            }),
            event('fill', today(3, 5, 20), {
              fill: fill('exit', 1.26, 245.54, 0.17, { reason: 'target' }),
            }),
            event('closed', today(3, 5, 21), { reason: 'target' }),
          ],
          fees: 0.33,
          funding: 0,
        }),
    });
    renderApp('/trades?tab=closed&trade=trade-sol');

    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(4));
    expect(eventRows(dialog)).toEqual([
      '30.11 22:10:03Заявка #1 вход — исполненаодна строка: моментов приёма и окончания нет1.26 · рынок',
      '30.11 22:10:04Исполнение · вход1.26 @ 237.420.16',
      '03:05:20Исполнение · по цели1.26 @ 245.540.17',
      '03:05:21Сделка закрыта · по цели',
    ]);
  });

  // A feed that does not read leaves the summary and the buttons of the window.
  it('tells in the section that the feed did not read and keeps the window working', async () => {
    routes(trade(), {
      'GET /api/trades/trade-sol/events': () =>
        json({ status: 500, detail: 'сервер не ответил' }, 500),
    });
    renderApp('/trades?trade=trade-sol');

    const dialog = await window_();
    // The app asks once more after a second before it gives up.
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(await within(dialog).findByTestId('trade-events-error')).toHaveTextContent(
      'Не удалось прочитать события',
    );
    expect(within(dialog).getByTestId('trade-summary')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Закрыть по рынку' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Готово' })).toBeInTheDocument();
  });

  // Scenario «Открытая сделка»: a fill of a level shows within 5 seconds with the fees grown by its fee.
  it('reads the feed of an open trade again within 5 seconds', async () => {
    let feed = { events: [...entered], fees: 0.05, funding: 0 };
    const requests = routes(trade(), { 'GET /api/trades/trade-sol/events': () => json(feed) });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(4));

    feed = {
      events: [
        ...entered,
        event('fill', today(17, 59), {
          fill: fill('exit', 0.2, 241.1, 0.03, { reason: 'milestone' }),
        }),
      ],
      fees: 0.08,
      funding: 0,
    };
    await act(() => vi.advanceTimersByTimeAsync(5100));

    await waitFor(() => expect(eventRows(dialog)).toHaveLength(5));
    expect(eventRows(dialog).at(-1)).toBe('17:59:00Исполнение · по рубежу0.2 @ 241.100.03');
    expect(within(dialog).getByTestId('trade-event-totals')).toHaveTextContent(
      'Комиссии 0.08 USDT',
    );
    expect(eventsOf(requests).length).toBeGreaterThanOrEqual(2);
  });

  it('does not read the feed of a closed trade again', async () => {
    const requests = routes(closedTrade(), {
      'GET /api/trades/trade-sol/events': () => json(closedFeed),
    });
    renderApp('/trades?tab=closed&trade=trade-sol');
    const dialog = await window_();
    await waitFor(() => expect(eventRows(dialog)).toHaveLength(10));

    await act(() => vi.advanceTimersByTimeAsync(11_000));

    expect(eventsOf(requests)).toHaveLength(1);
  });

  it('reads the feed again after «Сохранить срок»', async () => {
    const until = Date.now() + 150 * minute;
    let current = trade({ until, ideaUntil: until });
    const requests = routes(current, {
      'GET /api/trades': () => tradePage([current])(new Request('http://x')),
      'GET /api/trades/trade-sol': () => json(current),
      'PUT /api/trades/trade-sol/until': async (request) => {
        const body = (await request.clone().json()) as { until: number };
        current = trade({ until: body.until, ideaUntil: until });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    await waitFor(() => expect(eventsOf(requests)).toHaveLength(1));

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    await waitFor(() => expect(eventsOf(requests)).toHaveLength(2));
  });
});

// Change add-manual-trades, task 6.4: spec manual-trades «Ручная сделка в окне сделки», «Срок в окне ручной сделки».
describe('the window of a trade by hand', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  const typedStop = (overrides: Partial<Trade> = {}) =>
    manualTrade({ stop: 233, stopSource: 'idea', ideaStop: 233, activeStop: 233, ...overrides });

  // Scenario «Окно открытой ручной сделки».
  it('shows «вручную · без идеи», the typed stop as «ваш стоп», the end of the trade and no end of an idea', async () => {
    const until = atMinutes(180);
    routes(typedStop({ until, target: 248 }));
    renderApp('/trades?trade=trade-manual');

    const dialog = await window_();

    expect(within(dialog).getByText('вручную · без идеи · Основной')).toBeInTheDocument();
    const ends = within(dialog).getByTestId('trade-ends');
    expect(ends).not.toHaveTextContent('Срок идеи');
    expect(endField(dialog).value).toBe(local(until));
    expect(within(dialog).getByText(/ваш стоп/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Стоп')).toHaveValue('233');
    expect(within(dialog).queryByLabelText('Стоп идеи')).toBeNull();
    expect(within(dialog).queryByRole('button', { name: 'Срок идеи' })).toBeNull();
    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent('Комиссии');
    // Review of add-manual-trades: the protection of a trade by hand speaks of no idea.
    expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent(
      'только эта сделка: «Риск» не меняется',
    );
  });

  // Scenario «Ссылка на график».
  it('opens the pair on 1h with no idea chosen', async () => {
    routes(manualTrade());
    const app = renderApp('/trades?trade=trade-manual');

    await userEvent.click(within(await window_()).getByRole('link', { name: 'График пары →' }));

    await waitFor(() => expect(app.history.location.pathname).toBe('/market/SOLUSDT'));
    expect(app.history.location.search).toContain('timeframe=1h');
    expect(app.history.location.search).not.toContain('idea=');
  });

  // Scenario «Задать срок».
  it('gives an end to a trade by hand without one', async () => {
    const requests = routes(manualTrade(), {
      'PUT /api/trades/trade-manual/until': () => json(manualTrade({ until: atMinutes(61) })),
    });
    renderApp('/trades?trade=trade-manual');
    const dialog = await window_();
    expect(endField(dialog).value).toBe('');
    expect(within(dialog).getByTestId('end-state')).toHaveTextContent(/^без срока/);
    expect(within(dialog).queryByRole('button', { name: 'Без срока' })).toBeNull();

    await userEvent.click(within(dialog).getByRole('button', { name: '+1 ч' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить срок' }));

    const [body] = (await bodiesOf(requests, 'PUT', '/api/trades/trade-manual/until')) as {
      until: number;
    }[];
    expect(body!.until).toBeGreaterThanOrEqual(atMinutes(59));
    expect(body!.until).toBeLessThanOrEqual(atMinutes(61));
  });

  // Scenario «Убрать срок».
  it('takes the end away by «Без срока»', async () => {
    const requests = routes(manualTrade({ until: atMinutes(240) }), {
      'PUT /api/trades/trade-manual/until': () => json(manualTrade()),
    });
    renderApp('/trades?trade=trade-manual');
    const dialog = await window_();

    await userEvent.click(within(dialog).getByRole('button', { name: 'Без срока' }));

    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-manual/until')).toEqual([
      { clear: true },
    ]);
  });

  // Scenario «Срок ближе минуты».
  it('says an end nearer than a minute is near and does not save it', async () => {
    routes(manualTrade({ until: atMinutes(240) }));
    renderApp('/trades?trade=trade-manual');
    const dialog = await window_();

    fireEvent.change(endField(dialog), { target: { value: local(atMinutes(0)) } });

    expect(within(dialog).getByTestId('end-state')).toHaveTextContent('срок ближе минуты');
    expect(within(dialog).getByRole('button', { name: 'Сохранить срок' })).toBeDisabled();
  });

  // Scenario «Сделка по идее».
  it('has no «Без срока» for a trade by an idea', async () => {
    routes(trade());
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    expect(within(dialog).getByRole('button', { name: 'Срок идеи' })).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Без срока' })).toBeNull();
  });

  // Spec manual-trades «Стоп по пределу» in the window: the stop of a trade by hand without a typed one.
  it('tells the stop by the limit of a trade by hand without a typed stop', async () => {
    routes(manualTrade());
    renderApp('/trades?trade=trade-manual');
    const dialog = await window_();

    expect(within(dialog).getAllByText(/по пределу 3 %/).length).toBeGreaterThan(0);
    expect(within(dialog).getByLabelText('Стоп')).toHaveValue('');
  });
});

// Change add-to-trade, task 6.2 (design.md, decision 10): spec idea-trades «Добавка в окне сделки».
describe('the add in the window of a trade', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  const addField = (dialog: HTMLElement) =>
    within(dialog).getByLabelText<HTMLInputElement>('Сумма добавки');
  const addButton = (dialog: HTMLElement) =>
    within(dialog).getByRole('button', { name: 'Добавить по рынку' });

  // Scenario «Добавить по рынку»; the amount in the summary is the one with the adds.
  it('counts the add as typed, adds by the market, empties the field and lists the add waiting', async () => {
    let current = trade();
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'POST /api/trades/trade-sol/add/preview': () =>
        json(addPreview({ amount: 105, amountAfter: 205 })),
      'POST /api/trades/trade-sol/add': () => {
        current = trade({ totalAmount: 205, adds: [tradeAdd()] });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    const block = within(dialog).getByRole('region', { name: 'Добавить' });
    expect(addButton(dialog)).toBeDisabled();
    expect(within(dialog).getByRole('region', { name: 'Добавки' })).toHaveTextContent(
      'добавок нет',
    );

    await userEvent.type(addField(dialog), '105');

    await waitFor(() => expect(addButton(dialog)).toBeEnabled());
    const count = within(block).getByLabelText('Расчёт добавки');
    expect(count).toHaveTextContent('Цена сейчас241.00');
    expect(count).toHaveTextContent('Сумма сделки100 → 205 USDT');
    expect(count).toHaveTextContent('Средняя входа237.42 → 239.21');
    expect(within(block).getByRole('list', { name: 'Проверки добавки' })).toHaveTextContent(
      'Сделка открыта, ждущей добавки нет',
    );
    expect(await bodiesOf(requests, 'POST', '/api/trades/trade-sol/add/preview')).toContainEqual({
      amount: 105,
    });

    await userEvent.click(addButton(dialog));

    expect(await bodiesOf(requests, 'POST', '/api/trades/trade-sol/add')).toEqual([
      { amount: 105 },
    ]);
    await waitFor(() =>
      expect(within(dialog).getByRole('region', { name: 'Добавки' })).toHaveTextContent(
        '105 USDTждёт исполнения',
      ),
    );
    expect(addField(dialog).value).toBe('');

    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · плечо205 · 3×вход 100 + добавка 105',
    );
  });

  // Scenario «Проверка не пройдена».
  it('shows a check not passed with its reason and keeps «Добавить по рынку» disabled', async () => {
    routes(trade(), {
      'POST /api/trades/trade-sol/add/preview': () =>
        json(
          addPreview({
            amount: 250,
            amountAfter: 350,
            passed: false,
            checks: [
              { code: 'open', passed: true, text: 'Сделка открыта, ждущей добавки нет' },
              {
                code: 'amount',
                passed: false,
                text: 'Сделка стала бы 350 USDT при пределе 300; добавить можно до 200 USDT',
              },
            ],
          }),
        ),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.type(addField(dialog), '250');

    const failed = await within(dialog).findByText(
      'Сделка стала бы 350 USDT при пределе 300; добавить можно до 200 USDT',
    );
    expect(failed.closest('li')).toHaveAttribute('data-passed', 'false');
    expect(addButton(dialog)).toBeDisabled();
  });

  // Scenario «Стоп подтянется».
  it('shows the stop now and after the add with the reason: the limit from the new mean', async () => {
    routes(trade(), {
      'POST /api/trades/trade-sol/add/preview': () => json(addPreview()),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.type(addField(dialog), '100');

    const count = await within(dialog).findByLabelText('Расчёт добавки');
    expect(count).toHaveTextContent('Стоп231.38 стоп идеи → 232.04 по пределу 3 %Потеря на стопе');
    expect(count).toHaveTextContent('Потеря на стопе−5.94 USDT · −3.0 %');
  });

  // Scenario «Ваш стоп ближе предела»: the stop stays and the count says why.
  it('says why the stop stays when it is nearer than the limit from the new mean', async () => {
    routes(trade({ manual: true }), {
      'POST /api/trades/trade-sol/add/preview': () =>
        json(addPreview({ stopAfter: 231.38, stopSourceAfter: 'idea' })),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();

    await userEvent.type(addField(dialog), '100');

    const count = await within(dialog).findByLabelText('Расчёт добавки');
    expect(count).toHaveTextContent(
      'Стоп231.38 ваш стоп → 231.38 ваш стопПредел от новой средней 239.21; ваш стоп ближе, добавка его не двигает.',
    );
  });

  // Scenario «Закрытая сделка».
  it('has no block «Добавить» in a closed trade and keeps its list of adds', async () => {
    routes(
      trade({
        state: 'closed',
        closeReason: 'target',
        exitPrice: 245.54,
        closedAt: Date.UTC(2026, 10, 29, 15),
        result: 6.2,
        resultShare: 0.03,
        unrealised: null,
        totalAmount: 150,
        adds: [
          tradeAdd({ amount: 100, state: 'filled', price: 241 }),
          tradeAdd({
            at: Date.UTC(2026, 10, 29, 9, 10),
            amount: 50,
            quantity: 0.2,
            state: 'cancelled',
            reason: 'цена 230 прошла стоп сделки 231.38',
          }),
        ],
      }),
    );
    renderApp('/trades?tab=closed&trade=trade-sol');
    const dialog = await window_();

    expect(within(dialog).queryByRole('region', { name: 'Добавить' })).toBeNull();
    expect(within(dialog).queryByLabelText('Сумма добавки')).toBeNull();
    const adds = within(dialog).getByRole('region', { name: 'Добавки' });
    expect(adds).toHaveTextContent('100 USDT0.4 SOL по 241.00исполнена');
    expect(adds).toHaveTextContent('50 USDTотменена: цена 230 прошла стоп сделки 231.38');
  });

  it('shows «вход X + добавка Y» under the amount of a closed trade with adds', async () => {
    routes(
      trade({
        state: 'closed',
        closeReason: 'target',
        exitPrice: 245.54,
        closedAt: Date.UTC(2026, 10, 29, 15),
        result: 6.2,
        resultShare: 0.03,
        unrealised: null,
        totalAmount: 205,
        adds: [tradeAdd({ amount: 105, state: 'filled', price: 241 })],
      }),
    );
    renderApp('/trades?tab=closed&trade=trade-sol');
    const dialog = await window_();

    expect(within(dialog).getByTestId('trade-summary')).toHaveTextContent(
      'Сумма · плечо205 · 3×вход 100 + добавка 105',
    );
  });

  it('dims the count while the sum typed is not the one counted', async () => {
    routes(trade(), {
      'POST /api/trades/trade-sol/add/preview': () => json(addPreview()),
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    await userEvent.type(addField(dialog), '100');
    const count = await within(dialog).findByLabelText('Расчёт добавки');
    await waitFor(() => expect(count.parentElement).not.toHaveClass('opacity-50'));

    await userEvent.type(addField(dialog), '5');

    expect(within(dialog).getByLabelText('Расчёт добавки').parentElement).toHaveClass('opacity-50');
    expect(addButton(dialog)).toBeDisabled();
  });

  // The window read again — after «Сохранить стоп» here — keeps the sum typed.
  it('keeps the sum typed while the window is read again', async () => {
    let current = trade();
    const requests = routes(current, {
      'GET /api/trades/trade-sol': () => json(current),
      'POST /api/trades/trade-sol/add/preview': () => json(addPreview()),
      'PUT /api/trades/trade-sol/stop': () => {
        current = trade({ stop: 233, stopSource: 'hand', activeStop: 233, stopMoved: true });
        return json(current);
      },
    });
    renderApp('/trades?trade=trade-sol');
    const dialog = await window_();
    await userEvent.type(addField(dialog), '100');
    const reads = () =>
      requests.filter(
        (request) => request.method === 'GET' && request.url.endsWith('/api/trades/trade-sol'),
      ).length;
    const before = reads();

    fireEvent.change(within(dialog).getByLabelText('Стоп идеи'), { target: { value: '233.00' } });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Сохранить стоп' }));

    await waitFor(() => expect(reads()).toBeGreaterThan(before));
    await waitFor(() =>
      expect(within(dialog).getByTestId('trade-protection')).toHaveTextContent('руками'),
    );
    expect(addField(dialog).value).toBe('100');
  });
});
