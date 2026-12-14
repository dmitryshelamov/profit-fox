import { api, type Schemas } from './client';
import { pageOf, type PageRequest } from './lists';

export type Candidate = Schemas['CandidateResponse'];
export type CandidateAttempt = Schemas['CandidateAttemptResponse'];
export type CandidatePage = Schemas['CandidatePageResponse'];
export type CandidateSummary = Schemas['CandidateSummaryResponse'];
export type CandidateFunnel = Schemas['CandidateFunnelResponse'];

/**
 * The choices above the journal of the candidates (change add-idea-candidate-shadow): the interval of the time an idea
 * became available in milliseconds of UTC, `to` not included, the version of the rule, the combination of a strategy,
 * its timeframe and side, and the state of a row (not for the summary).
 */
export interface CandidateChoices {
  readonly from?: number;
  readonly to?: number;
  readonly version?: string;
  readonly strategyId?: string;
  readonly strategyVersion?: number;
  readonly timeframe?: string;
  readonly side?: string;
  readonly state?: string;
}

function choicesQuery(choices: CandidateChoices) {
  return Object.fromEntries(
    Object.entries(choices).filter(([, value]) => value !== undefined && value !== ''),
  );
}

/** One page of the journal of the candidates; the server keeps its own order, newest first. */
export async function listCandidates(
  request: Pick<PageRequest, 'page' | 'pageSize'>,
  choices: CandidateChoices = {},
): Promise<CandidatePage> {
  const query = { ...choicesQuery(choices), page: request.page, pageSize: request.pageSize };
  return pageOf(await api.GET('/api/ideas/candidates', { params: { query } }));
}

/** The status of the pilot, the funnel and its cuts over the choices; the state of a row narrows only the journal. */
export async function summarizeCandidates(
  choices: CandidateChoices = {},
): Promise<CandidateSummary> {
  const { state: _state, ...rest } = choices;
  void _state;
  return pageOf(
    await api.GET('/api/ideas/candidates/summary', { params: { query: choicesQuery(rest) } }),
  );
}
