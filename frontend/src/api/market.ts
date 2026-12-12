import { api, type Schemas, unwrap } from './client';
import { pageOf, pageQuery, type PageRequest } from './lists';
import { type Written, written } from './signals';

export type MarketPair = Schemas['MarketPairResponse'];
export type MarketPage = Schemas['MarketPageResponse'];
export type IdeaBadge = Schemas['IdeaBadgeResponse'];
export type PairChart = Schemas['PairChartResponse'];
export type PairOpenInterest = Schemas['PairOpenInterestResponse'];
export type PairLongShort = Schemas['PairLongShortResponse'];
export type PairChartLongShort = Schemas['PairChartLongShortResponse'];
export type PairLiquidations = Schemas['PairLiquidationsResponse'];
export type PairChartLiquidations = Schemas['PairChartLiquidationsResponse'];
export type LiquidationCandle = Schemas['LiquidationCandleResponse'];
export type PairFunding = Schemas['PairFundingResponse'];
export type PairFundingPayments = Schemas['PairFundingPaymentsResponse'];
export type PairChartFundingRate = Schemas['PairChartFundingRateResponse'];
export type InterestCandle = Schemas['InterestCandle'];
export type PairIndicators = Schemas['PairIndicatorsResponse'];
export type PairSpot = Schemas['PairSpotResponse'];
export type PairOrderBook = Schemas['PairOrderBookResponse'];
export type BookWall = Schemas['BookWallResponse'];
export type PairBookWalls = Schemas['PairBookWallsResponse'];
export type PairChartOrderBook = Schemas['PairChartOrderBookResponse'];
export type BookCandle = Schemas['BookCandleResponse'];
export type PairChartWalls = Schemas['PairChartWallsResponse'];
export type ChartWall = Schemas['ChartWallResponse'];
export type PairChartBookMap = Schemas['PairChartBookMapResponse'];
export type MapColumn = Schemas['MapColumnResponse'];
export type KeyLevel = Schemas['KeyLevelResponse'];
export type ChartCandle = Schemas['ChartCandle'];
export type ChartPoint = Schemas['ChartPoint'];
export type LiveCandle = Schemas['LiveCandleResponse'];

/**
 * The kind of a pair as the API names it (change add-instrument-kind-filter): crypto, or a contract of Bybit on a share;
 * or a share of MOEX (change add-moex-shares).
 */
export type InstrumentKind = 'crypto' | 'stock' | 'moex';

/** The terms of a share of MOEX (change add-moex-shares). */
export type ShareTerms = Schemas['ShareTermsResponse'];

/** Whether the main session of a share goes, and when the next one opens (change add-moex-shares). */
export type TradingState = Schemas['TradingStateResponse'];

/** The last fresh event of the pump of a pair in its row (change add-pump-events): moment in ms, price, rise as a fraction. */
export type PumpBadge = Schemas['PumpBadgeResponse'];

/** An event of the pump of a pair: its moment in ms, price, rise as a fraction and the turnover of its window. */
export type PumpEvent = Schemas['PumpEventResponse'];

/** The settings of the pump (spec pump-events «Настройки пампа»), in percent, hours and USDT. */
export type PumpSettings = Schemas['PumpSettingsResponse'];
export type PumpSettingsRequest = Schemas['PumpSettingsRequest'];

/** The key of the settings of the pump; apart from `['market', …]`, so a save that drops the list keeps them. */
export const pumpSettingsKey = ['pump-settings'] as const;

/** The key of the events of the pump of a pair. */
export const pairPumpsKey = (symbol: string) => ['pumps', symbol] as const;

/** The choices above the table of «Рынок». */
export interface MarketChoices {
  readonly search?: string;
  readonly ideasOnly?: boolean;
  readonly strategy?: string;
  readonly timeframe?: string;
  /** The kind of the pair; every kind when not given. */
  readonly kind?: InstrumentKind;
  /** Only the pairs with a fresh event of the pump (change add-pump-events). */
  readonly pumpsOnly?: boolean;
}

