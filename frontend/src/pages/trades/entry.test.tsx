import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Account } from '@/api/accounts';
import type { EntryPreview } from '@/api/trades';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { idea, ideaPage, scannerState, shareIdea } from '@/test/ideas';
import { pair } from '@/test/market';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import {
  preview,
  riskSettings,
  riskState,
  shareRiskState,
  shareSettings,
  trade,
  tradePage,
} from '@/test/trades';

const main: Account = {
  id: 'a1',
  name: 'Основной',
  exchange: 'bybit',
  uid: 1,
  apiKey: 'k',
  brokerAccount: null,
  brokerAccountName: null,
  marginMode: 'ISOLATED_MARGIN',
  tariff: null,
  createdAt: '2026-11-27T11:20:00Z',
};

const enabled = {
  name: 'breakout-long',
  description: null,
  version: 7,
  error: null,
  signals: [],
  exits: [],
  kind: 'idea',
  ideas: { enabled: true, timeframes: ['1h'] },
};

function routes(extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/strategies': () => json([enabled]),
    'GET /api/ideas/state': () => json(scannerState()),
    'GET /api/ideas': ideaPage([idea()]),
    'GET /api/ideas/summary': () =>
      json({ items: [], total: 0, page: 1, pageSize: 50, filterGone: false }),
    'GET /api/accounts': () => json([main]),
    'GET /api/risk/bybit/state': () => json(riskState()),
    'GET /api/risk/bybit/settings': () => json(riskSettings()),
    'POST /api/trades/preview': () => json(preview()),
    ...extra,
  });
}

const row = () => screen.findByRole('row', { name: 'SOLUSDT breakout-long 1h' });
const enter = async () => within(await row()).findByRole('button', { name: /^Войти/ });

async function openDialog() {
  const button = await enter();
  await waitFor(() => expect(button).toBeEnabled());
  await userEvent.click(button);
  return within(await screen.findByRole('dialog', { name: 'Вход в сделку' }));
}

// Change take-idea-trades, task 9.5: spec idea-trades «Кнопка „Войти“ у идеи».
describe('the column «Сделка» of the ideas', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Можно войти».
  it('has «Войти» that opens the entry dialog and not the page of the pair', async () => {
    routes();
    const app = renderApp('/ideas');

    await openDialog();

    expect(app.history.location.pathname).toBe('/ideas');
    await row();
    expect(screen.getByRole('columnheader', { name: /Сделка/ })).toBeInTheDocument();
  });

  // Scenario «Уже в сделке».
  it('shows «в сделке» in place of the button when the idea has a trade', async () => {
    routes({ 'GET /api/ideas': ideaPage([idea({ trade: { id: 'trade-sol', state: 'open' } })]) });
    renderApp('/ideas');

    const cell = await row();
    expect(await within(cell).findByText('в сделке')).toBeInTheDocument();
    expect(within(cell).queryByRole('button')).toBeNull();
  });

  it('names the state of a trade that is not holding the pair', async () => {
    routes({ 'GET /api/ideas': ideaPage([idea({ trade: { id: 't', state: 'error' } })]) });
    renderApp('/ideas');

    expect(await within(await row()).findByText('ошибка')).toBeInTheDocument();
  });

  // Scenario «Аккаунтов нет».
  it('disables «Войти» with the reason when there is no account', async () => {
    routes({ 'GET /api/risk/bybit/state': () => json(riskState({ accounts: 0 })) });
    renderApp('/ideas');

    const button = await enter();
    await waitFor(() => expect(button).toHaveAttribute('title', 'добавьте аккаунт в «Аккаунтах»'));
    expect(button).toBeDisabled();
  });

  // Change add-tinvest-accounts, task 6.3: spec exchange-accounts «Только аккаунт Т-Инвест».
  it('disables «Войти» with a hint to add an account of Bybit when there is only an account of T-Invest', async () => {
    routes({
      'GET /api/risk/bybit/state': () => json(riskState({ accounts: 1, bybitAccounts: 0 })),
    });
    renderApp('/ideas');

    const button = await enter();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'добавьте аккаунт Bybit в «Аккаунтах»'),
    );
    expect(button).toBeDisabled();
  });

  // Scenario «Стоп-кран».
  it('disables «Войти» with the halt as the reason', async () => {
    routes({
      'GET /api/risk/bybit/state': () =>
        json(
          riskState({
            halt: { haltedAt: Date.now(), loss: 52.1, limit: 50, notClosed: [], liftedAt: null },
          }),
        ),
    });
    renderApp('/ideas');

    const button = await enter();
    await waitFor(() => expect(button).toHaveAttribute('title', 'вход запрещён стоп-краном'));
    expect(button).toBeDisabled();
  });

  // Scenario «Свежий стенд».
  it('disables «Войти» when the limits are not set', async () => {
    routes({ 'GET /api/risk/bybit/state': () => json(riskState({ limitsSet: false })) });
    renderApp('/ideas');

    const button = await enter();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'задайте пределы в разделе «Риск»'),
    );
    expect(button).toBeDisabled();
  });

  it('disables «Войти» when no trading Worker works', async () => {
    routes({
      'GET /api/risk/bybit/state': () => json(riskState({ traderAlive: false, trader: null })),
    });
    renderApp('/ideas');

    const button = await enter();
    await waitFor(() => expect(button).toBeDisabled());
    expect(button.getAttribute('title')).toMatch(/нет торгового Worker/);
  });

  it('has no button on a closed idea of a pair', async () => {
    routes({
      'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT')),
      'GET /api/market/pairs/SOLUSDT/ideas': () =>
        json({
          items: [idea({ state: 'closed', exitReason: 'stop', result: -0.02 })],
          total: 1,
          page: 1,
          pageSize: 50,
          filterGone: false,
        }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    await screen.findByRole('row', { name: /breakout-long 1h закрыта/ });
    expect(screen.queryByRole('button', { name: /^Войти/ })).toBeNull();
  });

  it('is in the table of the ideas of a pair too', async () => {
    routes({
      'GET /api/market/pairs/SOLUSDT': () => json(pair('SOLUSDT')),
      'GET /api/market/pairs/SOLUSDT/ideas': () =>
        json({ items: [idea()], total: 1, page: 1, pageSize: 50, filterGone: false }),
    });
    renderApp('/market/SOLUSDT?timeframe=1h');

    const button = await screen.findByRole('button', { name: 'Войти SOLUSDT' });
    await waitFor(() => expect(button).toBeEnabled());
    await userEvent.click(button);
    expect(await screen.findByRole('dialog', { name: 'Вход в сделку' })).toBeInTheDocument();
  });
});

