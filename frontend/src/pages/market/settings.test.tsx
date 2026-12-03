import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import type { PumpSettings } from '@/api/market';
import { bodiesOf, fakeApi, type FakeRoute, json } from '@/test/fakeApi';
import { marketList } from '@/test/market';
import { renderApp } from '@/test/renderApp';
import { baseRoutes } from '@/test/routes';

const defaults: PumpSettings = {
  enabled: true,
  risePercent: 30,
  windowHours: 6,
  turnoverUsdt: 600_000,
  pauseHours: 72,
  shownHours: 24,
};

/** The fake API of «Рынок» with settings of the pump kept as the server keeps them; `refuse` answers a save with 422. */
function routes(saved: { current: PumpSettings }, refuse?: FakeRoute) {
  return {
    ...baseRoutes(),
    'GET /api/strategies': () => json([]),
    'GET /api/market/pairs': marketList(3),
    'GET /api/market/pump-settings': () => json(saved.current),
    'PUT /api/market/pump-settings':
      refuse ??
      (async (request: Request) => {
        saved.current = (await request.json()) as PumpSettings;
        return json(saved.current);
      }),
  };
}

const field = (name: string) => screen.getByRole('textbox', { name });

// Change add-pump-events, task 5.2: spec pump-events «Вкладка „Настройки“ в „Рынке“».
describe('the tab «Настройки» of «Рынок»', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Scenario «Вкладка „Пары“ по умолчанию».
  it('opens «Пары» with the table when the address has no tab', async () => {
    fakeApi(routes({ current: defaults }));
    renderApp('/market');

    await screen.findByRole('row', { name: 'P003USDT' });
    expect(screen.getByRole('tab', { name: 'Пары' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: 'Настройки' })).toHaveAttribute(
      'aria-selected',
      'false',
    );
  });

  // Review of add-pump-events, task 9.3: a visit to «Настройки» keeps the page of the table.
  it('comes back from «Настройки» to the page of the table it left', async () => {
    fakeApi({ ...routes({ current: defaults }), 'GET /api/market/pairs': marketList(120) });
    const { history } = renderApp('/market?page=2');
    await screen.findByRole('row', { name: 'P070USDT' });

    await userEvent.click(screen.getByRole('tab', { name: 'Настройки' }));
    await screen.findByRole('form', { name: 'Памп' });
    expect(history.location.search).toContain('tab=settings');
    expect(history.location.search).toContain('page=2');

    await userEvent.click(screen.getByRole('tab', { name: 'Пары' }));

    await waitFor(() => expect(history.location.search).not.toContain('tab='));
    expect(history.location.search).toContain('page=2');
  });

  // Scenario «Вкладка открыта».
  it('shows the saved values in the block «Памп» and puts the tab in the address', async () => {
    fakeApi(routes({ current: { ...defaults, risePercent: 25.5, shownHours: 12 } }));
    const { history } = renderApp('/market');
    await screen.findByRole('row', { name: 'P003USDT' });

    await userEvent.click(screen.getByRole('tab', { name: 'Настройки' }));

    const block = await screen.findByRole('form', { name: 'Памп' });
    await waitFor(() => expect(field('Рост, %')).toHaveValue('25.5'));
    expect(field('Окно, ч')).toHaveValue('6');
    expect(field('Оборот за окно, USDT')).toHaveValue('600 000');
    expect(field('Пауза, ч')).toHaveValue('72');
    expect(field('Срок показа, ч')).toHaveValue('12');
    expect(within(block).getByRole('switch', { name: 'Детектор включён' })).toHaveAttribute(
      'aria-checked',
      'true',
    );
    expect(history.location.search).toContain('tab=settings');
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  // Scenario «Сохранение».
  it('saves a rise of 20, says so and shows 20 after a reload', async () => {
    const saved = { current: defaults };
    fakeApi(routes(saved));
    const first = renderApp('/market?tab=settings');
    await waitFor(() => expect(field('Рост, %')).toHaveValue('30'));

    await userEvent.clear(field('Рост, %'));
    await userEvent.type(field('Рост, %'), '20');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Сохранено');
    first.unmount();
    fakeApi(routes(saved));
    renderApp('/market?tab=settings');
    await waitFor(() => expect(field('Рост, %')).toHaveValue('20'));
  });

  it('sends all six values in one PUT', async () => {
    const requests = fakeApi(routes({ current: defaults }));
    renderApp('/market?tab=settings');
    await waitFor(() => expect(field('Окно, ч')).toHaveValue('6'));

    await userEvent.click(screen.getByRole('switch', { name: 'Детектор включён' }));
    await userEvent.clear(field('Оборот за окно, USDT'));
    await userEvent.type(field('Оборот за окно, USDT'), '300 000');
    await userEvent.clear(field('Пауза, ч'));
    await userEvent.type(field('Пауза, ч'), '48');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    await screen.findByRole('status');
    expect(await bodiesOf(requests, 'PUT', '/api/market/pump-settings')).toEqual([
      {
        enabled: false,
        risePercent: 30,
        windowHours: 6,
        turnoverUsdt: 300_000,
        pauseHours: 48,
        shownHours: 24,
      },
    ]);
  });

  // Scenario «Отказ у поля».
  it('shows the refusal at «Окно, ч» and keeps the values typed in the other fields', async () => {
    const refuse: FakeRoute = () =>
      json(
        {
          errors: [{ code: 'Range', reason: 'целое от 1 до 24 часов', field: 'windowHours' }],
        },
        422,
      );
    fakeApi(routes({ current: defaults }, refuse));
    renderApp('/market?tab=settings');
    await waitFor(() => expect(field('Окно, ч')).toHaveValue('6'));

    await userEvent.clear(field('Рост, %'));
    await userEvent.type(field('Рост, %'), '25');
    await userEvent.clear(field('Окно, ч'));
    await userEvent.type(field('Окно, ч'), '48');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('целое от 1 до 24 часов');
    expect(field('Окно, ч')).toHaveAttribute('aria-invalid', 'true');
    expect(field('Окно, ч')).toHaveValue('48');
    expect(field('Рост, %')).toHaveValue('25');
    expect(field('Рост, %')).toHaveAttribute('aria-invalid', 'false');
  });

  it('refuses a window that is not a whole number without asking the server', async () => {
    const requests = fakeApi(routes({ current: defaults }));
    renderApp('/market?tab=settings');
    await waitFor(() => expect(field('Окно, ч')).toHaveValue('6'));

    await userEvent.clear(field('Окно, ч'));
    await userEvent.type(field('Окно, ч'), '4.5');
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Введите целое число');
    expect(await bodiesOf(requests, 'PUT', '/api/market/pump-settings')).toEqual([]);
  });

  // Scenario «Подсказка о числе событий».
  it('tells how many events the rise gives by the history', async () => {
    fakeApi(routes({ current: defaults }));
    renderApp('/market?tab=settings');

    expect(
      await screen.findByText(
        'Рост: по истории при 30 % — около 2 событий в день на все пары, при 20 % — около 5.',
      ),
    ).toBeInTheDocument();
  });
});
