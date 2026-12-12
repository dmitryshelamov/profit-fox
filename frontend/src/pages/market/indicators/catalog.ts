import { entryOf, fits, type IndicatorEntry, registry } from './registry';

/**
 * The set of the indicators of the chart of a pair (spec pair-indicators «Набор помнится в браузере», «Предел числа
 * индикаторов», «Шаблоны»): the indicators on, in the order they were put on, one set for every pair, kept in the
 * browser under a key with the number of its form.
 */

/** An indicator on the chart: its id in the registry and the key of this copy of it (`sma`, `sma#2`). */
export interface SetItem {
  readonly key: string;
  readonly id: string;
  /** The parameters changed in the catalog; those not given stand at their defaults. */
  readonly params?: Readonly<Record<string, number>>;
}

/** The most panels under the candles and lines over them. */
export const panelLimit = 8;
export const lineLimit = 10;

/** The number of the form of the record kept in the browser: a record of another form gives the set by default. */
export const setVersion = 1;
export const setKey = 'profit-fox.pair-indicators';

/**
 * The set until it is first changed (spec pair-indicators «Набор помнится в браузере»): the panels of the mockup 34.
 */
const defaultIds = ['volume', 'delta', 'interest', 'liquidations', 'longs'] as const;

export function defaultSet(): SetItem[] {
  return defaultIds.map((id) => ({ key: id, id }));
}

/** The record kept in the browser. */
export function storedSet(set: readonly SetItem[]): { version: number; items: readonly SetItem[] } {
  return { version: setVersion, items: set };
}

/**
 * The set of a record kept in the browser, or `undefined` for one that is broken, of another form, names an unknown
 * indicator or goes over the copies of an indicator or the limits of the panels and the lines.
 */
export function readSet(
  stored: unknown,
  from: readonly IndicatorEntry[] = registry,
): SetItem[] | undefined {
  if (typeof stored !== 'object' || stored === null) {
    return undefined;
  }

  const record = stored as { version?: unknown; items?: unknown };
  if (record.version !== setVersion || !Array.isArray(record.items)) {
    return undefined;
  }

  const items: SetItem[] = [];
  for (const item of record.items as unknown[]) {
    if (typeof item !== 'object' || item === null) {
      return undefined;
    }

    const { key, id, params } = item as { key?: unknown; id?: unknown; params?: unknown };
    const entry = typeof id === 'string' ? entryOf(id, from) : undefined;
    if (
      typeof key !== 'string' ||
      entry === undefined ||
      entry.later !== undefined ||
      items.some((other) => other.key === key)
    ) {
      return undefined;
    }

    if (params !== undefined) {
      // Every parameter one the indicator has, within its bounds (spec «Параметры индикатора»).
      if (
        typeof params !== 'object' ||
        params === null ||
        Object.entries(params).some(([name, value]) => {
          const param = entry.params?.find((candidate) => candidate.name === name);
          return param === undefined || typeof value !== 'number' || !fits(param, value);
        })
      ) {
        return undefined;
      }

      items.push({ key, id: entry.id, params: params as Record<string, number> });
    } else {
      items.push({ key, id: entry.id });
    }
  }

  // A set the catalog could not have made is broken too: more copies of an indicator than it may have, more panels or
  // lines than the limits.
  const overRepeat = items.some(
    (item) =>
      items.filter((other) => other.id === item.id).length > (entryOf(item.id, from)!.repeat ?? 1),
  );
  if (
    overRepeat ||
    countOf(items, 'panel', from) > panelLimit ||
    countOf(items, 'chart', from) > lineLimit
  ) {
    return undefined;
  }

  return items;
}

/** Why an indicator was not added: a limit reached, a copy too many, one that is on already or one of a next piece. */
export type Refusal = 'panels' | 'lines' | 'repeat' | 'on' | 'later' | 'unknown';

const copies = ['', 'одного', 'двух', 'трёх', 'четырёх', 'пяти'];

/** What the catalog says when an indicator was not added. */
export function refusalText(refusal: Refusal, entry: IndicatorEntry): string {
  switch (refusal) {
    case 'panels':
      return 'Панелей под графиком не больше восьми';
    case 'lines':
      return 'Линий поверх свечей не больше десяти';
    case 'repeat':
      return `${entry.name} не больше ${copies[entry.repeat ?? 1] ?? String(entry.repeat)}`;
    case 'on':
      return `${entry.name} уже на графике`;
    case 'later':
    case 'unknown':
      return `${entry.name} пока нельзя добавить`;
  }
}