// Task 9.6: spec idea-trades «Диалог входа», «Расчёт перед входом».
describe('the entry dialog', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('shows the idea, its levels against the price now, the count and the checks', async () => {
    routes();
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByText('0.4 SOL ≈ 94.96 USDT')).toBeInTheDocument();
    expect(dialog.getByText('SOLUSDT')).toBeInTheDocument();
    expect(dialog.getByText(/breakout-long v7 · 1h/)).toBeInTheDocument();
    const levels = within(dialog.getByRole('table', { name: 'Уровни входа' }));
    expect(levels.getByText('237.40')).toBeInTheDocument();
    expect(levels.getByText('+0.55 % к идее')).toBeInTheDocument();
    expect(levels.getByText('-2.54 %')).toBeInTheDocument();
    expect(levels.getByText('+3.43 %')).toBeInTheDocument();
    expect(dialog.getByText('31.65 USDT')).toBeInTheDocument();
    expect(dialog.getByText(/−2.51 USDT/)).toBeInTheDocument();
    expect(dialog.getByText(/\+3.16 USDT/)).toBeInTheDocument();
    expect(dialog.getByText('стоп идеи 231.38 (предел 3 % — 230.28)')).toBeInTheDocument();
    expect(dialog.getByText('28.11 18:00 по рынку')).toBeInTheDocument();
    expect(dialog.getByText('свободно 1 250.40 USDT')).toBeInTheDocument();
    expect(dialog.getByLabelText('Плечо')).toHaveValue('3×');
    expect(dialog.getByLabelText('Плечо')).toHaveAttribute('readonly');
    expect(dialog.getByLabelText('Аккаунт')).toHaveValue('a1');
    expect(dialog.getByLabelText('Сумма сделки')).toHaveValue('100');
  });

  it('shows every check, the margin mode among them in the left column', async () => {
    routes();
    renderApp('/ideas');
    const dialog = await openDialog();

    const left = within(await dialog.findByRole('list', { name: 'Проверки слева' }));
    expect(left.getAllByRole('listitem').map((item) => item.getAttribute('data-code'))).toEqual([
      'amount',
      'total',
      'position',
      'margin',
    ]);
    expect(left.getByText(/Аккаунт в режиме изолированной маржи/)).toBeInTheDocument();
    const right = within(dialog.getByRole('list', { name: 'Проверки справа' }));
    expect(right.getAllByRole('listitem')).toHaveLength(3);
  });

  it('puts a failed check of any code in the list, red with its reason', async () => {
    const failed = preview({
      passed: false,
      checks: [
        ...preview().checks.slice(0, 3),
        { code: 'margin', passed: false, text: 'Аккаунт в кросс-марже: нужна изолированная' },
        { code: 'halt', passed: false, text: 'Вход запрещён стоп-краном' },
      ],
    });
    routes({ 'POST /api/trades/preview': () => json(failed) });
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByText(/Аккаунт в кросс-марже/)).toBeInTheDocument();
    expect(dialog.getByText(/Вход запрещён стоп-краном/).closest('li')).toHaveAttribute(
      'data-passed',
      'false',
    );
  });

  // Scenario «Кнопка лонга».
  it('names «Купить на 100 USDT» on the button of a long idea once every check passed', async () => {
    routes();
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByRole('button', { name: 'Купить на 100 USDT' })).toBeEnabled();
  });

  // Scenario «Кнопка шорта».
  it('names «Продать на 100 USDT» on the button of a short idea', async () => {
    routes({
      'GET /api/ideas': ideaPage([idea({ side: 'short' })]),
      'POST /api/trades/preview': () => json(preview({ side: 'short' })),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByRole('button', { name: 'Продать на 100 USDT' })).toBeEnabled();
  });

  // Scenario «Проверка не прошла».
  it('shows the check that did not pass red and keeps the button disabled', async () => {
    routes({
      'POST /api/trades/preview': () =>
        json(
          preview({
            passed: false,
            checks: [
              { code: 'amount', passed: false, text: 'Сумма 300 больше предела 200 USDT' },
              ...preview().checks.slice(1),
            ],
          }),
        ),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    const check = (await dialog.findByText(/Сумма 300 больше предела 200 USDT/)).closest('li');
    expect(check).toHaveClass('text-err');
    expect(dialog.getByRole('button', { name: 'Купить на 100 USDT' })).toBeDisabled();
  });

  // Scenario «Идея без стопа».
  it('says the idea has no stop and shows the stop at the limit', async () => {
    routes({
      'GET /api/ideas': ideaPage([idea({ stop: null, stopFraction: null, side: 'short' })]),
      'POST /api/trades/preview': () =>
        json(
          preview({
            side: 'short',
            price: 1.4126,
            ideaStop: null,
            ideaTarget: null,
            target: null,
            stop: 1.455,
            stopSource: 'limit',
            limitStop: 1.455,
            profitAtTarget: null,
          }),
        ),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(
      await dialog.findByText('у идеи стопа нет · по пределу 3 % — 1.4550'),
    ).toBeInTheDocument();
  });

  it('reads the count again with the amount typed and the account chosen', async () => {
    const requests = routes({
      'GET /api/accounts': () => json([main, { ...main, id: 'a2', name: 'Суб-счёт идей' }]),
    });
    renderApp('/ideas');
    const dialog = await openDialog();
    await dialog.findByRole('button', { name: 'Купить на 100 USDT' });

    const amount = dialog.getByLabelText('Сумма сделки');
    await userEvent.clear(amount);
    await userEvent.type(amount, '150');
    await userEvent.selectOptions(dialog.getByLabelText('Аккаунт'), 'a2');

    await waitFor(async () =>
      expect(await bodiesOf(requests, 'POST', '/api/trades/preview')).toContainEqual({
        ideaId: 'idea-sol',
        accountId: 'a2',
        amount: 150,
      }),
    );
    expect(dialog.getByRole('button', { name: 'Купить на 150 USDT' })).toBeInTheDocument();
  });

  // Scenario «Вход отклонён сервером».
  it('stays open and shows the reasons when the server refuses the entry', async () => {
    routes({
      'POST /api/trades': () =>
        json(
          {
            status: 422,
            checks: [
              {
                code: 'levels',
                passed: false,
                text: 'Вход отклонён: цена 231.10 уже ниже стопа идеи 231.38',
              },
            ],
          },
          422,
        ),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    await userEvent.click(await dialog.findByRole('button', { name: 'Купить на 100 USDT' }));

    expect(await dialog.findByRole('alert')).toHaveTextContent(
      'Вход отклонён: цена 231.10 уже ниже стопа идеи 231.38',
    );
    expect(screen.getByRole('dialog', { name: 'Вход в сделку' })).toBeInTheDocument();
  });

  it('enters, closes and asks the ideas and the trades again when the server takes the entry', async () => {
    const requests = routes({
      'POST /api/trades': () => json(trade({ state: 'pending' }), 201),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    await userEvent.click(await dialog.findByRole('button', { name: 'Купить на 100 USDT' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    // Review R4: the amount the dialog shows goes, not «the default of the settings now».
    expect(await bodiesOf(requests, 'POST', '/api/trades')).toEqual([
      { ideaId: 'idea-sol', accountId: 'a1', amount: 100 },
    ]);
  });

  // Review R5: a target nearer than the fees is a loss, and its share has the minus too.
  it('writes the sign of the profit at the target from the number', async () => {
    routes({ 'POST /api/trades/preview': () => json(preview({ profitAtTarget: -0.05 })) });
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByText(/[−-]0\.05 USDT · [−-]\s*0\.1 %/)).toBeInTheDocument();
  });

  it('says so when Bybit gave no count', async () => {
    routes({
      'POST /api/trades/preview': () => json({ status: 503, detail: 'Bybit не отвечает' }, 503),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    expect(await dialog.findByText('Расчёт не получен: Bybit не отвечает')).toBeInTheDocument();
  });
});

// Change add-profit-protection, task 8.2: spec trade-profit-protection «План в расчёте входа».
describe('the block «Фиксация прибыли» of the entry dialog', () => {
  afterEach(() => vi.unstubAllGlobals());

  const block = async (dialog: ReturnType<typeof within>) =>
    within(await dialog.findByRole('region', { name: 'Фиксация прибыли' }));

  // Scenario «План в диалоге».
  it('shows the stop to nought, every level with its quantity and the trailing, from the price now', async () => {
    routes({
      'POST /api/trades/preview': () =>
        json(
          preview({
            profitPlan: {
              state: 'planned',
              breakevenTrigger: 0.3,
              breakevenTriggerPrice: 238.11,
              breakevenPrice: 237.67,
              levels: [
                { number: 1, trigger: 1, share: 50, price: 239.77, quantity: 0.2, skip: null },
                { number: 2, trigger: 2, share: 25, price: 242.15, quantity: 0.1, skip: null },
              ],
              trailingTrigger: 1,
              trailingDistance: 0.5,
              trailingActivePrice: 239.77,
              trailingDistancePrice: 1.19,
            },
          }),
        ),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    const plan = await block(dialog);
    expect(plan.getByText('Стоп в ноль').nextSibling).toHaveTextContent(
      '237.67 после 238.11 (+0.3 %)',
    );
    expect(plan.getByText('Рубеж 1 · +1 %').nextSibling).toHaveTextContent(
      '0.2 SOL по 239.77 · 50 %',
    );
    expect(plan.getByText('Рубеж 2 · +2 %').nextSibling).toHaveTextContent(
      '0.1 SOL по 242.15 · 25 %',
    );
    expect(plan.getByText('Трейлинг').nextSibling).toHaveTextContent(
      '1.19 от лучшей цены после 239.77',
    );
    expect(plan.getByText('из настроек риска · оценка от текущей цены')).toBeInTheDocument();
    expect(plan.queryByRole('textbox')).toBeNull();
  });

  // Scenario «Рубеж не будет поставлен».
  it('says which levels will not be placed and keeps the entry possible', async () => {
    routes({
      'POST /api/trades/preview': () =>
        json(
          preview({
            profitPlan: {
              state: 'planned',
              breakevenTrigger: null,
              breakevenTriggerPrice: null,
              breakevenPrice: null,
              levels: [
                { number: 1, trigger: 1, share: 50, price: 239.77, quantity: 0.2, skip: null },
                {
                  number: 2,
                  trigger: 2,
                  share: 10,
                  price: 242.15,
                  quantity: 0,
                  skip: 'меньше минимума пары 0.1',
                },
                {
                  number: 3,
                  trigger: 5,
                  share: 25,
                  price: 249.27,
                  quantity: 0.1,
                  skip: 'дальше цели 245.54',
                },
              ],
              trailingTrigger: null,
              trailingDistance: null,
              trailingActivePrice: null,
              trailingDistancePrice: null,
            },
          }),
        ),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    const plan = await block(dialog);
    expect(plan.getByText('Рубеж 2 · +2 %').nextSibling).toHaveTextContent(
      'меньше минимума пары 0.1 SOL',
    );
    expect(plan.getByText('Рубеж 3 · +5 %').nextSibling).toHaveTextContent('дальше цели 245.54');
    expect(plan.getByText(/Вход возможен: такие рубежи не ставятся/)).toBeInTheDocument();
    expect(plan.queryByText('Стоп в ноль')).toBeNull();
    await waitFor(() =>
      expect(dialog.getByRole('button', { name: 'Купить на 100 USDT' })).toBeEnabled(),
    );
  });

  // Scenario «Фиксация выключена».
  it('says the protection is off and leads to «Риск»', async () => {
    routes();
    renderApp('/ideas');
    const dialog = await openDialog();

    const plan = await block(dialog);
    expect(
      plan.getByText(/Выключена в «Риске»: сделку закроют стоп, цель или срок\./),
    ).toBeInTheDocument();
    expect(plan.getByRole('link', { name: /Настроить в «Риске»/ })).toHaveAttribute(
      'href',
      '/risk',
    );
  });

  // Scenario «Фиксация не задана».
  it('says the protection is not set and leads to «Риск»', async () => {
    routes({
      'POST /api/trades/preview': () =>
        json(preview({ profitPlan: { ...preview().profitPlan, state: 'empty' } })),
    });
    renderApp('/ideas');
    const dialog = await openDialog();

    const plan = await block(dialog);
    expect(
      plan.getByText(/Не задана в «Риске»: сделку закроют стоп, цель или срок\./),
    ).toBeInTheDocument();
    expect(plan.getByRole('link', { name: /Настроить в «Риске»/ })).toHaveAttribute(
      'href',
      '/risk',
    );
  });

  // Change add-tinvest-accounts, task 6.3: spec exchange-accounts «В диалоге только свои».
  it('offers in the field of the account only the accounts of Bybit', async () => {
    const stocks: Account = {
      ...main,
      id: 'a9',
      name: 'Акции',
      exchange: 'tinvest',
      uid: null,
      apiKey: null,
      brokerAccount: '2000123456',
      brokerAccountName: 'Брокерский счёт',
    };
    const requests = routes({
      'GET /api/accounts': (request) => {
        const exchange = new URL(request.url).searchParams.get('exchange');
        return json([main, stocks].filter((account) => !exchange || account.exchange === exchange));
      },
    });
    renderApp('/ideas');

    const dialog = await openDialog();

    await waitFor(() => expect(dialog.getByLabelText('Аккаунт')).toHaveValue('a1'));
    const options = within(dialog.getByLabelText('Аккаунт'))
      .getAllByRole('option')
      .map((option) => option.textContent);
    expect(options).toContain('Основной');
    expect(options).not.toContain('Акции');
    const asked = requests.filter((request) => new URL(request.url).pathname === '/api/accounts');
    expect(asked.map((request) => new URL(request.url).searchParams.get('exchange'))).toEqual(
      asked.map(() => 'bybit'),
    );
  });
});

const stocks: Account = {
  ...main,
  id: 'a9',
  name: 'Акции',
  exchange: 'tinvest',
  uid: null,
  apiKey: null,
  brokerAccount: '2000123456',
  brokerAccountName: 'Брокерский счёт',
};

/** The routes of a share idea `SBER`: the risk of T-Invest and its set, the accounts of both exchanges, the count of a long. */
function shareRoutes(extra: Record<string, FakeRoute> = {}) {
  return routes({
    'GET /api/ideas': ideaPage([shareIdea()]),
    'GET /api/accounts': (request) => {
      const exchange = new URL(request.url).searchParams.get('exchange');
      return json([main, stocks].filter((account) => !exchange || account.exchange === exchange));
    },
    'GET /api/risk/tinvest/state': () => json(shareRiskState()),
    'GET /api/risk/tinvest/settings': () => json(shareSettings()),
    'POST /api/trades/preview': () => json(sharePreview()),
    ...extra,
  });
}

function sharePreview(overrides: Partial<EntryPreview> = {}): EntryPreview {
  const passed = (code: string, text: string) => ({ code, passed: true, text });
  return preview({
    exchange: 'tinvest',
    currency: 'RUB',
    company: 'Сбер Банк',
    lots: 3,
    lot: 10,
    price: 306.7,
    amount: 10000,
    leverage: 1,
    quantity: 30,
    value: 9201,
    margin: 9201,
    ideaEntry: 301.5,
    ideaStop: 295.47,
    ideaTarget: 313.56,
    stop: 298,
    limitStop: 297.5,
    target: 313.56,
    accountId: 'a9',
    accountName: 'Акции',
    free: 15000,
    lossAtStop: -261,
    profitAtTarget: 211.9,
    checks: [
      passed('amount', 'Сумма не больше 20 000 ₽'),
      passed('session', 'Основная сессия открыта'),
      passed('free', 'Свободных рублей хватает'),
    ],
    ...overrides,
  });
}

const shareRow = () => screen.findByRole('row', { name: 'SBER breakout-long 1h' });
const shareButton = async () => within(await shareRow()).findByRole('button', { name: /^Войти/ });

// Change take-moex-idea-trades, tasks 7.4 and 7.5: spec idea-trades «Кнопка „Войти“ у идеи акции».
describe('the column «Сделка» of the ideas of shares', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('has an enabled «Войти» when the set of T-Invest, its account, the switch and the session allow it', async () => {
    shareRoutes();
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() => expect(button).toBeEnabled());
  });

  // Scenario «Основная сессия закрыта».
  it('disables «Войти» with the time the main session opens when it is closed', async () => {
    const opens = new Date();
    opens.setDate(opens.getDate() + 1);
    opens.setHours(10, 0, 0, 0);
    shareRoutes({
      'GET /api/risk/tinvest/state': () =>
        json(shareRiskState({ sessionOpen: false, opens: opens.getTime() })),
    });
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'основная сессия закрыта, откроется завтра в 10:00'),
    );
    expect(button).toBeDisabled();
  });

  // Scenario «Аккаунта Т-Инвест нет».
  it('disables «Войти» with a hint to add an account of T-Invest when there is only an account of Bybit', async () => {
    shareRoutes({
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ exchangeAccounts: 0 })),
    });
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'добавьте аккаунт Т-Инвест в «Аккаунтах»'),
    );
    expect(button).toBeDisabled();
  });

  // Scenario «Торговля выключена на сервере».
  it('disables «Войти» when the trading of shares is off on the server', async () => {
    shareRoutes({
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ tradingEnabled: false })),
    });
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'торговля по акциям выключена на сервере'),
    );
    expect(button).toBeDisabled();
  });

  // Scenario «Задан только набор Bybit».
  it('disables «Войти» of a share while the set of T-Invest is empty, and leaves the idea of a pair enabled', async () => {
    shareRoutes({
      'GET /api/ideas': ideaPage([shareIdea(), idea()]),
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ limitsSet: false })),
    });
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'задайте пределы Т-Инвест в разделе «Риск»'),
    );
    await waitFor(() => expect(enter()).resolves.toBeEnabled());
  });

  it('disables «Войти» of a short share when the shorts are off, but not of a long one', async () => {
    shareRoutes({
      'GET /api/ideas': ideaPage([
        shareIdea({ side: 'short', symbol: 'GAZP', id: 'idea-gazp' }),
        shareIdea(),
      ]),
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ shortsEnabled: false })),
    });
    renderApp('/ideas');

    const short = await within(
      await screen.findByRole('row', { name: 'GAZP breakout-long 1h' }),
    ).findByRole('button', { name: /^Войти/ });
    await waitFor(() =>
      expect(short).toHaveAttribute('title', 'шорты по акциям выключены на сервере'),
    );
    expect(short).toBeDisabled();
    await waitFor(async () => expect(await shareButton()).toBeEnabled());
  });

  // Scenario «Стоп-кран Bybit».
  it('keeps «Войти» of a share enabled while Bybit is halted, and halts only the idea of a pair', async () => {
    shareRoutes({
      'GET /api/ideas': ideaPage([shareIdea(), idea()]),
      'GET /api/risk/bybit/state': () =>
        json(
          riskState({
            halt: { haltedAt: Date.now(), loss: 52.1, limit: 50, notClosed: [], liftedAt: null },
          }),
        ),
    });
    renderApp('/ideas');

    await waitFor(async () => expect(await shareButton()).toBeEnabled());
    const pairButton = await enter();
    await waitFor(() => expect(pairButton).toHaveAttribute('title', 'вход запрещён стоп-краном'));
  });

  it('disables «Войти» of a share while T-Invest is halted, and keeps the idea of a pair enabled', async () => {
    shareRoutes({
      'GET /api/ideas': ideaPage([shareIdea(), idea()]),
      'GET /api/risk/tinvest/state': () =>
        json(
          shareRiskState({
            halt: { haltedAt: Date.now(), loss: 5200, limit: 5000, notClosed: [], liftedAt: null },
          }),
        ),
    });
    renderApp('/ideas');

    const button = await shareButton();
    await waitFor(() =>
      expect(button).toHaveAttribute('title', 'вход по акциям запрещён стоп-краном Т-Инвест'),
    );
    await waitFor(async () => expect(await enter()).toBeEnabled());
  });
});

