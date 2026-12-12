import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';

import { defaultSet, type SetItem } from './catalog';
import { Catalog } from './IndicatorCatalog';
import { type IndicatorEntry, registry } from './registry';

const on = (...ids: string[]): SetItem[] => ids.map((id) => ({ key: id, id }));

/** The catalog over a set kept here, as the page keeps it: what it was last changed to is in `sets`. */
function open({
  set = defaultSet(),
  share = false,
  from = registry,
}: { set?: SetItem[]; share?: boolean; from?: readonly IndicatorEntry[] } = {}) {
  const sets: (readonly SetItem[])[] = [];
  let closed = 0;
  function Page() {
    const [current, setCurrent] = useState<readonly SetItem[]>(set);
    return (
      <Catalog
        set={current}
        share={share}
        from={from}
        onChange={(next) => {
          sets.push(next);
          setCurrent(next);
        }}
        onClose={() => (closed += 1)}
      />
    );
  }

  render(<Page />);
  return { sets, closed: () => closed };
}

const dialog = () => screen.getByRole('dialog', { name: 'Индикаторы' });
const item = (name: string) => within(dialog()).getByRole('listitem', { name });
const names = () =>
  within(screen.getByRole('list', { name: 'Пункты каталога' }))
    .getAllByRole('listitem')
    .map((row) => row.getAttribute('aria-label'));
const template = (name: string) =>
  userEvent.click(
    within(screen.getByRole('region', { name: 'Шаблоны' })).getByRole('button', {
      name: new RegExp(`^${name}`),
    }),
  );
const group = (name: RegExp) =>
  userEvent.click(
    within(screen.getByRole('navigation', { name: 'Группы каталога' })).getByRole('button', {
      name,
    }),
  );

// Change redesign-pair-page, task 2.6: spec pair-indicators «Окно каталога».
describe('the window of the catalog of indicators', () => {
  it('has the search, the groups and the items with their place and state', () => {
    open();

    expect(
      within(dialog()).getByRole('searchbox', { name: 'Поиск по названию' }),
    ).toBeInTheDocument();
    expect(
      within(screen.getByRole('navigation', { name: 'Группы каталога' }))
        .getAllByRole('button')
        .map((button) => button.textContent?.replace(/\d+$/, '')),
    ).toEqual([
      'Все',
      'Шаблоны',
      'На графике',
      'Поток заявок',
      'Открытый интерес',
      'Фандинг',
      'Лонги / шорты',
      'Ликвидации',
      'Технические',
      'Тепловые карты',
    ]);
    expect(item('Объём')).toHaveTextContent('панель');
    expect(item('Объём')).toHaveTextContent('включён');
    expect(within(item('CVD')).getByRole('button', { name: 'Добавить' })).toBeInTheDocument();
  });

  // Change redesign-pair-page, task 11.9: spec pair-indicators «Изменение OI», mockup 40.
  it('has «OI», «Изменение OI» and «OI свечами» in the group «Открытый интерес», each a panel', async () => {
    open();

    await userEvent.click(
      within(screen.getByRole('navigation', { name: 'Группы каталога' })).getByRole('button', {
        name: /^Открытый интерес/,
      }),
    );

    // «Max Pain» of the piece of the model stands after them, off.
    expect(names()).toEqual(['OI', 'Изменение OI', 'OI свечами', 'Max Pain']);
    expect(item('Изменение OI')).toHaveTextContent('панель');
  });

  // Scenario «Добавить панель».
  it('puts «CVD» on by «Добавить» and stays open', async () => {
    const { sets, closed } = open();

    await userEvent.click(within(item('CVD')).getByRole('button', { name: 'Добавить' }));

    expect(sets.at(-1)!.map((indicator) => indicator.id)).toEqual([
      'volume',
      'delta',
      'interest',
      'liquidations',
      'longs',
      'cvd',
    ]);
    expect(item('CVD')).toHaveTextContent('включён');
    expect(dialog()).toBeInTheDocument();
    expect(closed()).toBe(0);
  });

  // Scenario «Поиск» names RSI and Stoch RSI: they come with the technical indicators (task 3.6).
  // Scenario «Поиск».
  it('leaves «RSI» and «Stoch RSI» for the search «rsi»', async () => {
    open();

    await userEvent.type(within(dialog()).getByRole('searchbox'), 'rsi');

    expect(names()).toEqual(['RSI', 'Stoch RSI']);
  });

  it('leaves the items whose name has the text searched, whatever its case', async () => {
    open();

    await userEvent.type(within(dialog()).getByRole('searchbox'), 'фанд');

    // Change redesign-pair-page, task 7.5: «Прогнозная ставка фандинга» has the text too.
    expect(names()).toEqual(['Фандинг, выплаты', 'Прогнозная ставка фандинга']);
  });

  // Scenario «Убрать индикатор».
  it('takes «Фандинг, выплаты» off by its button', async () => {
    const { sets } = open({ set: on('volume', 'funding') });

    await userEvent.click(
      within(item('Фандинг, выплаты')).getByRole('button', { name: 'Убрать «Фандинг, выплаты»' }),
    );

    expect(sets.at(-1)).toEqual(on('volume'));
    expect(
      within(item('Фандинг, выплаты')).getByRole('button', { name: 'Добавить' }),
    ).toBeInTheDocument();
  });

  it('closes by its cross', async () => {
    const { closed } = open();

    await userEvent.click(within(dialog()).getByRole('button', { name: 'Закрыть' }));

    expect(closed()).toBe(1);
  });
});