export async function listMarketPairs(
  request: PageRequest,
  choices: MarketChoices = {},
): Promise<MarketPage> {
  const query = {
    ...pageQuery(request),
    ...(choices.search ? { search: choices.search } : {}),
    ...(choices.ideasOnly ? { ideasOnly: true } : {}),
    ...(choices.strategy ? { strategy: choices.strategy } : {}),
    ...(choices.timeframe ? { timeframe: choices.timeframe } : {}),
    ...(choices.kind ? { kind: choices.kind } : {}),
    ...(choices.pumpsOnly ? { pumpsOnly: true } : {}),
  };
  return pageOf(await api.GET('/api/market/pairs', { params: { query } }));
}

/** The pair of the set, or null when the set has no such pair (`404`). */
export async function getMarketPair(symbol: string): Promise<MarketPair | null> {
  const result = await api.GET('/api/market/pairs/{symbol}', { params: { path: { symbol } } });
  return result.response.status === 404 ? null : unwrap(result);
}

/** A page of 500 closed candles before `before`, with the payments of that time. */
export async function getPairChart(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChart> {
  const query = before === undefined ? { timeframe } : { timeframe, before };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart', { params: { path: { symbol }, query } }),
  );
}

/**
 * The open interest of the page of the chart with the same `before`, one point a candle (task 19.7): its own request, so
 * the candles and the payments do not wait for it.
 */
export async function getPairOpenInterest(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairOpenInterest> {
  const query = before === undefined ? { timeframe } : { timeframe, before };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/open-interest', {
      params: { path: { symbol }, query },
    }),
  );
}

/**
 * The long/short ratio of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов в ответе API»): its last point
 * and its change in the ten windows.
 */
export async function getPairLongShort(symbol: string): Promise<PairLongShort> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/long-short', { params: { path: { symbol } } }),
  );
}

/**
 * The order book of a pair for the tab «Стакан» (change add-pair-order-book, spec pair-order-book «Стакан в ответе API»):
 * the book now with its four bands, the steps of the smallest wall, the tiles and the open walls not smaller than the step
 * of `step` — the multiplier of the threshold, 1, 2, 5 or 10. An empty value as null.
 */
export async function getPairOrderBook(symbol: string, step: number): Promise<PairOrderBook> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/order-book', {
      params: { path: { symbol }, query: { step } },
    }),
  );
}

/**
 * A page of the history of walls of a pair (change add-pair-order-book, spec pair-order-book «Таблица «Открытые /
 * История»»): the walls of 90 days not smaller than the step of `step`, from the latest start back, 50 a page — the one
 * after the cursor `after`, the first without it —, the cursor of the next page and how many stood in the last 24 hours.
 */
export async function getPairBookWalls(
  symbol: string,
  step: number,
  after: string | null,
): Promise<PairBookWalls> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/order-book/walls', {
      params: { path: { symbol }, query: { step, ...(after === null ? {} : { after }) } },
    }),
  );
}

/**
 * The book of the page of the chart with the same `before`, a row a candle with minutes of the book; the first page has the
 * current candle too (change add-pair-order-book, spec pair-indicators «Панели глубины и перевеса стакана»).
 */
export async function getPairChartOrderBook(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartOrderBook> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/order-book', {
      params: {
        path: { symbol },
        query: { timeframe, ...(before === undefined ? {} : { before }) },
      },
    }),
  );
}

/**
 * The walls of the page of the chart with the same `before` (change add-pair-order-book, spec pair-indicators «Стены
 * стакана на графике»): the threshold of the pair and the walls to draw from the candle of their start to that of their
 * end; the first page has the open walls of the book now.
 */
export async function getPairChartWalls(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartWalls> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/walls', {
      params: {
        path: { symbol },
        query: { timeframe, ...(before === undefined ? {} : { before }) },
      },
    }),
  );
}

/**
 * The map of the book of the page of the chart with the same `before` (change add-pair-order-book, spec pair-indicators
 * «Карта стакана на графике»): a column a closed candle, the step of the rows and how many days the service keeps them.
 */
export async function getPairChartBookMap(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartBookMap> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/book-map', {
      params: {
        path: { symbol },
        query: { timeframe, ...(before === undefined ? {} : { before }) },
      },
    }),
  );
}

