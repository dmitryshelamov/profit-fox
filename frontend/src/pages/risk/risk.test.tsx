import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Account } from '@/api/accounts';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import {
  emptySettings,
  riskSettings,
  riskState,
  shareRiskState,
  shareSettings,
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

function routes(extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/accounts': () => json([main]),
    'GET /api/risk/bybit/state': () => json(riskState()),
    'GET /api/risk/bybit/settings': () => json(riskSettings()),
    ...extra,
  });
}

const field = (name: string) => screen.findByRole('textbox', { name });

const halted = riskState({
  halt: {
    haltedAt: Date.UTC(2026, 10, 28, 12, 42),
    loss: 52.1,
    limit: 50,
    notClosed: ['DOGEUSDT'],
    liftedAt: null,
  },
});

// Change take-idea-trades, task 9.3: spec trade-risk «Раздел „Риск“», «Настройки риска», «Сроки и попытки».
describe('the section «Риск»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Состояние риска».
  it('shows the loss of the day, the open trades and the sum in trades beside their limits', async () => {
    routes();
    renderApp('/risk');

    const strip = await screen.findByRole('region', { name: 'Состояние риска' });
    expect(strip).toHaveTextContent('−4.20 из −50.00 USDT');
    expect(strip).toHaveTextContent('2 из 5');
    expect(strip).toHaveTextContent('300 из 1 000 USDT');
    expect(strip).toHaveTextContent('работает');
    expect(strip).toHaveTextContent('Bybit: поток · 1 аккаунт');
    expect(within(strip).queryByTestId('closed-result')).toBeNull();
    expect(within(strip).queryByTestId('open-unrealised')).toBeNull();
  });

  // Scenario «Пределы не заданы».
  it('asks to set the limits instead of the state and leaves the limit fields empty', async () => {
    routes({
      'GET /api/risk/bybit/state': () => json(riskState({ limitsSet: false })),
      'GET /api/risk/bybit/settings': () => json(emptySettings()),
    });
    renderApp('/risk');

    expect(
      await screen.findByText(/Пределы не заданы: вход в идеи невозможен/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Состояние риска' })).toBeNull();
    for (const name of [
      'Сумма на сделку',
      'Открытых сделок',
      'Общая сумма в сделках',
      'Потеря на сделку не больше',
      'Убыток за день не больше',
    ]) {
      expect(await field(name)).toHaveValue('');
    }
  });

  // Change add-tinvest-accounts, task 6.3: the default account of the trades by ideas is one of Bybit.
  it('offers as the default account only the accounts of Bybit', async () => {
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
    renderApp('/risk');

    const choice = await screen.findByLabelText('Аккаунт по умолчанию');
    await waitFor(() => expect(choice).toHaveValue('a1'));
    const options = within(choice)
      .getAllByRole('option')
      .map((option) => option.textContent);
    expect(options).toContain('Основной');
    expect(options).not.toContain('Акции');
    expect(
      requests
        .filter((request) => new URL(request.url).pathname === '/api/accounts')
        .map((request) => new URL(request.url).searchParams.get('exchange')),
    ).toContain('bybit');
  });

  // Scenario «Параметры по группам».
  it('puts the parameters in five groups', async () => {
    routes();
    renderApp('/risk');

    await screen.findByRole('form', { name: 'Параметры риска' });
    const group = (name: string) => within(screen.getByRole('region', { name }));
    await waitFor(() =>
      expect(group('Размер сделки').getByLabelText('Аккаунт по умолчанию')).toHaveValue('a1'),
    );
    expect(group('Размер сделки').getByLabelText('Сумма по умолчанию')).toHaveValue('100');
    expect(group('Размер сделки').getByLabelText('Плечо')).toHaveValue('3');
    expect(group('Пределы входа').getByLabelText('Сумма на сделку')).toHaveValue('200');
    expect(group('Пределы входа').getByLabelText('Открытых сделок')).toHaveValue('5');
    expect(group('Пределы входа').getByLabelText('Общая сумма в сделках')).toHaveValue('1000');
    expect(group('Защита сделки').getByLabelText('Потеря на сделку не больше')).toHaveValue('3');
    expect(group('Стоп-кран').getByLabelText('Убыток за день не больше')).toHaveValue('50');
    const times = group('Сроки и попытки');
    expect(times.getByLabelText('Не входить, если до срока идеи меньше')).toBeInTheDocument();
    expect(times.getByLabelText('Ждать приёма входа')).toBeInTheDocument();
    expect(times.getByLabelText('Попыток вернуть стоп')).toBeInTheDocument();
  });

  // Scenario «Значения по умолчанию».
  it('has 1 minute, 30 seconds and 3 attempts in «Сроки и попытки» on a fresh bench', async () => {
    routes({ 'GET /api/risk/bybit/settings': () => json(emptySettings()) });
    renderApp('/risk');

    expect(await field('Не входить, если до срока идеи меньше')).toHaveValue('1');
    expect(await field('Ждать приёма входа')).toHaveValue('30');
    expect(await field('Попыток вернуть стоп')).toHaveValue('3');
  });

  // Scenario «Подсказка к пределу потери».
  it('hints under the loss limit how far half the way to liquidation is at the leverage in the field', async () => {
    routes();
    renderApp('/risk');

    expect(
      await screen.findByText('меньше 16.6 % при плече 3× — половина пути до ликвидации'),
    ).toBeInTheDocument();
    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '10');
    expect(
      await screen.findByText('меньше 5 % при плече 10× — половина пути до ликвидации'),
    ).toBeInTheDocument();
  });

  // Scenario «Правка не сохранена».
  it('marks unsaved edits, sends nothing before «Сохранить» and drops the edits by «Сбросить правки»', async () => {
    const requests = routes();
    renderApp('/risk');
    expect(await screen.findByText(/Правок нет\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Сохранить' })).toBeDisabled();

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '5');
    await userEvent.type(await field('Сумма по умолчанию'), '5');

    expect(
      screen.getByText('2 несохранённые правки · вход считает по прежним'),
    ).toBeInTheDocument();
    expect(requests.some((request) => request.method === 'PUT')).toBe(false);
    await userEvent.click(screen.getByRole('button', { name: 'Сбросить правки' }));
    expect(await field('Плечо')).toHaveValue('3');
    expect(screen.getByText(/Правок нет\./)).toBeInTheDocument();
  });

  it('saves all the parameters with one request and takes the saved ones as the base', async () => {
    const requests = routes({
      'PUT /api/risk/bybit/settings': async (request) =>
        json({
          ...riskSettings(),
          ...(await request.json()),
          savedAt: Date.UTC(2026, 10, 28, 12, 0),
        }),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '5');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    await waitFor(async () =>
      expect(await bodiesOf(requests, 'PUT', '/api/risk/bybit/settings')).toEqual([
        expect.objectContaining({
          defaultAccountId: 'a1',
          defaultAmount: 100,
          leverage: 5,
          maxAmount: 200,
          maxOpenTrades: 5,
          maxTotalAmount: 1000,
          maxLossPercent: 3,
          maxDayLoss: 50,
          expiryMarginMinutes: 1,
          entryWaitSeconds: 30,
          stopAttempts: 3,
        }),
      ]),
    );
    expect(await screen.findByText(/Параметры сохранены 28.11 15:00/)).toBeInTheDocument();
    expect(await field('Плечо')).toHaveValue('5');
  });

  // Scenarios «Отказ под полем» and «Ожидание вне границ».
  it('tells a refusal under its field and keeps the other edits', async () => {
    routes({
      'PUT /api/risk/bybit/settings': () =>
        json(
          {
            status: 422,
            errors: [
              {
                code: 'OutOfRange',
                field: 'maxLossPercent',
                reason: 'При плече 10× предел потери должен быть меньше 5 %',
              },
              { code: 'OutOfRange', field: 'entryWaitSeconds', reason: 'от 10 до 120 секунд' },
            ],
          },
          422,
        ),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '10');
    await userEvent.clear(await field('Потеря на сделку не больше'));
    await userEvent.type(await field('Потеря на сделку не больше'), '6');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    const loss = await field('Потеря на сделку не больше');
    await waitFor(() =>
      expect(loss).toHaveAccessibleDescription(/предел потери должен быть меньше 5 %/),
    );
    expect(await field('Ждать приёма входа')).toHaveAccessibleDescription('от 10 до 120 секунд');
    expect(await field('Плечо')).toHaveValue('10');
    expect(loss).toHaveValue('6');
    expect(screen.getByText(/2 несохранённые правки/)).toBeInTheDocument();
  });

  // Review R2: a fraction in a field of whole numbers and a number that is not finite are told at their fields, and
  // nothing is sent.
  it('tells a fraction in a whole field and an infinite number at their fields and sends nothing', async () => {
    const requests = routes();
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '2.5');
    await userEvent.clear(await field('Сумма по умолчанию'));
    await userEvent.type(await field('Сумма по умолчанию'), '1e400');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await field('Плечо')).toHaveAccessibleDescription('Введите целое число');
    expect(await field('Сумма по умолчанию')).toHaveAccessibleDescription(/Введите число/);
    expect(requests.filter((request) => request.method === 'PUT')).toHaveLength(0);
    expect(await field('Плечо')).toHaveValue('2.5');
  });

  // Review R2: a refusal whose errors are not a list is one general reason; the page and the draft stay.
  it('shows a refusal of another form as one reason and keeps the draft', async () => {
    routes({
      'PUT /api/risk/bybit/settings': () =>
        json(
          {
            title: 'One or more validation errors occurred.',
            status: 400,
            errors: { leverage: ['The JSON value could not be converted.'] },
          },
          400,
        ),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '4');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await screen.findByText(/One or more validation errors occurred/)).toBeInTheDocument();
    expect(await field('Плечо')).toHaveValue('4');
  });

  // Scenario «Баннер стоп-крана».
  it('shows the halt with its moment, loss, limit and the pairs not closed, and lifts it', async () => {
    let state = halted;
    const requests = routes({
      'GET /api/risk/bybit/state': () => json(state),
      'POST /api/risk/bybit/halt/lift': () => {
        state = riskState();
        return new Response(null, { status: 204 });
      },
    });
    renderApp('/risk');

    const banner = await screen.findByRole('region', { name: 'Баннер стоп-крана' });
    expect(banner).toHaveTextContent('28.11 15:42');
    expect(banner).toHaveTextContent('52.10');
    expect(banner).toHaveTextContent('50.00');
    expect(banner).toHaveTextContent('DOGEUSDT');
    await userEvent.click(within(banner).getByRole('button', { name: 'Снять запрет' }));

    await waitFor(() =>
      expect(screen.queryByRole('region', { name: 'Баннер стоп-крана' })).toBeNull(),
    );
    expect(requests.some((request) => request.url.endsWith('/api/risk/bybit/halt/lift'))).toBe(
      true,
    );
  });

  it('shows why the ban cannot be lifted', async () => {
    routes({
      'GET /api/risk/bybit/state': () => json(halted),
      'POST /api/risk/bybit/halt/lift': () =>
        json({ status: 409, detail: 'сделка DOGEUSDT ещё закрывается' }, 409),
    });
    renderApp('/risk');

    await userEvent.click(await screen.findByRole('button', { name: 'Снять запрет' }));

    expect(await screen.findByText('сделка DOGEUSDT ещё закрывается')).toHaveAttribute(
      'role',
      'alert',
    );
    expect(screen.getByRole('region', { name: 'Баннер стоп-крана' })).toBeInTheDocument();
  });

  // Change add-profit-protection, task 8.1: spec trade-risk «Раздел „Риск“» — the group «Фиксация прибыли».
  describe('the group «Фиксация прибыли»', () => {
    const planned = riskSettings({
      profitProtection: true,
      breakevenTrigger: 0.3,
      profitLevels: [
        { trigger: 1, share: 50 },
        { trigger: 2, share: 25 },
      ],
      trailingTrigger: 1,
      trailingDistance: 0.5,
    });
    const group = () => within(screen.getByRole('region', { name: 'Фиксация прибыли' }));

    // Scenario «Параметры по группам».
    it('has the switch, the trigger of the breakeven, the rows of the levels and the trailing', async () => {
      routes({ 'GET /api/risk/bybit/settings': () => json(planned) });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await waitFor(() =>
        expect(group().getByRole('switch', { name: 'Фиксация прибыли' })).toBeChecked(),
      );
      expect(group().getByLabelText('Перенести стоп в ноль после')).toHaveValue('0.3');
      expect(group().getByLabelText('Цена прошла, рубеж 1')).toHaveValue('1');
      expect(group().getByLabelText('Продать, рубеж 1')).toHaveValue('50');
      expect(group().getByLabelText('Цена прошла, рубеж 2')).toHaveValue('2');
      expect(group().getByLabelText('Продать, рубеж 2')).toHaveValue('25');
      expect(group().getByLabelText('Включить после')).toHaveValue('1');
      expect(group().getByLabelText('Расстояние от лучшей цены')).toHaveValue('0.5');
      expect(
        group().getByText(/цена прошла 100.30 — стоп всей позиции встаёт на 100.11/),
      ).toBeInTheDocument();
      expect(
        group().getByText(/после 101.00 стоп идёт на 0.50 ниже лучшей цены/),
      ).toBeInTheDocument();
      const names = screen
        .getAllByRole('region')
        .map((region) => region.getAttribute('aria-label'));
      expect(names.indexOf('Фиксация прибыли')).toBeGreaterThan(names.indexOf('Стоп-кран'));
      expect(names.indexOf('Фиксация прибыли')).toBeLessThan(names.indexOf('Сроки и попытки'));
    });

    // Scenario «Фиксация выключена».
    it('keeps the saved values editable while off and says they do not act on new trades', async () => {
      routes({
        'GET /api/risk/bybit/settings': () => json({ ...planned, profitProtection: false }),
      });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await waitFor(() =>
        expect(group().getByRole('switch', { name: 'Фиксация прибыли' })).not.toBeChecked(),
      );
      expect(group().getByText('Выключена')).toBeInTheDocument();
      expect(
        group().getByText(/не действуют: новые сделки ведутся как раньше/),
      ).toBeInTheDocument();
      const breakeven = group().getByLabelText('Перенести стоп в ноль после');
      expect(breakeven).toHaveValue('0.3');
      expect(breakeven).toBeEnabled();
      await userEvent.clear(breakeven);
      await userEvent.type(breakeven, '0.5');
      expect(breakeven).toHaveValue('0.5');
    });

    // Scenario «Выключатель не сохранён».
    it('marks the switch turned and not saved as an edit and sends nothing', async () => {
      const requests = routes({ 'GET /api/risk/bybit/settings': () => json(planned) });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await userEvent.click(group().getByRole('switch', { name: 'Фиксация прибыли' }));

      expect(group().getByRole('switch', { name: 'Фиксация прибыли' })).not.toBeChecked();
      expect(
        screen.getByText('1 несохранённая правка · вход считает по прежним'),
      ).toBeInTheDocument();
      expect(requests.some((request) => request.method === 'PUT')).toBe(false);
    });

    // Scenario «Строка рубежа».
    it('adds a row of a level with its trigger, share and removal, not acting before «Сохранить»', async () => {
      const requests = routes({
        'PUT /api/risk/bybit/settings': async (request) =>
          json({
            ...riskSettings(),
            ...(await request.json()),
            savedAt: Date.UTC(2026, 10, 28, 12, 0),
          }),
      });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await userEvent.click(group().getByRole('button', { name: '+ Добавить рубеж' }));
      await userEvent.type(group().getByLabelText('Цена прошла, рубеж 1'), '1');
      await userEvent.type(group().getByLabelText('Продать, рубеж 1'), '50');

      expect(group().getByRole('button', { name: 'Удалить рубеж 1' })).toBeInTheDocument();
      expect(screen.getByText(/1 несохранённая правка/)).toBeInTheDocument();
      expect(requests.some((request) => request.method === 'PUT')).toBe(false);

      await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));
      await waitFor(async () =>
        expect(await bodiesOf(requests, 'PUT', '/api/risk/bybit/settings')).toEqual([
          expect.objectContaining({
            profitProtection: false,
            breakevenTrigger: null,
            profitLevels: [{ trigger: 1, share: 50 }],
            trailingTrigger: null,
            trailingDistance: null,
          }),
        ]),
      );
    });

    it('removes a row of a level by its button', async () => {
      routes({ 'GET /api/risk/bybit/settings': () => json(planned) });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await userEvent.click(await screen.findByRole('button', { name: 'Удалить рубеж 1' }));

      expect(group().getByLabelText('Цена прошла, рубеж 1')).toHaveValue('2');
      expect(group().queryByLabelText('Цена прошла, рубеж 2')).toBeNull();
    });

    // Scenario «Пятый рубеж».
    it('makes «Добавить рубеж» unavailable at five levels', async () => {
      routes({
        'GET /api/risk/bybit/settings': () =>
          json(
            riskSettings({
              profitLevels: [1, 2, 3, 4, 5].map((trigger) => ({ trigger, share: 10 })),
            }),
          ),
      });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await waitFor(() =>
        expect(group().getByRole('button', { name: '+ Добавить рубеж' })).toBeDisabled(),
      );
      expect(group().getByText('рубежей пять — больше добавить нельзя')).toBeInTheDocument();
    });

    // Scenario «Подсказка к процентам».
    it('hints that the percents are moves of the price, +5 % to the margin at 5×', async () => {
      routes();
      renderApp('/risk');

      await userEvent.clear(await field('Плечо'));
      await userEvent.type(await field('Плечо'), '5');

      expect(
        await screen.findByText(
          'Проценты — движение цены от цены входа, без плеча: +1 % цены при плече 5× — это +5 % к залогу.',
        ),
      ).toBeInTheDocument();
    });

    // Scenario «Отказ под рубежами».
    it('tells a refusal of the levels under their list and keeps the other edits', async () => {
      routes({
        'PUT /api/risk/bybit/settings': () =>
          json(
            {
              status: 422,
              errors: [
                {
                  code: 'Total',
                  field: 'profitLevels',
                  reason: 'сумма долей не больше 100 %: сейчас 120 %',
                },
              ],
            },
            422,
          ),
      });
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await userEvent.click(group().getByRole('button', { name: '+ Добавить рубеж' }));
      await userEvent.type(group().getByLabelText('Цена прошла, рубеж 1'), '0.5');
      await userEvent.type(group().getByLabelText('Продать, рубеж 1'), '60');
      await userEvent.click(group().getByRole('button', { name: '+ Добавить рубеж' }));
      await userEvent.type(group().getByLabelText('Цена прошла, рубеж 2'), '1');
      await userEvent.type(group().getByLabelText('Продать, рубеж 2'), '60');
      await userEvent.clear(await field('Плечо'));
      await userEvent.type(await field('Плечо'), '4');
      await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

      const list = await screen.findByRole('group', { name: 'Рубежи' });
      expect(await within(list).findByRole('alert')).toHaveTextContent(
        'сумма долей не больше 100 %: сейчас 120 %',
      );
      expect(group().getByLabelText('Продать, рубеж 1')).toHaveAttribute('aria-invalid', 'true');
      expect(group().getByLabelText('Продать, рубеж 2')).toHaveValue('60');
      expect(await field('Плечо')).toHaveValue('4');
      expect(screen.getByText(/2 несохранённые правки/)).toBeInTheDocument();
    });

    it('tells a half-filled row of a level at the levels and sends nothing', async () => {
      const requests = routes();
      renderApp('/risk');

      await screen.findByRole('region', { name: 'Фиксация прибыли' });
      await userEvent.click(group().getByRole('button', { name: '+ Добавить рубеж' }));
      await userEvent.type(group().getByLabelText('Цена прошла, рубеж 1'), '1');
      await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

      const list = await screen.findByRole('group', { name: 'Рубежи' });
      expect(await within(list).findByRole('alert')).toHaveTextContent(
        'Введите порог и долю рубежа',
      );
      expect(requests.filter((request) => request.method === 'PUT')).toHaveLength(0);
    });
  });
});

