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
export type Later = 'trades' | 'model';

export const laterWords: Readonly<Record<Later, string>> = {
  trades: 'после сделок',
  model: 'после модели',
};

/** Where an indicator is drawn: over the candles or in a panel under them. */
export type Place = 'chart' | 'panel';

/**
 * A parameter of an indicator (spec pair-indicators «Параметры индикатора»): its default and its bounds; a period is a
 * whole number from 2 to 500.
 */
export interface IndicatorParam {
  readonly name: string;
  readonly label: string;
  readonly start: number;
  readonly min: number;
  readonly max: number;
  readonly whole: boolean;
  /**
   * The values it may take, when it is a choice and not a number (change add-pair-order-book, design.md, decision 10): the
   * band of a panel of the book. The catalog shows a list.
   */
  readonly choices?: readonly number[];
  /** How the name of the indicator writes it: `±1 %` for a band; the number as it is when not given. */
  readonly format?: (value: number) => string;
}

const period = (start: number, name = 'period', label = 'Период'): IndicatorParam => ({
  name,
  label,
  start,
  min: 2,
  max: 500,
  whole: true,
});

const share = (
  name: string,
  label: string,
  start: number,
  min: number,
  max: number,
): IndicatorParam => ({
  name,
  label,
  start,
  min,
  max,
  whole: false,
});

/** The band of a panel of the book (spec pair-indicators «Панели глубины и перевеса стакана»): ±1 % by default. */
const band: IndicatorParam = {
  name: 'band',
  label: 'Полоса',
  start: 1,
  min: 0.25,
  max: 5,
  whole: false,
  choices: [0.25, 0.5, 1, 2, 5],
  format: (value) => `±${value} %`,
};

export interface IndicatorEntry {
  readonly id: string;
  readonly name: string;
  readonly group: IndicatorGroup;
  readonly place: Place;
  /** Whether a share of MOEX has it (design.md, decision 12): the volume and the technical indicators. */
  readonly share: boolean;
  /** The piece of the release it comes with: until then the catalog shows it off, and it is never added. */
  readonly later?: Later;
  /**
   * A picture over the candles, not a line (change add-pair-order-book): the walls and the map of the book are not counted
   * among the ten lines and have no name in the corner of the candles.
   */
  readonly picture?: boolean;
  /** How many times it may stand on the chart, with other parameters; once when not given. */
  readonly repeat?: number;
  /** The parameters changed in the catalog, in the order the name of the indicator writes them. */
  readonly params?: readonly IndicatorParam[];
}

