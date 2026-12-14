import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { Account } from '@/api/accounts';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';
import { riskSettings, riskState } from '@/test/trades';

const main: Account = {
  id: 'a1',
  name: 'Основной',
  exchange: 'bybit',
  uid: 104857321,
  apiKey: 'k3VbQ9xT2mLpA7dRw1',
  brokerAccount: null,
  brokerAccountName: null,
  marginMode: 'ISOLATED_MARGIN',
  tariff: null,
  createdAt: '2026-11-27T11:20:00Z',
};

const ideas: Account = {
  id: 'a2',
  name: 'Суб-счёт идей',
  exchange: 'bybit',
  uid: 104857998,
  apiKey: 'Zt81HcNq0sYeU4oPj6',
  brokerAccount: null,
  brokerAccountName: null,
  marginMode: null,
  tariff: null,
  createdAt: '2026-11-28T03:05:00Z',
};

function routes(accounts: readonly Account[], extra: Record<string, FakeRoute> = {}) {
  return fakeApi({
    ...baseRoutes(),
    'GET /api/accounts': () => json(accounts),
    ...extra,
  });
}

const row = (name: string) => screen.findByRole('row', { name: `Аккаунт ${name}` });

async function openDialog() {
  await userEvent.click(await screen.findByRole('button', { name: '+ Добавить аккаунт' }));
  return within(await screen.findByRole('dialog', { name: 'Новый аккаунт' }));
}

async function fill(dialog: ReturnType<typeof within>, name: string, key: string, secret: string) {
  await userEvent.type(dialog.getByRole('textbox', { name: 'Имя' }), name);
  await userEvent.type(dialog.getByRole('textbox', { name: 'Ключ API' }), key);
  await userEvent.type(dialog.getByLabelText('Секрет'), secret);
}