// Change redesign-pair-page, task 2.6: spec pair-indicators «Группы каталога».
describe('the groups of the catalog', () => {
  // Scenario «Группа «Поток заявок»».
  // Change add-pair-order-book (MODIFIED): the walls and the four panels of the book after «CVD».
  it('lists «Объём», «Покупки − продажи», «CVD», the walls and the panels of the book, then the items of the next pieces, in «Поток заявок»', async () => {
    open();

    await group(/^Поток заявок/);

    expect(names()).toEqual([
      'Объём',
      'Покупки − продажи',
      'CVD',
      'Стены стакана',
      'Глубина стакана',
      'Перевес стакана',
      'Спред',
      'Проскальзывание 1000 $',
      'Крупные сделки',
      'Footprint',
      'VPVR',
    ]);
  });

  // Scenario «На графике».
  it('lists only the items drawn over the candles in «На графике»', async () => {
    open();

    await group(/^На графике/);

    expect(names()).toEqual(
      registry.filter((entry) => entry.place === 'chart').map((entry) => entry.name),
    );
    names().forEach((name) => expect(item(name!)).toHaveTextContent('график'));
  });

  it('counts the items of every group', () => {
    open();

    expect(
      within(screen.getByRole('navigation', { name: 'Группы каталога' })).getByRole('button', {
        name: /^Поток заявок/,
      }),
      // Change add-pair-order-book: the four panels of the book.
    ).toHaveTextContent('11');
  });
});

// Change redesign-pair-page, task 2.6: spec pair-indicators «Предел числа индикаторов».
describe('the limits of the catalog', () => {
  // Scenario «Девятая панель» with nine panels of a registry of the test: «ATR» comes with the technical ones (task 3.4).
  it('does not put a ninth panel on and says that there are no more than eight', async () => {
    const from: IndicatorEntry[] = Array.from({ length: 9 }, (_, index) => ({
      id: `p${index + 1}`,
      name: `Панель ${index + 1}`,
      group: 'technical',
      place: 'panel',
      share: true,
    }));
    const { sets } = open({ set: on('p1', 'p2', 'p3', 'p4', 'p5', 'p6', 'p7', 'p8'), from });

    await userEvent.click(within(item('Панель 9')).getByRole('button', { name: 'Добавить' }));

    expect(sets).toEqual([]);
    expect(within(dialog()).getByRole('status')).toHaveTextContent(
      'Панелей под графиком не больше восьми',
    );
  });

  // Scenario «Девятая панель».
  it('does not put «ATR» on as the ninth panel and says that there are no more than eight', async () => {
    const { sets } = open({
      set: on('volume', 'delta', 'cvd', 'interest', 'funding', 'rsi', 'macd', 'obv'),
    });

    await userEvent.click(within(item('ATR')).getByRole('button', { name: 'Добавить' }));

    expect(sets).toEqual([]);
    expect(within(dialog()).getByRole('status')).toHaveTextContent(
      'Панелей под графиком не больше восьми',
    );
  });
});