// Change apply-loss-limit-to-open-trades, task 7.2 (design.md, decision 7; spec trade-risk «Предупреждение о смене предела»):
// while the loss limit is edited and not saved, the trades whose stop would change and those that would close by the market.
describe('the warning of a new loss limit', () => {
  afterEach(() => vi.unstubAllGlobals());

  const rows = [
    {
      tradeId: 't-xpin',
      symbol: 'XPINUSDT',
      side: 'long',
      stop: 90,
      newStop: 97,
      newSource: 'limit',
      closes: false,
      lossPercent: 0,
      priceKnown: true,
    },
    {
      tradeId: 't-lab',
      symbol: 'LABUSDT',
      side: 'short',
      stop: 110,
      newStop: 103,
      newSource: 'limit',
      closes: false,
      lossPercent: 4,
      priceKnown: true,
    },
    {
      tradeId: 't-nes',
      symbol: 'NESUSDT',
      side: 'short',
      stop: 0.3446,
      newStop: 0.3226,
      newSource: 'limit',
      closes: true,
      lossPercent: -5.01,
      priceKnown: true,
    },
  ];

  const previews = (requests: readonly Request[]) =>
    requests
      .filter(
        (request) => new URL(request.url).pathname === '/api/trades/settings/loss-limit-preview',
      )
      .map((request) => new URL(request.url).searchParams.get('percent'));

  // Scenario «Две сделки подтянутся, одна закроется».
  it('tells under the field the stops that change and the trades that close by the market', async () => {
    const requests = routes({
      'GET /api/risk/bybit/settings': () => json(riskSettings({ maxLossPercent: 10 })),
      'GET /api/trades/settings/loss-limit-preview': () => json(rows),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Потеря на сделку не больше'));
    await userEvent.type(await field('Потеря на сделку не больше'), '3');

    const group = within(screen.getByRole('region', { name: 'Защита сделки' }));
    expect(
      await group.findByText('Стоп сменится: XPINUSDT 90 → 97, LABUSDT 110 → 103'),
    ).toBeInTheDocument();
    const closes = group.getByText('Закроются по рынку: NESUSDT, −5.0 %');
    expect(closes).toHaveClass('text-warn');
    expect(previews(requests)).toEqual(['3']);
  });

  it('marks a pair whose price Bybit did not give', async () => {
    routes({
      'GET /api/risk/bybit/settings': () => json(riskSettings({ maxLossPercent: 10 })),
      'GET /api/trades/settings/loss-limit-preview': () =>
        json([{ ...rows[2], closes: false, lossPercent: null, priceKnown: false }]),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Потеря на сделку не больше'));
    await userEvent.type(await field('Потеря на сделку не больше'), '3');

    expect(
      await screen.findByText('Стоп сменится: NESUSDT 0.3446 → 0.3226 (цена неизвестна)'),
    ).toBeInTheDocument();
    expect(screen.queryByText(/Закроются по рынку/)).toBeNull();
  });

  // Scenario «Предел не меняли».
  it('shows nothing and asks nothing when only the leverage is edited', async () => {
    const requests = routes({
      'GET /api/trades/settings/loss-limit-preview': () => json(rows),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '5');
    await new Promise((resolve) => setTimeout(resolve, 500));

    expect(screen.queryByText(/Стоп сменится/)).toBeNull();
    expect(screen.queryByText(/Закроются по рынку/)).toBeNull();
    expect(previews(requests)).toEqual([]);
  });

  it('shows nothing when no trade would change', async () => {
    const requests = routes({
      'GET /api/risk/bybit/settings': () => json(riskSettings({ maxLossPercent: 10 })),
      'GET /api/trades/settings/loss-limit-preview': () => json([]),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Потеря на сделку не больше'));
    await userEvent.type(await field('Потеря на сделку не больше'), '3');
    await waitFor(() => expect(previews(requests)).toEqual(['3']));

    expect(screen.queryByText(/Стоп сменится/)).toBeNull();
    expect(screen.queryByText(/Закроются по рынку/)).toBeNull();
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

/** The routes of both tabs: the state and the set of Bybit and of T-Invest, the accounts of both. */
function bothRoutes(extra: Record<string, FakeRoute> = {}) {
  return routes({
    'GET /api/accounts': (request) => {
      const exchange = new URL(request.url).searchParams.get('exchange');
      return json([main, stocks].filter((account) => !exchange || account.exchange === exchange));
    },
    'GET /api/risk/tinvest/state': () => json(shareRiskState()),
    'GET /api/risk/tinvest/settings': () => json(shareSettings()),
    ...extra,
  });
}

const haltedShares = shareRiskState({
  halt: {
    haltedAt: Date.UTC(2026, 10, 28, 12, 42),
    loss: 5200,
    limit: 5000,
    notClosed: [],
    liftedAt: null,
  },
});

// Change take-moex-idea-trades, task 10.1: spec trade-risk «Вкладки раздела „Риск“», «Набор Т-Инвест».
describe('the tabs of the section «Риск»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Две вкладки».
  it('opens the tab «Bybit» with its groups in USDT and offers the tab «Т-Инвест» beside it', async () => {
    bothRoutes();
    renderApp('/risk');

    const tabs = await screen.findByRole('tablist', { name: 'Биржи' });
    expect(within(tabs).getByRole('tab', { name: 'Bybit' })).toHaveAttribute(
      'aria-selected',
      'true',
    );
    expect(within(tabs).getByRole('tab', { name: 'Т-Инвест' })).toHaveAttribute(
      'aria-selected',
      'false',
    );
    expect(await screen.findByRole('region', { name: 'Состояние риска' })).toHaveTextContent(
      '−4.20 из −50.00 USDT',
    );
    expect(await field('Плечо')).toHaveValue('3');
  });

  it('opens the tab of T-Invest by its address and by a click, and the address follows the click', async () => {
    bothRoutes();
    const app = renderApp('/risk');

    await userEvent.click(await screen.findByRole('tab', { name: 'Т-Инвест' }));

    expect(await field('Комиссия брокера')).toHaveValue('0.05');
    expect(app.history.location.search).toBe('?exchange=tinvest');
    await userEvent.click(screen.getByRole('tab', { name: 'Bybit' }));
    expect(app.history.location.search).toBe('');
  });

  // Scenario «Состояние набора Т-Инвест».
  it('shows the state of the set of T-Invest in roubles, with no leverage and no profit protection', async () => {
    bothRoutes();
    renderApp('/risk?exchange=tinvest');

    const strip = await screen.findByRole('region', { name: 'Состояние риска Т-Инвест' });
    expect(strip).toHaveTextContent('−1 200 из −5 000 ₽');
    expect(strip).toHaveTextContent('1 из 5');
    expect(strip).toHaveTextContent('9 201 из 100 000 ₽');
    expect(strip).toHaveTextContent('Т-Инвест: поток · 1 аккаунт');
    const group = (name: string) => within(screen.getByRole('region', { name }));
    expect(group('Размер сделки').getByLabelText('Сумма по умолчанию')).toBeInTheDocument();
    expect(group('Пределы входа').getByLabelText('Сумма на сделку')).toHaveValue('20000');
    expect(group('Защита сделки').getByLabelText('Потеря на сделку не больше')).toHaveValue('3');
    expect(group('Издержки').getByLabelText('Комиссия брокера')).toHaveValue('0.05');
    expect(group('Стоп-кран').getByLabelText('Убыток за день не больше')).toHaveValue('5000');
    expect(group('Сроки и попытки')).toBeTruthy();
    expect(screen.queryByLabelText('Плечо')).toBeNull();
    expect(screen.queryByRole('region', { name: 'Фиксация прибыли' })).toBeNull();
  });

  it('offers as the default account only the accounts of T-Invest', async () => {
    bothRoutes();
    renderApp('/risk?exchange=tinvest');

    const choice = await screen.findByLabelText('Аккаунт по умолчанию');
    await waitFor(() => expect(choice).toHaveValue('a9'));
    expect(
      within(choice)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['Не выбран', 'Акции']);
  });

  // Scenario «Набор Т-Инвест не задан».
  it('asks to set the limits of T-Invest while the tab «Bybit» shows its own state', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ limitsSet: false })),
      'GET /api/risk/tinvest/settings': () =>
        json(shareSettings({ defaultAccountId: null, maxAmount: null, maxDayLoss: null })),
    });
    renderApp('/risk?exchange=tinvest');

    expect(await screen.findByText(/Пределы Т-Инвест не заданы/)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Состояние риска Т-Инвест' })).toBeNull();
    await userEvent.click(screen.getByRole('tab', { name: 'Bybit' }));
    expect(await screen.findByRole('region', { name: 'Состояние риска' })).toBeInTheDocument();
  });

  // Scenario «Запрет на вкладке своей биржи».
  it('puts the halt of T-Invest with its button on its tab only, and lifts it on its own address', async () => {
    let state = haltedShares;
    const requests = bothRoutes({
      'GET /api/risk/tinvest/state': () => json(state),
      'POST /api/risk/tinvest/halt/lift': () => {
        state = shareRiskState();
        return new Response(null, { status: 204 });
      },
    });
    renderApp('/risk?exchange=tinvest');

    const banner = await screen.findByRole('region', { name: 'Баннер стоп-крана' });
    expect(banner).toHaveTextContent('Стоп-кран Т-Инвест · 28.11 15:42');
    expect(banner).toHaveTextContent('Убыток за день 5200.00 ₽ при пределе 5000.00');
    await userEvent.click(screen.getByRole('tab', { name: 'Bybit' }));
    expect(screen.queryByRole('region', { name: 'Баннер стоп-крана' })).toBeNull();
    await userEvent.click(screen.getByRole('tab', { name: 'Т-Инвест' }));
    await userEvent.click(
      within(await screen.findByRole('region', { name: 'Баннер стоп-крана' })).getByRole('button', {
        name: 'Снять запрет',
      }),
    );

    await waitFor(() =>
      expect(screen.queryByRole('region', { name: 'Баннер стоп-крана' })).toBeNull(),
    );
    expect(requests.some((request) => request.url.endsWith('/api/risk/tinvest/halt/lift'))).toBe(
      true,
    );
    expect(requests.some((request) => request.url.endsWith('/api/risk/bybit/halt/lift'))).toBe(
      false,
    );
  });

  it('has no halt of T-Invest on the tab «Bybit» when only Bybit is halted', async () => {
    bothRoutes({ 'GET /api/risk/bybit/state': () => json(halted) });
    renderApp('/risk');

    expect(await screen.findByRole('region', { name: 'Баннер стоп-крана' })).toHaveTextContent(
      'Стоп-кран · 28.11 15:42',
    );
    await userEvent.click(screen.getByRole('tab', { name: 'Т-Инвест' }));
    await screen.findByRole('region', { name: 'Состояние риска Т-Инвест' });
    expect(screen.queryByRole('region', { name: 'Баннер стоп-крана' })).toBeNull();
  });

  // Scenario «Правки на другой вкладке».
  it('keeps the edits of the tab «Bybit», marked not saved, after a visit to the tab of T-Invest', async () => {
    const requests = bothRoutes();
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '5');
    await userEvent.click(screen.getByRole('tab', { name: 'Т-Инвест' }));
    expect(await field('Комиссия брокера')).toHaveValue('0.05');
    expect(screen.getByText('Правок нет.', { exact: false })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Bybit' }));

    expect(await field('Плечо')).toHaveValue('5');
    expect(
      screen.getByText('1 несохранённая правка · вход считает по прежним'),
    ).toBeInTheDocument();
    expect(requests.some((request) => request.method === 'PUT')).toBe(false);
  });

  it('keeps the edits of one tab from leaking into the request of the other', async () => {
    const requests = bothRoutes({
      'PUT /api/risk/tinvest/settings': async (request) =>
        json({ ...shareSettings(), ...(await request.json()) }),
    });
    renderApp('/risk');

    await userEvent.clear(await field('Плечо'));
    await userEvent.type(await field('Плечо'), '5');
    await userEvent.click(screen.getByRole('tab', { name: 'Т-Инвест' }));
    await userEvent.clear(await field('Комиссия брокера'));
    await userEvent.type(await field('Комиссия брокера'), '0.1');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    await waitFor(async () =>
      expect(await bodiesOf(requests, 'PUT', '/api/risk/tinvest/settings')).toEqual([
        expect.objectContaining({
          defaultAccountId: 'a9',
          defaultAmount: 10000,
          maxAmount: 20000,
          maxLossPercent: 3,
          maxDayLoss: 5000,
          feePercent: 0.1,
          profitProtection: false,
          profitLevels: [],
        }),
      ]),
    );
    const [body] = (await bodiesOf(requests, 'PUT', '/api/risk/tinvest/settings')) as Record<
      string,
      unknown
    >[];
    expect(body?.leverage).toBeUndefined();
    expect(
      requests.some(
        (request) => request.url.endsWith('/api/risk/bybit/settings') && request.method === 'PUT',
      ),
    ).toBe(false);
  });

  it('tells a refusal of the fee at its field', async () => {
    bothRoutes({
      'PUT /api/risk/tinvest/settings': () =>
        json(
          {
            status: 422,
            errors: [{ code: 'OutOfRange', field: 'feePercent', reason: 'от 0 до 1 %' }],
          },
          422,
        ),
    });
    renderApp('/risk?exchange=tinvest');

    await userEvent.clear(await field('Комиссия брокера'));
    await userEvent.type(await field('Комиссия брокера'), '3');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await field('Комиссия брокера')).toHaveAccessibleDescription('от 0 до 1 %');
  });

  // Scenario «Строка в „Риске“».
  it('says over the tab that the shorts of shares are off on the server while the set can be edited', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ shortsEnabled: false })),
    });
    renderApp('/risk?exchange=tinvest');

    expect(await screen.findByText(/Шорты по акциям выключены на сервере/)).toBeInTheDocument();
    expect(await field('Комиссия брокера')).toBeEnabled();
  });

  it('says that the trading of shares is off on the server', async () => {
    bothRoutes({
      'GET /api/risk/tinvest/state': () => json(shareRiskState({ tradingEnabled: false })),
    });
    renderApp('/risk?exchange=tinvest');

    expect(await screen.findByText(/Торговля по акциям выключена на сервере/)).toBeInTheDocument();
  });

  it('has no line of the switches when both are on', async () => {
    bothRoutes();
    renderApp('/risk?exchange=tinvest');

    await field('Комиссия брокера');
    expect(screen.queryByText(/выключена на сервере/)).toBeNull();
    expect(screen.queryByText(/выключены на сервере/)).toBeNull();
  });
});