// Change add-exchange-accounts, tasks 6.2–6.4: spec exchange-accounts «Раздел «Аккаунты»».
describe('the section «Аккаунты»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Пустой раздел».
  it('says an account is needed for the trades of ideas and offers to add one when there is none', async () => {
    routes([]);
    renderApp('/accounts');

    const empty = await screen.findByRole('region', { name: 'Аккаунтов нет' });
    expect(empty).toHaveTextContent('Аккаунт Bybit нужен для сделок по идеям');
    await userEvent.click(within(empty).getByRole('button', { name: '+ Добавить аккаунт' }));
    expect(await screen.findByRole('dialog', { name: 'Новый аккаунт' })).toBeInTheDocument();
  });

  it('lists the accounts with their UID, key, the permissions of the key and when they were added', async () => {
    routes([main, ideas]);
    renderApp('/accounts');

    const first = within(await row('Основной'));
    expect(first.getByText('104857321')).toBeInTheDocument();
    expect(first.getByText('k3VbQ9xT2mLpA7dRw1')).toBeInTheDocument();
    expect(first.getByText('торговля · бессрочные')).toBeInTheDocument();
    // Tests run in UTC+3.
    expect(first.getByText('27.11 14:20')).toBeInTheDocument();
    expect(await row('Суб-счёт идей')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Добавлен, UTC+3' })).toBeInTheDocument();
  });

  it('hides the secret as it is typed and adds the account the server took, closing the dialog', async () => {
    const saved: Account[] = [];
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/accounts': () => json(saved),
      'POST /api/accounts': () => {
        saved.push(main);
        return json(main, 201);
      },
    });
    renderApp('/accounts');
    await userEvent.click(await screen.findByRole('button', { name: '+ Добавить аккаунт' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Новый аккаунт' }));

    expect(dialog.getByLabelText('Секрет')).toHaveAttribute('type', 'password');
    expect(dialog.getByLabelText('Секрет')).toHaveAttribute('autocomplete', 'off');
    await fill(dialog, 'Основной', 'k3VbQ9xT2mLpA7dRw1', 's3cr3t-value');
    await userEvent.click(dialog.getByRole('button', { name: 'Проверить и сохранить' }));

    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'Новый аккаунт' })).not.toBeInTheDocument(),
    );
    expect(await row('Основной')).toBeInTheDocument();
    expect(await bodiesOf(requests, 'POST', '/api/accounts')).toEqual([
      { name: 'Основной', apiKey: 'k3VbQ9xT2mLpA7dRw1', secret: 's3cr3t-value' },
    ]);
  });

  // Scenario «Отказ в диалоге».
  it('keeps the dialog open with the reason under the key and the secret emptied when the key may withdraw', async () => {
    routes([main], {
      'POST /api/accounts': () =>
        json(
          {
            errors: [
              { code: 'WithdrawPermission', reason: 'у ключа есть право вывода', field: 'apiKey' },
            ],
          },
          422,
        ),
    });
    renderApp('/accounts');
    const dialog = await openDialog();
    await fill(dialog, 'Второй', 'XvK3pTq9AbCdEf1234', 's3cr3t-value');

    await userEvent.click(dialog.getByRole('button', { name: 'Проверить и сохранить' }));

    const key = dialog.getByRole('textbox', { name: 'Ключ API' });
    await waitFor(() => expect(key).toHaveAttribute('aria-invalid', 'true'));
    expect(key).toHaveAccessibleDescription('у ключа есть право вывода');
    expect(dialog.getByLabelText('Секрет')).toHaveValue('');
    expect(dialog.getByRole('textbox', { name: 'Имя' })).toHaveValue('Второй');
    expect(screen.getByRole('dialog', { name: 'Новый аккаунт' })).toBeInTheDocument();
  });

  it('names Bybit when Bybit does not take the key, and tells an exchange that did not answer in the dialog', async () => {
    let answer = 0;
    routes([], {
      'POST /api/accounts': () =>
        ++answer === 1
          ? json(
              { errors: [{ code: 'KeyRejected', reason: 'API key is invalid.', field: 'apiKey' }] },
              422,
            )
          : json({ status: 503, detail: 'Bybit не отвечает: попробуйте ещё раз позже.' }, 503),
    });
    renderApp('/accounts');
    const dialog = await openDialog();
    await fill(dialog, 'Основной', 'bad-key', 'secret');

    await userEvent.click(dialog.getByRole('button', { name: 'Проверить и сохранить' }));
    expect(
      await dialog.findByText('Bybit не принял ключ: API key is invalid.'),
    ).toBeInTheDocument();

    await userEvent.type(dialog.getByLabelText('Секрет'), 'secret');
    await userEvent.click(dialog.getByRole('button', { name: 'Проверить и сохранить' }));
    expect(
      await dialog.findByText('Bybit не отвечает: попробуйте ещё раз позже.'),
    ).toBeInTheDocument();
    expect(dialog.getByLabelText('Секрет')).toHaveValue('');
  });

  // Scenario «Идёт проверка».
  it('makes the button of saving wait and say «Проверяем ключ» while Bybit checks the key', async () => {
    let answer: (response: Response) => void = () => undefined;
    routes([], {
      'POST /api/accounts': () => new Promise<Response>((resolve) => (answer = resolve)),
    });
    renderApp('/accounts');
    const dialog = await openDialog();
    await fill(dialog, 'Основной', 'k3VbQ9xT2mLpA7dRw1', 's3cr3t-value');

    await userEvent.click(dialog.getByRole('button', { name: 'Проверить и сохранить' }));

    const waiting = await dialog.findByRole('button', { name: 'Проверяем ключ' });
    expect(waiting).toBeDisabled();
    answer(json(main, 201));
    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'Новый аккаунт' })).not.toBeInTheDocument(),
    );
  });

  // Scenario «Подтверждение удаления».
  it('asks before a removal, naming the account, and removes only after the answer', async () => {
    const requests = routes([main, ideas], {
      'DELETE /api/accounts/a1': () => new Response(null, { status: 204 }),
    });
    renderApp('/accounts');
    await row('Основной');

    await userEvent.click(screen.getByRole('button', { name: 'Действия Основной' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Удалить' }));
    const question = within(
      await screen.findByRole('dialog', { name: 'Удалить аккаунт Основной' }),
    );
    expect(question.getByText(/Удалить аккаунт «Основной»\?/)).toBeInTheDocument();
    await userEvent.click(question.getByRole('button', { name: 'Отмена' }));
    expect(requests.filter((request) => request.method === 'DELETE')).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'Действия Основной' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Удалить' }));
    await userEvent.click(
      within(await screen.findByRole('dialog', { name: 'Удалить аккаунт Основной' })).getByRole(
        'button',
        { name: 'Удалить' },
      ),
    );

    await waitFor(() =>
      expect(screen.queryByRole('row', { name: 'Аккаунт Основной' })).not.toBeInTheDocument(),
    );
    expect(screen.getByRole('row', { name: 'Аккаунт Суб-счёт идей' })).toBeInTheDocument();
    expect(requests.filter((request) => request.method === 'DELETE')).toHaveLength(1);
  });

  it('renames an account and tells a taken name under the field', async () => {
    let answer = 0;
    const requests = routes([main, ideas], {
      'PUT /api/accounts/a1': () =>
        ++answer === 1
          ? json(
              {
                errors: [
                  { code: 'TakenName', reason: 'аккаунт «суб-счёт идей» уже есть', field: 'name' },
                ],
              },
              422,
            )
          : json({ ...main, name: 'Запасной' }),
    });
    renderApp('/accounts');
    await row('Основной');
    await userEvent.click(screen.getByRole('button', { name: 'Действия Основной' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Переименовать' }));
    const dialog = within(
      await screen.findByRole('dialog', { name: 'Переименовать аккаунт Основной' }),
    );
    const field = dialog.getByRole('textbox', { name: 'Новое имя' });

    await userEvent.clear(field);
    await userEvent.type(field, 'суб-счёт идей');
    await userEvent.click(dialog.getByRole('button', { name: 'Переименовать' }));
    expect(await dialog.findByText('аккаунт «суб-счёт идей» уже есть')).toBeInTheDocument();

    await userEvent.clear(field);
    await userEvent.type(field, 'Запасной');
    await userEvent.click(dialog.getByRole('button', { name: 'Переименовать' }));

    expect(await row('Запасной')).toBeInTheDocument();
    expect(await bodiesOf(requests, 'PUT', '/api/accounts/a1')).toEqual([
      { name: 'суб-счёт идей' },
      { name: 'Запасной' },
    ]);
  });

  // Scenario «Баланс в строке».
  it('shows the free USDT with a button to read them again, and a refusal of Bybit in red', async () => {
    let free = 0;
    const requests = routes([main, ideas], {
      'GET /api/accounts/a1/balance': () =>
        json({ free: ++free === 1 ? 1250.4 : 1300, marginMode: 'ISOLATED_MARGIN' }),
      'GET /api/accounts/a2/balance': () =>
        json(
          {
            errors: [{ code: 'KeyRejected', reason: 'срок ключа истёк', field: 'apiKey' }],
          },
          422,
        ),
    });
    renderApp('/accounts');
    const first = within(await row('Основной'));
    const second = within(await row('Суб-счёт идей'));

    await userEvent.click(first.getByRole('button', { name: 'Показать баланс Основной' }));
    expect(await first.findByText('1 250.40')).toBeInTheDocument();
    await userEvent.click(first.getByRole('button', { name: 'Обновить баланс Основной' }));
    expect(await first.findByText('1 300.00')).toBeInTheDocument();

    await userEvent.click(second.getByRole('button', { name: 'Показать баланс Суб-счёт идей' }));
    const refusal = await second.findByRole('alert');
    expect(refusal).toHaveTextContent('Bybit отклоняет ключ: срок ключа истёк');
    expect(refusal).toHaveClass('text-err');
    expect(
      requests.filter((request) => new URL(request.url).pathname.endsWith('/balance')),
    ).toHaveLength(3);
  });

  // Change add-exchange-accounts, task 6.6: spec «Режим маржи аккаунта» — «Режим словами», «Неизвестный режим», «Список не
  // ходит к Bybit».
  it('writes the kept margin mode in words between the permissions and the free money, and «—» for another or none', async () => {
    const requests = routes([
      main,
      { ...ideas, marginMode: 'REGULAR_MARGIN' },
      { ...main, id: 'a3', name: 'Портфель', uid: 3, marginMode: 'PORTFOLIO_MARGIN' },
      { ...main, id: 'a4', name: 'Новый режим', uid: 4, marginMode: 'FUTURE_MARGIN' },
      { ...main, id: 'a5', name: 'Без режима', uid: 5, marginMode: null },
    ]);
    renderApp('/accounts');

    await row('Основной');
    const headers = screen.getAllByRole('columnheader').map((header) => header.textContent);
    expect(headers.indexOf('Режим маржи')).toBe(headers.indexOf('Права ключа') + 1);
    expect(headers.indexOf('Свободно, USDT')).toBe(headers.indexOf('Режим маржи') + 1);
    expect(within(await row('Основной')).getByText('изолированная')).toBeInTheDocument();
    expect(within(await row('Суб-счёт идей')).getByText('кросс')).toBeInTheDocument();
    expect(within(await row('Портфель')).getByText('портфельная')).toBeInTheDocument();
    expect(within(await row('Новый режим')).getByText('—')).toBeInTheDocument();
    expect(within(await row('Без режима')).getByText('—')).toBeInTheDocument();
    expect(
      requests.filter((request) => new URL(request.url).pathname.startsWith('/api/accounts/')),
    ).toEqual([]);
  });

  // Scenario «Режим обновлён по „Показать“».
  it('shows the margin mode read with the balance in place of the kept one', async () => {
    routes([main], {
      'GET /api/accounts/a1/balance': () => json({ free: 10, marginMode: 'REGULAR_MARGIN' }),
    });
    renderApp('/accounts');
    const first = within(await row('Основной'));
    expect(first.getByText('изолированная')).toBeInTheDocument();

    await userEvent.click(first.getByRole('button', { name: 'Показать баланс Основной' }));

    expect(await first.findByText('кросс')).toBeInTheDocument();
    expect(first.queryByText('изолированная')).not.toBeInTheDocument();
    expect(first.getByText('10.00')).toBeInTheDocument();
  });
});

const stocks: Account = {
  id: 't1',
  name: 'Акции',
  exchange: 'tinvest',
  uid: null,
  apiKey: null,
  brokerAccount: '2000123456',
  brokerAccountName: 'Брокерский счёт',
  marginMode: 'MARGIN_ENABLED',
  tariff: null,
  createdAt: '2026-11-29T09:00:00Z',
};

const broker = {
  id: '2000123456',
  name: 'Брокерский счёт',
  kind: 'broker',
  status: 'open',
  access: 'full',
  suitable: true,
  reason: null,
};

const iis = {
  id: '2000654321',
  name: 'ИИС',
  kind: 'iis',
  status: 'open',
  access: 'full',
  suitable: false,
  reason: 'нужен брокерский счёт, это ИИС',
};

async function openTInvest() {
  const dialog = await openDialog();
  await userEvent.click(dialog.getByRole('radio', { name: 'Т-Инвест' }));
  return dialog;
}

async function findAccounts(dialog: ReturnType<typeof within>, token = 't.token-value') {
  await userEvent.type(dialog.getByRole('textbox', { name: 'Имя' }), 'Акции');
  await userEvent.type(dialog.getByLabelText('Токен'), token);
  await userEvent.click(dialog.getByRole('button', { name: 'Найти счета' }));
}

// Change add-tinvest-accounts, tasks 6.1 and 6.2: spec exchange-accounts «Раздел «Аккаунты»», «Аккаунт Т-Инвест в диалоге
// добавления».
describe('the accounts of T-Invest in «Аккаунты»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Строка аккаунта Т-Инвест».
  it('shows the exchange first and the account at the broker in place of the UID and the key', async () => {
    routes([main, stocks]);
    renderApp('/accounts');

    const row = within(await screen.findByRole('row', { name: 'Аккаунт Акции' }));
    const headers = screen.getAllByRole('columnheader').map((header) => header.textContent);
    expect(headers[0]).toBe('Биржа');
    expect(row.getByText('Т-Инвест')).toBeInTheDocument();
    expect(row.getByText('2000123456 · Брокерский счёт')).toBeInTheDocument();
    expect(row.getByText('полный доступ')).toBeInTheDocument();
    expect(row.getByText('включена')).toBeInTheDocument();
    expect(
      within(await screen.findByRole('row', { name: 'Аккаунт Основной' })).getByText('Bybit'),
    ).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Свободно' })).toBeInTheDocument();
  });

  it('writes the margin trading off as «выключена» and an unknown one as «—»', async () => {
    routes([
      { ...stocks, marginMode: 'MARGIN_DISABLED' },
      { ...stocks, id: 't2', name: 'Акции 2', brokerAccount: '2000777777', marginMode: null },
    ]);
    renderApp('/accounts');

    expect(
      within(await screen.findByRole('row', { name: 'Аккаунт Акции' })).getByText('выключена'),
    ).toBeInTheDocument();
    expect(
      within(await screen.findByRole('row', { name: 'Аккаунт Акции 2' })).getByText('—'),
    ).toBeInTheDocument();
  });

  // Scenario «Рубли в строке»; spec «Тариф рядом», «Токен отозван».
  it('shows the free roubles with ₽ and the tariff by «Показать», and a refusal of T-Invest in red', async () => {
    let answer = 0;
    routes([main, stocks], {
      'GET /api/accounts/t1/balance': () =>
        ++answer === 1
          ? json({
              free: 150000.5,
              marginMode: 'MARGIN_ENABLED',
              currency: 'RUB',
              tariff: 'trader',
              tradable: true,
            })
          : json(
              {
                errors: [
                  {
                    code: 'TokenRejected',
                    reason: 'Т-Инвест не принимает токен (код 40003)',
                    field: 'token',
                  },
                ],
              },
              422,
            ),
      'GET /api/accounts/a1/balance': () =>
        json({ free: 1250.4, marginMode: 'ISOLATED_MARGIN', currency: 'USDT', tradable: true }),
    });
    renderApp('/accounts');
    const row = within(await screen.findByRole('row', { name: 'Аккаунт Акции' }));

    await userEvent.click(row.getByRole('button', { name: 'Показать баланс Акции' }));
    expect(await row.findByText('150 000.50 ₽')).toBeInTheDocument();
    expect(row.getByText('полный доступ · trader')).toBeInTheDocument();
    expect(row.getByRole('button', { name: 'Обновить баланс Акции' })).toBeInTheDocument();

    const bybit = within(await screen.findByRole('row', { name: 'Аккаунт Основной' }));
    await userEvent.click(bybit.getByRole('button', { name: 'Показать баланс Основной' }));
    expect(await bybit.findByText('1 250.40 USDT')).toBeInTheDocument();

    await userEvent.click(row.getByRole('button', { name: 'Обновить баланс Акции' }));
    const refusal = await row.findByRole('alert');
    expect(refusal).toHaveTextContent('Т-Инвест не принимает токен (код 40003)');
    expect(refusal).not.toHaveTextContent('Bybit');
    expect(refusal).toHaveClass('text-err');
  });

  // Spec «Доступ стал только чтением».
  it('says in red that the token only reads when «Показать» told so', async () => {
    routes([stocks], {
      'GET /api/accounts/t1/balance': () =>
        json({
          free: 10,
          marginMode: 'MARGIN_ENABLED',
          currency: 'RUB',
          tariff: null,
          tradable: false,
        }),
    });
    renderApp('/accounts');
    const row = within(await screen.findByRole('row', { name: 'Аккаунт Акции' }));

    await userEvent.click(row.getByRole('button', { name: 'Показать баланс Акции' }));

    expect(await row.findByText('только чтение')).toHaveClass('text-err');
    expect(row.getByText('10.00 ₽')).toBeInTheDocument();
  });

  // Spec «Счёт пропал у токена» (third round of the review, finding 4): nothing was read, so no «0 ₽» that looks like a
  // balance — «—» with the reason, and the token is not said to «only read» an account it does not see.
  it('shows «—» with the reason instead of «0 ₽» when the token no longer sees the account', async () => {
    routes([stocks], {
      'GET /api/accounts/t1/balance': () =>
        json({
          free: 0,
          marginMode: 'MARGIN_ENABLED',
          currency: 'RUB',
          tariff: 'trader',
          tradable: false,
          read: false,
          notRead: 'Токен больше не видит счёт 2000123456',
        }),
    });
    renderApp('/accounts');
    const row = within(await screen.findByRole('row', { name: 'Аккаунт Акции' }));

    await userEvent.click(row.getByRole('button', { name: 'Показать баланс Акции' }));

    expect(await row.findByTestId('free-t1')).toHaveTextContent(/^—$/);
    expect(row.getByRole('alert')).toHaveTextContent('Токен больше не видит счёт 2000123456');
    expect(row.getByRole('alert')).toHaveClass('text-err');
    expect(row.queryByText(/₽/)).not.toBeInTheDocument();
    expect(row.getByText('нет доступа к счёту')).toHaveClass('text-err');
    expect(row.queryByText('только чтение')).not.toBeInTheDocument();
    expect(row.getByRole('button', { name: 'Обновить баланс Акции' })).toBeInTheDocument();
  });

  it('shows a nought that was read as «0.00 ₽»', async () => {
    routes([stocks], {
      'GET /api/accounts/t1/balance': () =>
        json({
          free: 0,
          marginMode: 'MARGIN_ENABLED',
          currency: 'RUB',
          tariff: 'trader',
          tradable: true,
          read: true,
        }),
    });
    renderApp('/accounts');
    const row = within(await screen.findByRole('row', { name: 'Аккаунт Акции' }));

    await userEvent.click(row.getByRole('button', { name: 'Показать баланс Акции' }));

    expect(await row.findByText('0.00 ₽')).toBeInTheDocument();
    expect(row.queryByRole('alert')).not.toBeInTheDocument();
    expect(row.getByText('полный доступ · trader')).toBeInTheDocument();
  });

  // Scenario «Выбор счёта».
  it('finds the accounts of the token: the broker one may be chosen, the iis is disabled with its reason', async () => {
    const requests = routes([main], {
      'POST /api/accounts/tinvest/brokers': () =>
        json([broker, iis, { ...broker, id: '2000777777', name: 'Второй' }]),
    });
    renderApp('/accounts');
    const dialog = await openTInvest();

    expect(dialog.getByLabelText('Токен')).toHaveAttribute('type', 'password');
    expect(dialog.queryByRole('textbox', { name: 'Ключ API' })).toBeNull();
    await findAccounts(dialog);

    const list = within(await dialog.findByRole('radiogroup', { name: 'Счета токена' }));
    expect(list.getByRole('radio', { name: 'Счёт 2000123456' })).toBeEnabled();
    expect(list.getByRole('radio', { name: 'Счёт 2000654321' })).toBeDisabled();
    expect(list.getByText('нужен брокерский счёт, это ИИС')).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Сохранить' })).toBeDisabled();
    await userEvent.click(list.getByRole('radio', { name: 'Счёт 2000123456' }));
    expect(dialog.getByRole('button', { name: 'Сохранить' })).toBeEnabled();
    expect(await bodiesOf(requests, 'POST', '/api/accounts/tinvest/brokers')).toEqual([
      { token: 't.token-value' },
    ]);
  });

  // Scenario «Один годный счёт».
  it('chooses the only suitable account at once and saves it with the name and the token', async () => {
    const saved: Account[] = [];
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/accounts': () => json(saved),
      'POST /api/accounts/tinvest/brokers': () => json([broker, iis]),
      'POST /api/accounts/tinvest': () => {
        saved.push(stocks);
        return json(stocks, 201);
      },
    });
    renderApp('/accounts');
    const dialog = await openTInvest();
    await findAccounts(dialog);

    expect(await dialog.findByRole('radio', { name: 'Счёт 2000123456' })).toBeChecked();
    await userEvent.click(dialog.getByRole('button', { name: 'Сохранить' }));

    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'Новый аккаунт' })).not.toBeInTheDocument(),
    );
    expect(await screen.findByRole('row', { name: 'Аккаунт Акции' })).toBeInTheDocument();
    expect(await bodiesOf(requests, 'POST', '/api/accounts/tinvest')).toEqual([
      { name: 'Акции', token: 't.token-value', brokerAccount: '2000123456' },
    ]);
  });

  // Scenario «Токен изменили после поиска».
  it('empties the list of accounts when the token is edited, and saving waits for a new search', async () => {
    routes([], { 'POST /api/accounts/tinvest/brokers': () => json([broker]) });
    renderApp('/accounts');
    const dialog = await openTInvest();
    await findAccounts(dialog);
    expect(await dialog.findByRole('radiogroup', { name: 'Счета токена' })).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Сохранить' })).toBeEnabled();

    await userEvent.type(dialog.getByLabelText('Токен'), 'x');

    expect(dialog.queryByRole('radiogroup', { name: 'Счета токена' })).toBeNull();
    expect(dialog.getByRole('button', { name: 'Сохранить' })).toBeDisabled();
  });

  // Scenario «Отказ в диалоге Т-Инвест».
  it('keeps the dialog open with the reason under the list and the token emptied when the account is taken', async () => {
    routes([stocks], {
      'POST /api/accounts/tinvest/brokers': () => json([broker]),
      'POST /api/accounts/tinvest': () =>
        json(
          {
            errors: [
              {
                code: 'TakenAccount',
                reason: 'этот счёт Т-Инвест уже добавлен под именем «Акции»',
                field: 'brokerAccount',
              },
            ],
          },
          422,
        ),
    });
    renderApp('/accounts');
    const dialog = await openTInvest();
    await findAccounts(dialog);
    await dialog.findByRole('radiogroup', { name: 'Счета токена' });

    await userEvent.click(dialog.getByRole('button', { name: 'Сохранить' }));

    expect(
      await dialog.findByText('этот счёт Т-Инвест уже добавлен под именем «Акции»'),
    ).toBeInTheDocument();
    expect(dialog.getByLabelText('Токен')).toHaveValue('');
    expect(dialog.getByRole('radiogroup', { name: 'Счета токена' })).toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Новый аккаунт' })).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Сохранить' })).toBeDisabled();
  });

  // Spec «Токен не принят».
  it('tells a token T-Invest rejects under the token', async () => {
    routes([], {
      'POST /api/accounts/tinvest/brokers': () =>
        json(
          {
            errors: [
              {
                code: 'TokenRejected',
                reason: 'Т-Инвест не принимает токен (код 40003)',
                field: 'token',
              },
            ],
          },
          422,
        ),
    });
    renderApp('/accounts');
    const dialog = await openTInvest();

    await findAccounts(dialog);

    const token = dialog.getByLabelText('Токен');
    await waitFor(() => expect(token).toHaveAttribute('aria-invalid', 'true'));
    expect(token).toHaveAccessibleDescription('Т-Инвест не принимает токен (код 40003)');
  });
});

