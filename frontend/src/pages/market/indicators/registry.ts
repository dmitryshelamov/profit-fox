/**
 * The registry of the indicators of the chart of a pair (change redesign-pair-page, design.md, decision 7): one record
 * per indicator — its group, its place, whether a share of MOEX has it, and for an indicator of a next piece of the
 * release the words of when it comes. The catalog, the set by default, the templates, the limits and the chart read it.
 * The next pieces add records and take the mark «после…» off.
 */

/** The groups of the catalog (spec pair-indicators «Группы каталога»), in their order. */
export type IndicatorGroup =
  'flow' | 'interest' | 'funding' | 'longShort' | 'liquidations' | 'technical' | 'heatmaps';

export const groups: readonly { readonly id: IndicatorGroup; readonly name: string }[] = [
  { id: 'flow', name: 'Поток заявок' },
  { id: 'interest', name: 'Открытый интерес' },
  { id: 'funding', name: 'Фандинг' },
  { id: 'longShort', name: 'Лонги / шорты' },
  { id: 'liquidations', name: 'Ликвидации' },
  { id: 'technical', name: 'Технические' },
  { id: 'heatmaps', name: 'Тепловые карты' },
];

/** The piece of the release an indicator waits for: the order book, the trades by price, the model of liquidations. */
export type Later = 'book' | 'trades' | 'model';

export const laterWords: Readonly<Record<Later, string>> = {
  book: 'после стакана',
  trades: 'после сделок',
  model: 'после модели',
};

/** Where an indicator is drawn: over the candles or in a panel under them. */
export type Place = 'chart' | 'panel';

export interface IndicatorEntry {
  readonly id: string;
  readonly name: string;
  readonly group: IndicatorGroup;
  readonly place: Place;
  /** Whether a share of MOEX has it (design.md, decision 12): the volume and the technical indicators. */
  readonly share: boolean;
  /** The piece of the release it comes with: until then the catalog shows it off, and it is never added. */
  readonly later?: Later;
  /** How many times it may stand on the chart, with other parameters; once when not given. */
  readonly repeat?: number;
}

export const registry: readonly IndicatorEntry[] = [
  { id: 'volume', name: 'Объём', group: 'flow', place: 'panel', share: true },
  { id: 'delta', name: 'Покупки − продажи', group: 'flow', place: 'panel', share: false },
  { id: 'cvd', name: 'CVD', group: 'flow', place: 'panel', share: false },
  { id: 'interest', name: 'OI', group: 'interest', place: 'panel', share: false },
  { id: 'funding', name: 'Фандинг, выплаты', group: 'funding', place: 'panel', share: false },
  // The indicators of the next pieces (spec pair-indicators «Пункты следующих кусков»).
  {
    id: 'book-map',
    name: 'Карта стакана',
    group: 'heatmaps',
    place: 'chart',
    share: false,
    later: 'book',
  },
  {
    id: 'walls',
    name: 'Стены стакана',
    group: 'flow',
    place: 'chart',
    share: false,
    later: 'book',
  },
  {
    id: 'big-trades',
    name: 'Крупные сделки',
    group: 'flow',
    place: 'chart',
    share: false,
    later: 'trades',
  },
  {
    id: 'footprint',
    name: 'Footprint',
    group: 'flow',
    place: 'chart',
    share: false,
    later: 'trades',
  },
  { id: 'vpvr', name: 'VPVR', group: 'flow', place: 'chart', share: false, later: 'trades' },
  {
    id: 'liquidation-map',
    name: 'Карта ликвидаций',
    group: 'heatmaps',
    place: 'chart',
    share: false,
    later: 'model',
  },
  {
    id: 'max-pain',
    name: 'Max Pain',
    group: 'interest',
    place: 'chart',
    share: false,
    later: 'model',
  },
  {
    id: 'net-positions',
    name: 'Чистые позиции',
    group: 'longShort',
    place: 'panel',
    share: false,
    later: 'model',
  },
];

/** The record of an indicator by its id, from `from` (the registry unless a test gives another). */
export function entryOf(
  id: string,
  from: readonly IndicatorEntry[] = registry,
): IndicatorEntry | undefined {
  return from.find((entry) => entry.id === id);
}