// Change take-moex-idea-trades, task 10.1: spec trade-risk «Подсказка ставки комиссии».
describe('the hint of the fee of the broker', () => {
  afterEach(() => vi.unstubAllGlobals());

  const ask = async () => {
    await field('Комиссия брокера');
    await userEvent.click(screen.getByRole('button', { name: 'Спросить у брокера' }));
  };

  // Scenario «Подсказка совпала».
  it('shows the rate of the broker without a mark when it is the saved one', async () => {
    bothRoutes({
      'POST /api/risk/tinvest/fee-probe': () =>
        json({ percent: 0.05, saved: 0.05, differs: false, problem: null }),
    });
    renderApp('/risk?exchange=tinvest');
    await ask();

    const hint = await screen.findByRole('status', { name: 'Подсказка комиссии' });
    expect(hint).toHaveTextContent('по ответу брокера сейчас: 0.05 %');
    expect(hint).not.toHaveTextContent('отличается');
  });

  // Scenario «Подсказка расходится».
  it('marks the rate of the broker that differs and leaves the field and the saved rate as they were', async () => {
    const requests = bothRoutes({
      'POST /api/risk/tinvest/fee-probe': () =>
        json({ percent: 0.3, saved: 0.05, differs: true, problem: null }),
    });
    renderApp('/risk?exchange=tinvest');
    await ask();

    const hint = await screen.findByRole('status', { name: 'Подсказка комиссии' });
    expect(hint).toHaveTextContent('по ответу брокера сейчас: 0.30 %');
    expect(hint).toHaveTextContent('отличается от сохранённой 0.05 %');
    expect(await field('Комиссия брокера')).toHaveValue('0.05');
    expect(requests.some((request) => request.method === 'PUT')).toBe(false);
  });

  // Scenario «Брокер не ответил на подсказку».
  it('shows the problem when the broker did not answer', async () => {
    bothRoutes({
      'POST /api/risk/tinvest/fee-probe': () =>
        json({
          percent: null,
          saved: 0.05,
          differs: false,
          problem: 'брокер не отвечает на запрос комиссии',
        }),
    });
    renderApp('/risk?exchange=tinvest');
    await ask();

    expect(await screen.findByText('брокер не отвечает на запрос комиссии')).toBeInTheDocument();
    expect(await field('Комиссия брокера')).toHaveValue('0.05');
  });
});