export const registry: readonly IndicatorEntry[] = [
  { id: 'volume', name: 'Объём', group: 'flow', place: 'panel', share: true },
  { id: 'delta', name: 'Покупки − продажи', group: 'flow', place: 'panel', share: false },
  { id: 'cvd', name: 'CVD', group: 'flow', place: 'panel', share: false },
  // The order book (change add-pair-order-book, spec pair-indicators «Пункты стакана в каталоге»): the walls over the
  // candles and four panels.
  {
    id: 'walls',
    name: 'Стены стакана',
    group: 'flow',
    place: 'chart',
    share: false,
    picture: true,
  },
  {
    id: 'book-depth',
    name: 'Глубина стакана',
    group: 'flow',
    place: 'panel',
    share: false,
    params: [band],
  },
  {
    id: 'book-imbalance',
    name: 'Перевес стакана',
    group: 'flow',
    place: 'panel',
    share: false,
    params: [band],
  },
  { id: 'book-spread', name: 'Спред', group: 'flow', place: 'panel', share: false },
  {
    id: 'book-slippage',
    name: 'Проскальзывание 1000 $',
    group: 'flow',
    place: 'panel',
    share: false,
  },
  { id: 'interest', name: 'OI', group: 'interest', place: 'panel', share: false },
  // The change of the open interest in USDT over a candle (change redesign-pair-page, spec «Изменение OI», mockup 40).
  { id: 'interest-change', name: 'Изменение OI', group: 'interest', place: 'panel', share: false },
  { id: 'interest-candles', name: 'OI свечами', group: 'interest', place: 'panel', share: false },
  { id: 'funding', name: 'Фандинг, выплаты', group: 'funding', place: 'panel', share: false },
  {
    id: 'funding-rate',
    name: 'Прогнозная ставка фандинга',
    group: 'funding',
    place: 'panel',
    share: false,
  },
  { id: 'longs', name: 'Лонги, аккаунты', group: 'longShort', place: 'panel', share: false },
  { id: 'liquidations', name: 'Ликвидации', group: 'liquidations', place: 'panel', share: false },
  // The technical indicators over the candles (spec pair-indicators «Технические индикаторы поверх свечей»).
  ...(
    [
      { id: 'sma', name: 'SMA', repeat: 3, params: [period(20)] },
      { id: 'ema', name: 'EMA', repeat: 3, params: [period(20)] },
      {
        id: 'bollinger',
        name: 'Боллинджер',
        params: [period(20), share('deviations', 'Отклонений', 2, 0.1, 10)],
      },
      { id: 'vwap', name: 'VWAP' },
      { id: 'donchian', name: 'Дончиан', params: [period(20)] },
      {
        id: 'supertrend',
        name: 'SuperTrend',
        params: [period(10), share('multiplier', 'Множитель ATR', 3, 0.1, 20)],
      },
      {
        id: 'sar',
        name: 'Parabolic SAR',
        params: [share('step', 'Шаг', 0.02, 0.001, 1), share('most', 'Предел', 0.2, 0.01, 1)],
      },
      {
        id: 'ichimoku',
        name: 'Ichimoku',
        params: [
          period(9, 'tenkan', 'Tenkan'),
          period(26, 'kijun', 'Kijun'),
          period(52, 'senkou', 'Senkou B'),
        ],
      },
    ] as const
  ).map((entry) => ({
    ...entry,
    group: 'technical' as const,
    place: 'chart' as const,
    share: true,
  })),
  // The technical indicators in panels (spec pair-indicators «Технические индикаторы панелями»).
  ...(
    [
      { id: 'rsi', name: 'RSI', params: [period(14)] },
      {
        id: 'macd',
        name: 'MACD',
        params: [
          period(12, 'fast', 'Быстрая'),
          period(26, 'slow', 'Медленная'),
          period(9, 'signal', 'Сигнальная'),
        ],
      },
      {
        id: 'stochastic',
        name: 'Stochastic',
        params: [period(14), period(3, 'k', '%K'), period(3, 'd', '%D')],
      },
      {
        id: 'stoch-rsi',
        name: 'Stoch RSI',
        params: [period(14, 'rsi', 'RSI'), period(14), period(3, 'k', '%K'), period(3, 'd', '%D')],
      },
      { id: 'atr', name: 'ATR', params: [period(14)] },
      { id: 'adx', name: 'ADX', params: [period(14)] },
      { id: 'cci', name: 'CCI', params: [period(20)] },
      { id: 'mfi', name: 'MFI', params: [period(14)] },
      { id: 'obv', name: 'OBV' },
      { id: 'williams', name: 'Williams %R', params: [period(14)] },
      { id: 'roc', name: 'ROC', params: [period(12)] },
    ] as const
  ).map((entry) => ({
    ...entry,
    group: 'technical' as const,
    place: 'panel' as const,
    share: true,
  })),
  // The indicators of the next pieces (spec pair-indicators «Пункты следующих кусков»).
  // The map of the book behind the candles (change add-pair-order-book, spec pair-indicators «Карта стакана на графике»).
  {
    id: 'book-map',
    name: 'Карта стакана',
    group: 'heatmaps',
    place: 'chart',
    share: false,
    picture: true,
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

/** The parameters of an indicator on the chart: those changed in the catalog, the others at their defaults. */
export function paramsOf(
  item: { readonly id: string; readonly params?: Readonly<Record<string, number>> },
  from: readonly IndicatorEntry[] = registry,
): Record<string, number> {
  return Object.fromEntries(
    (entryOf(item.id, from)?.params ?? []).map((param) => [
      param.name,
      item.params?.[param.name] ?? param.start,
    ]),
  );
}

/** The name of an indicator on the chart with its parameters: «RSI 14», «MACD 12 26 9», «Боллинджер 20 2». */
export function titleOf(
  item: { readonly id: string; readonly params?: Readonly<Record<string, number>> },
  from: readonly IndicatorEntry[] = registry,
): string {
  const entry = entryOf(item.id, from);
  const values = paramsOf(item, from);
  return [
    entry?.name ?? item.id,
    ...(entry?.params ?? []).map((param) =>
      param.format === undefined ? String(values[param.name]) : param.format(values[param.name]!),
    ),
  ].join(' ');
}

/**
 * Whether `value` may be the parameter: a number within its bounds, a whole one for a period (spec «Параметры
 * индикатора»).
 */
export function fits(param: IndicatorParam, value: number): boolean {
  if (param.choices !== undefined) {
    return param.choices.includes(value);
  }

  return (
    Number.isFinite(value) &&
    value >= param.min &&
    value <= param.max &&
    (!param.whole || Number.isInteger(value))
  );
}
