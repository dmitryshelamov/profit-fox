import {
  addIndicator,
  applyTemplate,
  defaultSet,
  lineLimit,
  panelLimit,
  readSet,
  refusalText,
  removeIndicator,
  type SetItem,
  shownOn,
  storedSet,
  templates,
} from './catalog';
import { type IndicatorEntry, laterWords, registry } from './registry';

const ids = (set: readonly SetItem[]) => set.map((item) => item.id);

/** A registry of the tests: `count` entries of a place, `p1`…, or `c1`…, all of a pair and a share. */
function entries(place: 'panel' | 'chart', count: number, repeat?: number): IndicatorEntry[] {
  return Array.from({ length: count }, (_, index) => ({
    id: `${place === 'panel' ? 'p' : 'c'}${index + 1}`,
    name: `${place} ${index + 1}`,
    group: 'technical',
    place,
    share: true,
    ...(repeat !== undefined ? { repeat } : {}),
  }));
}

/** Adds the indicators one after another, each to the set the one before left. */
function addAll(
  set: readonly SetItem[],
  added: readonly string[],
  from: readonly IndicatorEntry[],
) {
  return added.reduce<readonly SetItem[]>((current, id) => {
    const result = addIndicator(current, id, from);
    if (!('set' in result)) {
      throw new Error(`«${id}» was not added: ${result.refused}.`);
    }

    return result.set;
  }, set);
}

// Change redesign-pair-page, task 2.1: spec pair-indicators «Предел числа индикаторов».
describe('the limits of the set of indicators', () => {
  // Scenario «Девятая панель» on the set itself: the catalog of the page has fewer panels until the technical ones come.
  it('adds eight panels and refuses the ninth, saying the limit', () => {
    const from = entries('panel', 9);
    const eight = addAll([], ['p1', 'p2', 'p3', 'p4', 'p5', 'p6', 'p7', 'p8'], from);

    const ninth = addIndicator(eight, 'p9', from);

    expect(panelLimit).toBe(8);
    expect(ninth).toEqual({ refused: 'panels' });
    expect(refusalText('panels', from[8]!)).toBe('Панелей под графиком не больше восьми');
  });

  it('adds ten lines over the candles and refuses the eleventh', () => {
    const from = entries('chart', 11);
    const ten = addAll(
      [],
      from.slice(0, 10).map((entry) => entry.id),
      from,
    );

    expect(lineLimit).toBe(10);
    expect(addIndicator(ten, 'c11', from)).toEqual({ refused: 'lines' });
    expect(refusalText('lines', from[10]!)).toBe('Линий поверх свечей не больше десяти');
  });

  it('adds an indicator that repeats up to its count and refuses one more', () => {
    const from = entries('chart', 1, 3);
    const three = addAll([], ['c1', 'c1', 'c1'], from);

    expect(three.map((item) => item.key)).toEqual(['c1', 'c1#2', 'c1#3']);
    expect(addIndicator(three, 'c1', from)).toEqual({ refused: 'repeat' });
    expect(refusalText('repeat', from[0]!)).toBe('chart 1 не больше трёх');
  });

  it('does not add an indicator that is on and does not repeat', () => {
    expect(addIndicator(defaultSet(), 'volume')).toEqual({ refused: 'on' });
  });
});