// Change redesign-pair-page, task 2.6: spec pair-indicators «Шаблоны».
describe('the templates of the catalog', () => {
  // Scenario «Применить шаблон» with the panels there are now: «ATR» comes with the technical ones (task 3.4).
  it('puts the set of «Поток заявок» in place of the set on', async () => {
    const { sets } = open({ set: on('volume', 'funding') });

    await template('Поток заявок');

    // Change add-pair-order-book (MODIFIED «Шаблоны»): the map of the book with the panels.
    expect(sets.at(-1)).toEqual(on('book-map', 'volume', 'delta', 'cvd', 'interest'));
  });

  // Scenario «Применить шаблон».
  it('puts «Поток заявок» in place of «Объём» and «ATR»', async () => {
    const { sets } = open({ set: on('volume', 'atr') });

    await template('Поток заявок');

    // Change add-pair-order-book (MODIFIED «Шаблоны»): the map of the book with the panels.
    expect(sets.at(-1)).toEqual(on('book-map', 'volume', 'delta', 'cvd', 'interest'));
  });

  // Scenario «Шаблон на акции».
  it('shows only «Объём» on of «Охота за ликвидациями» on a share', async () => {
    open({ share: true });

    await template('Охота за ликвидациями');
    await group(/^Поток заявок/);

    expect(item('Объём')).toHaveTextContent('включён');
    expect(names()).toEqual(['Объём']);
  });
});