// Change take-moex-idea-trades, task 10.3: spec idea-trades «Диалог входа по акции».
describe('the entry dialog of a share', () => {
  afterEach(() => vi.unstubAllGlobals());

  async function openShareDialog() {
    const button = await shareButton();
    await waitFor(() => expect(button).toBeEnabled());
    await userEvent.click(button);
    return within(await screen.findByRole('dialog', { name: 'Вход в сделку' }));
  }

  // Scenario «Кнопка покупки акции».
  it('names the company in the header, the lots and the shares, and «Купить на 10 000 ₽»', async () => {
    shareRoutes();
    renderApp('/ideas');
    const dialog = await openShareDialog();

    expect(await dialog.findByText('SBER · Сбер Банк')).toBeInTheDocument();
    expect(await dialog.findByText(/3 лота · 30 акций/)).toBeInTheDocument();
    expect(await dialog.findByRole('button', { name: 'Купить на 10 000 ₽' })).toBeEnabled();
    const levels = within(dialog.getByRole('table', { name: 'Уровни входа' }));
    expect(levels.getByText('306.70 ₽')).toBeInTheDocument();
    expect(dialog.getByText('свободно 15 000.00 ₽')).toBeInTheDocument();
    expect(dialog.getByLabelText('Сумма сделки')).toHaveValue('10000');
  });

  it('offers the accounts of T-Invest only', async () => {
    const requests = shareRoutes();
    renderApp('/ideas');
    const dialog = await openShareDialog();

    const choice = dialog.getByLabelText('Аккаунт');
    await waitFor(() =>
      expect(
        within(choice)
          .getAllByRole('option')
          .map((option) => option.textContent),
      ).toEqual(['Акции']),
    );
    expect(
      requests
        .filter((request) => new URL(request.url).pathname === '/api/accounts')
        .map((request) => new URL(request.url).searchParams.get('exchange')),
    ).toContain('tinvest');
  });

  // Scenario «Сделка по акции без плана».
  it('has no leverage and no block «Фиксация прибыли»', async () => {
    shareRoutes();
    renderApp('/ideas');
    const dialog = await openShareDialog();

    await dialog.findByText(/3 лота · 30 акций/);
    expect(dialog.queryByLabelText('Плечо')).toBeNull();
    expect(screen.queryByRole('region', { name: 'Фиксация прибыли' })).toBeNull();
    expect(dialog.queryByText(/Залог/)).toBeNull();
  });

  // Scenario «Кнопка шорта акции».
  it('names «Продать на 10 000 ₽» of a short and says it is on a margin account without the carry fee', async () => {
    shareRoutes({
      'GET /api/ideas': ideaPage([shareIdea({ side: 'short', symbol: 'GAZP', id: 'idea-gazp' })]),
      'POST /api/trades/preview': () => json(sharePreview({ side: 'short' })),
    });
    renderApp('/ideas');
    const button = await within(
      await screen.findByRole('row', { name: 'GAZP breakout-long 1h' }),
    ).findByRole('button', { name: /^Войти/ });
    await waitFor(() => expect(button).toBeEnabled());
    await userEvent.click(button);
    const dialog = within(await screen.findByRole('dialog', { name: 'Вход в сделку' }));

    expect(await dialog.findByRole('button', { name: 'Продать на 10 000 ₽' })).toBeEnabled();
    expect(dialog.getByText(/шорт на маржинальном счёте/)).toHaveTextContent(
      'плата за перенос позиции через ночь в расчёт не входит',
    );
  });

  it('shows the trading time left in place of the moment when the end of the term is not known', async () => {
    shareRoutes({
      'POST /api/trades/preview': () =>
        json(sharePreview({ untilKnown: false, tradingLeft: 90 * 60_000, until: 0 })),
    });
    renderApp('/ideas');
    const dialog = await openShareDialog();

    expect(await dialog.findByText('через 1 ч 30 мин торгов · по рынку')).toBeInTheDocument();
  });

  // Scenario «Сессия закрылась при открытом диалоге».
  it('turns the check of the session red with the time of the opening and shuts the button', async () => {
    let closed = false;
    shareRoutes({
      'POST /api/trades/preview': () =>
        json(
          closed
            ? sharePreview({
                passed: false,
                checks: [
                  {
                    code: 'session',
                    passed: false,
                    text: 'Основная сессия закрыта, откроется завтра в 10:00',
                  },
                ],
              })
            : sharePreview(),
        ),
    });
    renderApp('/ideas');
    const dialog = await openShareDialog();
    expect(await dialog.findByRole('button', { name: 'Купить на 10 000 ₽' })).toBeEnabled();

    closed = true;
    const check = await dialog.findByText(
      /Основная сессия закрыта, откроется завтра в 10:00/,
      undefined,
      {
        timeout: 8000,
      },
    );
    expect(check.closest('li')).toHaveAttribute('data-passed', 'false');
    expect(dialog.getByRole('button', { name: 'Купить на 10 000 ₽' })).toBeDisabled();
  }, 15000);

  it('sends the entry with the account of T-Invest and the amount in roubles', async () => {
    const requests = shareRoutes({
      'POST /api/trades': () => json(trade({ exchange: 'tinvest', currency: 'RUB' })),
    });
    renderApp('/ideas');
    const dialog = await openShareDialog();

    await userEvent.click(await dialog.findByRole('button', { name: 'Купить на 10 000 ₽' }));

    await waitFor(async () =>
      expect(await bodiesOf(requests, 'POST', '/api/trades')).toEqual([
        { ideaId: 'idea-sber', accountId: 'a9', amount: 10000 },
      ]),
    );
  });
});