// Change redesign-pair-page, task 2.1: spec pair-indicators «Набор помнится в браузере».
describe('the set of indicators kept in the browser', () => {
  // Scenario «Первый вход»: «Ликвидации» and «Лонги, аккаунты» with their panels (tasks 5.7, 6.6).
  it('starts with «Объём», «Покупки − продажи», «OI», «Ликвидации» and «Лонги, аккаунты»', () => {
    expect(ids(defaultSet())).toEqual(['volume', 'delta', 'interest', 'liquidations', 'longs']);
  });

  it('keeps the set with the number of its form and reads it back', () => {
    const set = addAll(defaultSet(), ['cvd'], registry);

    expect(storedSet(set)).toEqual({ version: 1, items: set });
    expect(readSet(storedSet(set))).toEqual(set);
  });

  // Scenario «Испорченная запись».
  it('reads nothing from a record that is broken, of another form or names an unknown indicator', () => {
    expect(readSet('not a set')).toBeUndefined();
    expect(readSet(null)).toBeUndefined();
    expect(readSet({ version: 0, items: [{ key: 'volume', id: 'volume' }] })).toBeUndefined();
    expect(readSet({ version: 1, items: [{ key: 'x', id: 'no-such-indicator' }] })).toBeUndefined();
    expect(readSet({ version: 1, items: [{ key: 'volume' }] })).toBeUndefined();
    expect(readSet({ version: 1, items: 'volume' })).toBeUndefined();
  });

  it('reads nothing from a record with «Объём» twice', () => {
    expect(
      readSet({
        version: 1,
        items: [
          { key: 'volume', id: 'volume' },
          { key: 'volume#2', id: 'volume' },
        ],
      }),
    ).toBeUndefined();
  });

  it('reads nothing from a record with more copies of an indicator than it may have', () => {
    const from = entries('chart', 1, 3);
    const items = ['c1', 'c1#2', 'c1#3', 'c1#4'].map((key) => ({ key, id: 'c1' }));

    expect(readSet({ version: 1, items: items.slice(0, 3) }, from)).toHaveLength(3);
    expect(readSet({ version: 1, items }, from)).toBeUndefined();
  });

  it('reads nothing from a record with nine panels', () => {
    const from = entries('panel', 9);
    const items = from.map((entry) => ({ key: entry.id, id: entry.id }));

    expect(readSet({ version: 1, items: items.slice(0, 8) }, from)).toHaveLength(8);
    expect(readSet({ version: 1, items }, from)).toBeUndefined();
  });

  it('reads nothing from a record with eleven lines', () => {
    const from = entries('chart', 11);
    const items = from.map((entry) => ({ key: entry.id, id: entry.id }));

    expect(readSet({ version: 1, items: items.slice(0, 10) }, from)).toHaveLength(10);
    expect(readSet({ version: 1, items }, from)).toBeUndefined();
  });

  // Change redesign-pair-page, task 3.5: spec pair-indicators «Параметры индикатора».
  it('reads the parameters within their bounds, and nothing from a record with one outside them or unknown', () => {
    const sma = (params: Record<string, number>) => ({
      version: 1,
      items: [{ key: 'sma', id: 'sma', params }],
    });

    expect(readSet(sma({ period: 50 }))).toEqual([
      { key: 'sma', id: 'sma', params: { period: 50 } },
    ]);
    expect(readSet(sma({ period: 1000 }))).toBeUndefined();
    expect(readSet(sma({ period: 1 }))).toBeUndefined();
    expect(readSet(sma({ period: 20.5 }))).toBeUndefined();
    expect(readSet(sma({ length: 20 }))).toBeUndefined();
    expect(
      readSet({
        version: 1,
        items: [{ key: 'sar', id: 'sar', params: { step: 0.03, most: 0.3 } }],
      }),
    ).toHaveLength(1);
  });

  // Scenario «Четвёртая SMA».
  it('adds SMA three times and refuses the fourth, saying that there are no more than three', () => {
    const three = addAll([], ['sma', 'sma', 'sma'], registry);

    expect(addIndicator(three, 'sma')).toEqual({ refused: 'repeat' });
    expect(
      refusalText(
        'repeat',
        registry.find((entry) => entry.id === 'sma')!,
      ),
    ).toBe('SMA не больше трёх');
  });

  it('keeps the order in which the indicators were put on, and takes one off by its key', () => {
    const set = addAll(defaultSet(), ['funding', 'cvd'], registry);

    expect(ids(set)).toEqual([
      'volume',
      'delta',
      'interest',
      'liquidations',
      'longs',
      'funding',
      'cvd',
    ]);
    expect(ids(removeIndicator(set, 'delta'))).toEqual([
      'volume',
      'interest',
      'liquidations',
      'longs',
      'funding',
      'cvd',
    ]);
    expect(ids(addAll(removeIndicator(set, 'delta'), ['delta'], registry))).toEqual([
      'volume',
      'interest',
      'liquidations',
      'longs',
      'funding',
      'cvd',
      'delta',
    ]);
  });
});