// Change add-tinvest-accounts, second round of the review, finding 6: the entry dialog and «Риск» read the accounts of Bybit
// under their own key; a removal or a new name in «Аккаунты» renews that list too, so a removed account is never offered.
describe('the accounts of Bybit read elsewhere after a change in «Аккаунты»', () => {
  afterEach(() => vi.unstubAllGlobals());

  async function offered() {
    const choice = await screen.findByLabelText('Аккаунт по умолчанию');
    return within(choice)
      .getAllByRole('option')
      .map((option) => option.textContent);
  }

  it('offers neither a removed account nor an old name, even before the list is read again', async () => {
    let accounts: Account[] = [main, ideas];
    let held = false;
    const requests = fakeApi({
      ...baseRoutes(),
      'GET /api/accounts': (request) =>
        held && new URL(request.url).searchParams.get('exchange') === 'bybit'
          ? new Promise<Response>(() => {})
          : json(accounts),
      'DELETE /api/accounts/a1': () => {
        accounts = [ideas];
        return new Response(null, { status: 204 });
      },
      'PUT /api/accounts/a2': () => {
        accounts = [{ ...ideas, name: 'Запасной' }];
        return json(accounts[0]);
      },
      'GET /api/risk/bybit/state': () => json(riskState()),
      'GET /api/risk/bybit/settings': () => json(riskSettings()),
    });
    const { history } = renderApp('/risk');
    await waitFor(async () => expect(await offered()).toContain('Основной'));

    history.push('/accounts');
    await row('Основной');
    await userEvent.click(screen.getByRole('button', { name: 'Действия Основной' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Удалить' }));
    await userEvent.click(
      within(await screen.findByRole('dialog', { name: 'Удалить аккаунт Основной' })).getByRole(
        'button',
        { name: 'Удалить' },
      ),
    );
    await waitFor(() =>
      expect(screen.queryByRole('row', { name: 'Аккаунт Основной' })).not.toBeInTheDocument(),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Действия Суб-счёт идей' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Переименовать' }));
    const dialog = within(
      await screen.findByRole('dialog', { name: 'Переименовать аккаунт Суб-счёт идей' }),
    );
    await userEvent.clear(dialog.getByRole('textbox', { name: 'Новое имя' }));
    await userEvent.type(dialog.getByRole('textbox', { name: 'Новое имя' }), 'Запасной');
    await userEvent.click(dialog.getByRole('button', { name: 'Переименовать' }));
    await row('Запасной');

    // The list of Bybit is not answered any more: what «Риск» offers is what the change left in the cache.
    held = true;
    history.push('/risk');
    const options = await offered();
    expect(options).not.toContain('Основной');
    expect(options).not.toContain('Суб-счёт идей');
    expect(options).toContain('Запасной');
    expect(
      requests.filter(
        (request) =>
          request.method === 'GET' && new URL(request.url).searchParams.get('exchange') === 'bybit',
      ).length,
    ).toBeGreaterThan(1);
  });
});