// Change add-manual-trades, task 6.2: spec manual-trades «Окно ручного входа».
describe('the window of the entry by hand', () => {
  afterEach(() => vi.unstubAllGlobals());

  const manualPreview = (overrides: Partial<EntryPreview> = {}) =>
    preview({
      price: 238.42,
      ideaEntry: null,
      ideaStop: null,
      ideaTarget: null,
      stop: 231.27,
      stopSource: 'limit',
      limitStop: 231.27,
      target: null,
      targetDistance: null,
      profitAtTarget: null,
      until: null,
      checks: preview().checks.filter((check) => check.code !== 'idea' && check.code !== 'time'),
      ...overrides,
    });

  function pageRoutes(extra: Record<string, FakeRoute> = {}) {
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
      'GET /api/market/pairs/SOLUSDT/pumps': () => json([]),
      'GET /api/accounts': () => json([main]),
      'GET /api/risk/bybit/state': () => json(riskState()),
      'GET /api/trades': tradePage([]),
      'POST /api/trades/manual/preview': () => json(manualPreview()),
      ...extra,
    });
  }

  async function openWindow(side: 'Лонг' | 'Шорт' = 'Лонг') {
    renderApp('/market/SOLUSDT?timeframe=1h');
    const button = await screen.findByRole('button', { name: side });
    await waitFor(() => expect(button).toBeEnabled());
    await userEvent.click(button);
    return within(await screen.findByRole('dialog', { name: 'Вход в сделку' }));
  }

  // Scenario «Кнопка лонга».
  it('names the buy and its amount on the button once every check passed', async () => {
    pageRoutes();
    const dialog = await openWindow();

    const buy = await dialog.findByRole('button', { name: 'Купить на 100 USDT' });
    await waitFor(() => expect(buy).toBeEnabled());
  });

  // Scenario «Кнопка шорта».
  it('names the sell on the button of a short', async () => {
    const requests = pageRoutes({
      'POST /api/trades/manual/preview': () => json(manualPreview({ side: 'short' })),
    });
    const dialog = await openWindow('Шорт');

    expect(await dialog.findByRole('button', { name: 'Продать на 100 USDT' })).toBeInTheDocument();
    expect(dialog.getByText('шорт')).toBeInTheDocument();
    await waitFor(async () =>
      expect((await bodiesOf(requests, 'POST', '/api/trades/manual/preview'))[0]).toMatchObject({
        symbol: 'SOLUSDT',
        side: 'short',
      }),
    );
  });

  // Scenario «Расстояние до стопа»: and the count is asked again with the typed stop.
  it('tells how far the typed stop is from the price and counts the entry with it', async () => {
    const requests = pageRoutes();
    const dialog = await openWindow();
    await dialog.findByText(/цена сейчас 238\.42/);

    await userEvent.type(dialog.getByRole('textbox', { name: 'Стоп' }), '233.00');

    expect(await dialog.findByText('−2.27 % от цены')).toBeInTheDocument();
    await waitFor(async () =>
      expect(
        (await bodiesOf(requests, 'POST', '/api/trades/manual/preview')).some(
          (body) => (body as { stop: number | null }).stop === 233,
        ),
      ).toBe(true),
    );
  });

  // Scenario «Пустые поля».
  it('says what the empty stop, target and end mean', async () => {
    pageRoutes();
    const dialog = await openWindow();

    expect(await dialog.findByText('пусто — стоп по пределу 3 %')).toBeInTheDocument();
    expect(dialog.getByText('пусто — без цели')).toBeInTheDocument();
    expect(dialog.getByText('пусто — без срока')).toBeInTheDocument();
    expect(dialog.getByText('нет · до стопа, цели или «Закрыть»')).toBeInTheDocument();
    expect(dialog.getByText('стоп не задан · по пределу 3 % — 231.27')).toBeInTheDocument();
  });

  // Scenario «Вход отклонён сервером».
  it('stays open with the reason when the server refuses the entry', async () => {
    pageRoutes({
      'POST /api/trades/manual': () =>
        json(
          { checks: [{ code: 'levels', passed: false, text: 'Стоп лонга 233 выше цены 232.5' }] },
          422,
        ),
    });
    const dialog = await openWindow();
    const buy = await dialog.findByRole('button', { name: 'Купить на 100 USDT' });
    await waitFor(() => expect(buy).toBeEnabled());

    await userEvent.click(buy);

    expect(await dialog.findByRole('alert')).toHaveTextContent('Стоп лонга 233 выше цены 232.5');
    expect(screen.getByRole('dialog', { name: 'Вход в сделку' })).toBeInTheDocument();
  });

  // Review of add-manual-trades: a refusal for one account goes once another account is chosen.
  it('drops the refusal of the server when another account is chosen', async () => {
    pageRoutes({
      'GET /api/accounts': () => json([main, { ...main, id: 'a2', name: 'Суб-счёт идей' }]),
      'POST /api/trades/manual': () =>
        json(
          { checks: [{ code: 'pairTrade', passed: false, text: 'По SOLUSDT уже есть сделка' }] },
          422,
        ),
    });
    const dialog = await openWindow();
    const buy = await dialog.findByRole('button', { name: 'Купить на 100 USDT' });
    await waitFor(() => expect(buy).toBeEnabled());
    await userEvent.click(buy);
    expect(await dialog.findByRole('alert')).toHaveTextContent('По SOLUSDT уже есть сделка');

    await userEvent.selectOptions(dialog.getByLabelText('Аккаунт'), 'a2');

    await waitFor(() => expect(dialog.queryByRole('alert')).toBeNull());
  });

  // Spec manual-trades «Стоп дальше предела»: the typed stop of a short beyond the limit gives way to it.
  it('warns that a typed stop beyond the limit gives way to it', async () => {
    pageRoutes({
      'POST /api/trades/manual/preview': () =>
        json(manualPreview({ side: 'short', stop: 245.57, limitStop: 245.57, ideaStop: 250 })),
    });
    const dialog = await openWindow('Шорт');
    await dialog.findByText(/цена сейчас 238\.42/);

    await userEvent.type(dialog.getByRole('textbox', { name: 'Стоп' }), '250');

    expect(await dialog.findByText('дальше предела 3 % — уйдёт 245.57')).toBeInTheDocument();
    expect(dialog.getByText('по пределу 3 % — 245.57 (ваш 250.00 дальше)')).toBeInTheDocument();
  });
});