// Change redesign-pair-page, task 2.1: spec pair-indicators «Шаблоны».
describe('the templates of the catalog', () => {
  // Scenario «Применить шаблон», with the panels of this group: a template takes the place of the whole set.
  // Change add-pair-order-book (MODIFIED «Шаблоны»): the map of the book first, as on mockup 40.
  it('puts «Карта стакана», «Объём», «Покупки − продажи», «CVD» and «OI» in place of the set by «Поток заявок»', () => {
    const set = addAll(defaultSet(), ['funding'], registry);

    expect(ids(applyTemplate('flow'))).toEqual(['book-map', 'volume', 'delta', 'cvd', 'interest']);
    expect(ids(set)).toContain('funding');
    expect(templates.map((template) => template.name)).toContain('Поток заявок');
  });

  // Change redesign-pair-page, task 3.6.
  it('puts SMA 50, SMA 200, Bollinger, «Объём», RSI and MACD in place of the set by «Теханализ»', () => {
    expect(applyTemplate('ta')).toEqual([
      { key: 'sma', id: 'sma', params: { period: 50 } },
      { key: 'sma#2', id: 'sma', params: { period: 200 } },
      { key: 'bollinger', id: 'bollinger' },
      { key: 'volume', id: 'volume' },
      { key: 'rsi', id: 'rsi' },
      { key: 'macd', id: 'macd' },
    ]);
    expect(templates.map((template) => template.name)).toEqual([
      'Поток заявок',
      'Охота за ликвидациями',
      'Теханализ',
    ]);
    expect(readSet(storedSet(applyTemplate('ta')))).toEqual(applyTemplate('ta'));
  });

  // Spec «Шаблоны»: «Охота за ликвидациями» with the panel «Ликвидации» (task 5.7).
  it('puts «Объём», «OI», «Ликвидации», «Лонги, аккаунты» and «Фандинг, выплаты» in place of the set by «Охота за ликвидациями»', () => {
    expect(ids(applyTemplate('hunt'))).toEqual([
      'volume',
      'interest',
      'liquidations',
      'longs',
      'funding',
    ]);
  });

  // Scenario «Шаблон на акции».
  it('shows only «Объём» of «Охота за ликвидациями» on a share', () => {
    const hunt = applyTemplate('hunt');

    expect(ids(shownOn(hunt, true))).toEqual(['volume']);
  });
});

// Change redesign-pair-page, task 2.1: spec pair-indicators «Каталог акции».
describe('the set of a pair on a share', () => {
  // Scenario «Набор пары на акции», with the panels of this group: RSI comes with the technical indicators (task 3.4).
  it('draws on a share only the indicators a share has', () => {
    const set = addAll([], ['volume', 'interest', 'funding'], registry);

    expect(ids(shownOn(set, true))).toEqual(['volume']);
    expect(ids(shownOn(set, false))).toEqual(['volume', 'interest', 'funding']);
  });
});

// Change redesign-pair-page, task 2.1: spec pair-indicators «Пункты следующих кусков».
describe('the indicators of the next pieces', () => {
  it('lists the indicators of the trades and the model, each with the words of when it comes', () => {
    const later = registry.filter((entry) => entry.later !== undefined);

    expect(later.map((entry) => [entry.name, laterWords[entry.later!]])).toEqual([
      // Change add-pair-order-book: «Стены стакана» and «Карта стакана» are on the chart, no more items of a next piece.
      ['Крупные сделки', 'после сделок'],
      ['Footprint', 'после сделок'],
      ['VPVR', 'после сделок'],
      ['Карта ликвидаций', 'после модели'],
      ['Max Pain', 'после модели'],
      ['Чистые позиции', 'после модели'],
    ]);
  });

  it('does not add one of them', () => {
    expect(addIndicator(defaultSet(), 'liquidation-map')).toEqual({ refused: 'later' });
  });
});
