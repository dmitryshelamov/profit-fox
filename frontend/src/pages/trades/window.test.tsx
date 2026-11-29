import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Trade } from '@/api/trades';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import { riskSettings, riskState, trade, tradePage } from '@/test/trades';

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
    'GET /api/risk/state': () => json(riskState()),
    'GET /api/risk/settings': () => json(riskSettings()),
    'GET /api/trades': tradePage(
      one === null || one.state === 'closed' || one.state === 'cancelled' ? [] : [one],
      {
        closed: 1,
      },
    ),
    ...(one === null ? {} : { [`GET /api/trades/${one.id}`]: () => json(one) }),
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
      `Срок идеи${new Date(until).getDate()}`,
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
          { level: 1, price: 239.77, quantity: 0.2, status: 'filled', refusal: null },
          { level: 2, price: 242.15, quantity: 0.2, status: 'sent', refusal: null },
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