/**
 * The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot «Спот в ответе API»): the basis, the
 * turnovers and the net buys of the contract and of its spot pair, the open interest of the coin; an empty value as null.
 */
export async function getPairSpot(symbol: string): Promise<PairSpot> {
  return pageOf(await api.GET('/api/market/pairs/{symbol}/spot', { params: { path: { symbol } } }));
}

/**
 * The key levels and «Индикаторы сейчас» of a pair and the place of its open interest in its year (change
 * redesign-pair-page, spec pair-summary «Обновление и ответ «Индикаторов сейчас»»): one answer, an empty value as null.
 */
export async function getPairIndicators(symbol: string): Promise<PairIndicators> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/indicators', { params: { path: { symbol } } }),
  );
}

/**
 * The long/short ratio of the page of the chart with the same `before`, one point a candle (change redesign-pair-page,
 * spec pair-long-short «Доля лонгов по свечам»).
 */
export async function getPairChartLongShort(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartLongShort> {
  const query = before === undefined ? { timeframe } : { timeframe, before };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/long-short', {
      params: { path: { symbol }, query },
    }),
  );
}

/**
 * The liquidations of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в ответе API»): the ten windows
 * that end now and the twenty largest minutes of the day.
 */
export async function getPairLiquidations(symbol: string): Promise<PairLiquidations> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/liquidations', { params: { path: { symbol } } }),
  );
}

/**
 * The liquidations of the page of the chart with the same `before`, the sums of longs and shorts of each candle; the first
 * page has the current candle too (change redesign-pair-page, spec pair-liquidations «Ликвидации по свечам»).
 */
export async function getPairChartLiquidations(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartLiquidations> {
  const query = before === undefined ? { timeframe } : { timeframe, before };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/liquidations', {
      params: { path: { symbol }, query },
    }),
  );
}

/**
 * The funding of a pair for its tab (change redesign-pair-page, spec pair-funding-costs «Фандинг в ответе API»): the rate of
 * the next payment, the next payment and the step, the sums of four periods and the rate of a year.
 */
export async function getPairFunding(symbol: string): Promise<PairFunding> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/funding', { params: { path: { symbol } } }),
  );
}

/** A page of the funding payments of a pair, the newest first, 50 a page (spec pair-funding-costs «Таблица выплат»). */
export async function getPairFundingPayments(
  symbol: string,
  page: number,
): Promise<PairFundingPayments> {
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/funding/payments', {
      params: { path: { symbol }, query: { page } },
    }),
  );
}

/**
 * The predicted funding rate of the page of the chart with the same `before`, the last rate of each candle; the first page
 * has the current candle too (change redesign-pair-page, spec pair-indicators «Прогнозная ставка фандинга»).
 */
export async function getPairChartFundingRate(
  symbol: string,
  timeframe: string,
  before?: number,
): Promise<PairChartFundingRate> {
  const query = before === undefined ? { timeframe } : { timeframe, before };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/chart/funding-rate', {
      params: { path: { symbol }, query },
    }),
  );
}

/** The address of the stream of the live candle of a pair on a timeframe. */
export function liveCandleUrl(symbol: string, timeframe: string): string {
  return `/api/market/pairs/${encodeURIComponent(symbol)}/live?timeframe=${encodeURIComponent(timeframe)}`;
}

/** The events of the pump of a pair, the latest first, at most 200 (spec pump-events «События пары»). */
export async function pairPumps(symbol: string): Promise<readonly PumpEvent[]> {
  return unwrap(
    await api.GET('/api/market/pairs/{symbol}/pumps', { params: { path: { symbol } } }),
  );
}

/** The settings of the pump; the defaults before the first save. */
export async function pumpSettings(): Promise<PumpSettings> {
  return unwrap(await api.GET('/api/market/pump-settings'));
}

/** Saves all six settings of the pump at once; a value out of its bounds comes back as an error at its field. */
export async function savePumpSettings(
  request: PumpSettingsRequest,
): Promise<Written<PumpSettings>> {
  return written(await api.PUT('/api/market/pump-settings', { body: request }));
}