// Change take-moex-idea-trades, task 10.4: spec trade-risk «Предел потери Т-Инвест у открытых сделок».
describe('the warning of a new loss limit on the tab of T-Invest', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Предупреждение на вкладке „Т-Инвест“».
  it('says the open trades of shares keep their stops and lists no trades', async () => {
    const requests = bothRoutes({
      'GET /api/trades/settings/loss-limit-preview': () =>
        json([{ symbol: 'SBER', stop: 298, newStop: 299, closes: false, priceKnown: true }]),
    });
    renderApp('/risk?exchange=tinvest');

    await userEvent.clear(await field('Потеря на сделку не больше'));
    await userEvent.type(await field('Потеря на сделку не больше'), '2');

    expect(await screen.findByRole('status', { name: 'Смена предела потери' })).toHaveTextContent(
      'Открытые сделки по акциям сохраняют свои стопы',
    );
    await new Promise((resolve) => setTimeout(resolve, 500));
    expect(screen.queryByText(/Стоп сменится/)).toBeNull();
    expect(screen.queryByText(/Закроются по рынку/)).toBeNull();
    expect(requests.filter((request) => request.url.includes('loss-limit-preview'))).toHaveLength(
      0,
    );
  });

  it('says nothing while the limit is as saved', async () => {
    bothRoutes();
    renderApp('/risk?exchange=tinvest');

    await field('Потеря на сделку не больше');
    expect(screen.queryByRole('status', { name: 'Смена предела потери' })).toBeNull();
  });
});
