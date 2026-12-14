import { api, type Schemas, unwrap } from './client';
import { pageOf, pageQuery, type PageRequest } from './lists';
import type { InstrumentKind } from './market';
import { type Written, written } from './signals';

export type Idea = Schemas['IdeaResponse'];
export type IdeaPage = Schemas['IdeaPageResponse'];
export type IdeaSummary = Schemas['IdeaSummaryResponse'];
export type IdeaSummaryPage = Schemas['IdeaSummaryPageResponse'];
export type ScannerState = Schemas['ScannerStateResponse'];
export type StrategyIdeas = Schemas['StrategyIdeasResponse'];
export type SignalLabel = Schemas['SignalLabelResponse'];
export type IdeaStrategyCounts = Schemas['IdeaStrategyCountsResponse'];
export type IdeaScores = Schemas['IdeaScoresResponse'];
export type IdeaScore = Schemas['IdeaScoreResponse'];

/** The choices above a table of ideas. */
export interface IdeaChoices {
  readonly search?: string;
  readonly strategy?: string;
  readonly timeframe?: string;
  readonly side?: string;
  readonly label?: string;
  readonly positive?: boolean;
  readonly withStop?: boolean;
  /**
   * No open idea of a pair in a trade — waiting for its entry, open, closing or in an error — on any account (change
   * hide-held-pairs-in-ideas); only for the open ideas.
   */
  readonly hideHeld?: boolean;
  readonly exitReason?: string;
  readonly period?: number;
  readonly state?: string;
  /** The kind of the pair of the idea (change add-instrument-kind-filter); every kind when not given. */
  readonly kind?: InstrumentKind;
  /**
   * Only ideas with a score of at least this, a number with at most two digits after the point (change add-idea-score,
   * change decimal-label-weights); every score when not given.
   */
  readonly minScore?: number;
}

function choicesQuery(choices: IdeaChoices) {
  return Object.fromEntries(
    Object.entries(choices).filter(
      ([, value]) => value !== undefined && value !== '' && value !== false,
    ),
  );
}

export async function listIdeas(
  state: 'open' | 'closed',
  request: PageRequest,
  choices: IdeaChoices = {},
): Promise<IdeaPage> {
  const query = { ...pageQuery(request), ...choicesQuery(choices), state };
  return pageOf(await api.GET('/api/ideas', { params: { query } }));
}

export async function summarizeIdeas(
  request: PageRequest,
  choices: IdeaChoices = {},
): Promise<IdeaSummaryPage> {
  const query = { ...pageQuery(request), ...choicesQuery(choices) };
  return pageOf(await api.GET('/api/ideas/summary', { params: { query } }));
}

/**
 * How many open or closed ideas each strategy has with the choices of the list (spec strategy-ideas «Число идей по
 * стратегиям»): the strategy of the choices does not narrow the count, so it is not sent.
 */
export async function countIdeasByStrategy(
  state: 'open' | 'closed',
  choices: IdeaChoices = {},
  filter?: string,
): Promise<IdeaStrategyCounts> {
  const query = {
    ...choicesQuery({ ...choices, strategy: undefined }),
    state,
    ...(filter === undefined ? {} : { filter }),
  };
  return unwrap(await api.GET('/api/ideas/strategies', { params: { query } }));
}

/**
 * The outcomes of the closed ideas by score with the choices of the journal and the saved filter (change add-idea-score,
 * spec idea-score «Итоги по баллу»): a row a group of scores half a point wide, from `from` up to but not including `to`,
 * with at least one idea, from the highest (change decimal-label-weights).
 */
export async function scoreIdeas(choices: IdeaChoices = {}, filter?: string): Promise<IdeaScores> {
  const query = { ...choicesQuery(choices), ...(filter === undefined ? {} : { filter }) };
  return pageOf(await api.GET('/api/ideas/scores', { params: { query } }));
}

export async function getScannerState(): Promise<ScannerState> {
  return unwrap(await api.GET('/api/ideas/state'));
}

/**
 * What the chart and the table of a pair ask besides the page (task 18.22): the ideas that touch the window of the chart,
 * from `from` to `to` in milliseconds, and the page the idea `idea` is on instead of the page asked.
 */
export interface PairIdeasNear {
  readonly from?: number;
  readonly to?: number;
  readonly idea?: string;
}

export async function listPairIdeas(
  symbol: string,
  request: PageRequest,
  choices: IdeaChoices = {},
  near: PairIdeasNear = {},
): Promise<IdeaPage> {
  const query = {
    ...pageQuery(request),
    ...choicesQuery(choices),
    ...(near.from !== undefined ? { from: near.from } : {}),
    ...(near.to !== undefined ? { to: near.to } : {}),
    ...(near.idea !== undefined ? { idea: near.idea } : {}),
  };
  return pageOf(
    await api.GET('/api/market/pairs/{symbol}/ideas', { params: { path: { symbol }, query } }),
  );
}

/**
 * Turns the ideas of a strategy on or off on the timeframes (spec strategy-ideas «Включение идей у стратегии»); the
 * shares of MOEX are their own inclusion, `exchange: 'tinvest'` (change add-moex-ideas), Bybit when not given.
 */
export async function setStrategyIdeas(
  name: string,
  enabled: boolean,
  timeframes: readonly string[],
  exchange?: 'tinvest',
): Promise<Written<StrategyIdeas>> {
  return written(
    await api.PUT('/api/strategies/{name}/ideas', {
      params: { path: { name } },
      body: { enabled, timeframes: [...timeframes], ...(exchange ? { exchange } : {}) },
    }),
  );
}

/** Turns the label of a signal on or off (spec idea-labels «Метка сигнала»). */
export async function setSignalLabel(
  name: string,
  enabled: boolean,
  text: string,
  timeframe: string,
): Promise<Written<SignalLabel>> {
  return written(
    await api.PUT('/api/signals/{name}/label', {
      params: { path: { name } },
      body: { enabled, text, timeframe },
    }),
  );
}