/** How many indicators of a place stand in the set. */
function countOf(
  set: readonly SetItem[],
  place: 'chart' | 'panel',
  from: readonly IndicatorEntry[],
) {
  // The pictures of the book are not lines (spec pair-indicators «Пункты стакана в каталоге»).
  return set.filter((item) => {
    const entry = entryOf(item.id, from);
    return entry?.place === place && entry.picture !== true;
  }).length;
}

/**
 * The set with the indicator put on at its end, or why it was not: the limits of the panels and of the lines, the copies
 * of an indicator that repeats, and an indicator of a next piece.
 */
export function addIndicator(
  set: readonly SetItem[],
  id: string,
  from: readonly IndicatorEntry[] = registry,
): { readonly set: SetItem[] } | { readonly refused: Refusal } {
  const entry = entryOf(id, from);
  if (entry === undefined) {
    return { refused: 'unknown' };
  }

  if (entry.later !== undefined) {
    return { refused: 'later' };
  }

  const same = set.filter((item) => item.id === id);
  const most = entry.repeat ?? 1;
  if (same.length >= most) {
    return { refused: most === 1 ? 'on' : 'repeat' };
  }

  if (entry.place === 'panel' && countOf(set, 'panel', from) >= panelLimit) {
    return { refused: 'panels' };
  }

  if (
    entry.place === 'chart' &&
    entry.picture !== true &&
    countOf(set, 'chart', from) >= lineLimit
  ) {
    return { refused: 'lines' };
  }

  const taken = new Set(set.map((item) => item.key));
  let copy = 1;
  while (taken.has(copy === 1 ? id : `${id}#${copy}`)) {
    copy += 1;
  }

  return { set: [...set, { key: copy === 1 ? id : `${id}#${copy}`, id }] };
}

/** The set without the indicator of the key. */
export function removeIndicator(set: readonly SetItem[], key: string): SetItem[] {
  return set.filter((item) => item.key !== key);
}

/** The indicators of the set a page draws: a share of MOEX only those it has (spec «Каталог акции»). */
export function shownOn(
  set: readonly SetItem[],
  share: boolean,
  from: readonly IndicatorEntry[] = registry,
): SetItem[] {
  return set.filter((item) => {
    const entry = entryOf(item.id, from);
    return entry !== undefined && entry.later === undefined && (!share || entry.share);
  });
}

/** A template of the catalog: a whole set put in place of the one on, its indicators with their parameters. */
export interface Template {
  readonly id: string;
  readonly name: string;
  readonly items: readonly {
    readonly id: string;
    readonly params?: Readonly<Record<string, number>>;
  }[];
}

const plain = (...ids: string[]) => ids.map((id) => ({ id }));

/** The templates (spec pair-indicators «Шаблоны»). */
export const templates: readonly Template[] = [
  // Change add-pair-order-book (mockup 40): the map of the book first.
  {
    id: 'flow',
    name: 'Поток заявок',
    items: plain('book-map', 'volume', 'delta', 'cvd', 'interest'),
  },
  {
    id: 'hunt',
    name: 'Охота за ликвидациями',
    items: plain('volume', 'interest', 'liquidations', 'longs', 'funding'),
  },
  {
    id: 'ta',
    name: 'Теханализ',
    items: [
      { id: 'sma', params: { period: 50 } },
      { id: 'sma', params: { period: 200 } },
      ...plain('bollinger', 'volume', 'rsi', 'macd'),
    ],
  },
];

/** The set of a template, in place of the whole set: the copies of an indicator keyed one after another. */
export function applyTemplate(id: string): SetItem[] {
  const template = templates.find((item) => item.id === id);
  return (template?.items ?? []).reduce<SetItem[]>((set, item) => {
    const copy = set.filter((other) => other.id === item.id).length + 1;
    const key = copy === 1 ? item.id : `${item.id}#${copy}`;
    return [
      ...set,
      { key, id: item.id, ...(item.params !== undefined ? { params: item.params } : {}) },
    ];
  }, []);
}