// Change redesign-pair-page, task 2.6: spec pair-indicators «Пункты следующих кусков».
describe('the items of the next pieces in the catalog', () => {
  // Defect 10 of the stand: a long name is seen whole, on a second line, not cut.
  it('shows the whole name of «Прогнозная ставка фандинга»', () => {
    open();

    const name = within(item('Прогнозная ставка фандинга')).getByText('Прогнозная ставка фандинга');
    expect(name).not.toHaveClass('truncate');
    expect(name).toHaveClass('break-words');
  });

  // Change add-pair-order-book, scenario «Карта стакана» (MODIFIED «Пункты следующих кусков»).
  it('offers «Карта стакана» with «Добавить», and nothing in the catalog waits for the book', async () => {
    open();

    await group(/^Тепловые карты/);

    expect(
      within(item('Карта стакана')).getByRole('button', { name: 'Добавить' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Индикаторы' })).not.toHaveTextContent(
      'после стакана',
    );
  });

  // Scenario «Карта ликвидаций».
  it('shows «Карта ликвидаций» with «после модели» and without «Добавить» in «Тепловые карты»', async () => {
    open();

    await group(/^Тепловые карты/);

    expect(item('Карта ликвидаций')).toHaveTextContent('после модели');
    expect(within(item('Карта ликвидаций')).queryByRole('button')).toBeNull();
  });
});

// Change redesign-pair-page, task 2.6: spec pair-indicators «Каталог акции».
describe('the catalog of a share', () => {
  it('offers «Объём» and none of the buys, the open interest, the funding, the liquidations and the longs', () => {
    open({ share: true, set: on('volume', 'interest') });

    // The volume and the technical indicators (task 3.4).
    expect(names()).toEqual([
      'Объём',
      ...registry.filter((entry) => entry.group === 'technical').map((entry) => entry.name),
    ]);
    expect(
      within(screen.getByRole('navigation', { name: 'Группы каталога' }))
        .getAllByRole('button')
        .map((button) => button.textContent?.replace(/\d+$/, '')),
    ).toEqual(['Все', 'Шаблоны', 'На графике', 'Поток заявок', 'Технические']);
  });
});

// Change redesign-pair-page, task 3.5: spec pair-indicators «Параметры индикатора», «Технические индикаторы поверх
// свечей».
describe('the parameters of the indicators in the catalog', () => {
  const field = (title: string, label = 'Период') =>
    within(within(dialog()).getByRole('group', { name: title })).getByRole('spinbutton', {
      name: label,
    });
  const enter = async (input: HTMLElement, value: string) => {
    await userEvent.clear(input);
    await userEvent.type(input, `${value}{Enter}`);
  };

  // Scenario «Период RSI» in the catalog.
  it('changes the period of RSI from 14 to 7', async () => {
    const { sets } = open({ set: on('volume', 'rsi') });

    await enter(field('RSI 14'), '7');

    expect(sets.at(-1)).toEqual([
      { key: 'volume', id: 'volume' },
      { key: 'rsi', id: 'rsi', params: { period: 7 } },
    ]);
    expect(field('RSI 7')).toHaveValue(7);
  });

  // Scenario «Период вне границ».
  it('keeps the period of SMA when 1000 is given, and says at the field that it is from 2 to 500', async () => {
    const { sets } = open({ set: on('sma') });

    await enter(field('SMA 20'), '1000');

    expect(sets).toEqual([]);
    const group = within(dialog()).getByRole('group', { name: 'SMA 20' });
    expect(within(group).getByRole('alert')).toHaveTextContent('Период — целое число от 2 до 500');
    expect(field('SMA 20')).toHaveAttribute('aria-invalid', 'true');
  });

  it('keeps a period that is not a whole number', async () => {
    const { sets } = open({ set: on('sma') });

    await enter(field('SMA 20'), '20.5');

    expect(sets).toEqual([]);
  });

  it('takes a share of a parameter within its bounds', async () => {
    const { sets } = open({ set: on('sar') });

    await enter(field('Parabolic SAR 0.02 0.2', 'Шаг'), '0.03');

    expect(sets.at(-1)).toEqual([{ key: 'sar', id: 'sar', params: { step: 0.03, most: 0.2 } }]);
  });

  // Scenario «Две средние».
  it('adds SMA with the period 50 and another with the period 200', async () => {
    const { sets } = open({ set: [] });

    await userEvent.click(within(item('SMA')).getByRole('button', { name: 'Добавить' }));
    await enter(field('SMA 20'), '50');
    await userEvent.click(within(item('SMA')).getByRole('button', { name: 'Добавить' }));
    await enter(field('SMA 20'), '200');

    expect(sets.at(-1)).toEqual([
      { key: 'sma', id: 'sma', params: { period: 50 } },
      { key: 'sma#2', id: 'sma', params: { period: 200 } },
    ]);
  });

  // Scenario «Четвёртая SMA».
  it('does not add a fourth SMA and says that there are no more than three', async () => {
    const { sets } = open({
      set: [
        { key: 'sma', id: 'sma', params: { period: 20 } },
        { key: 'sma#2', id: 'sma', params: { period: 50 } },
        { key: 'sma#3', id: 'sma', params: { period: 200 } },
      ],
    });

    await userEvent.click(within(item('SMA')).getByRole('button', { name: 'Добавить' }));

    expect(sets).toEqual([]);
    expect(within(dialog()).getByRole('status')).toHaveTextContent('SMA не больше трёх');
  });

  it('takes one copy of SMA off by its own button', async () => {
    const { sets } = open({
      set: [
        { key: 'sma', id: 'sma', params: { period: 50 } },
        { key: 'sma#2', id: 'sma', params: { period: 200 } },
      ],
    });

    await userEvent.click(within(dialog()).getByRole('button', { name: 'Убрать «SMA 50»' }));

    expect(sets.at(-1)).toEqual([{ key: 'sma#2', id: 'sma', params: { period: 200 } }]);
  });
});
