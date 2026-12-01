import { api, type Schemas, unwrap } from './client';
import { type Written, written } from './signals';

/** The state of the risk module (change take-idea-trades, spec trade-risk «Раздел „Риск“»). */
export type RiskState = Schemas['RiskStateResponse'];
export type Halt = Schemas['HaltResponse'];
/** The settings of the risk module (spec trade-risk «Настройки риска», «Сроки и попытки»). */
export type RiskSettings = Schemas['TradeSettingsResponse'];
export type RiskSettingsRequest = Schemas['TradeSettingsRequest'];
/** A level of the plan of the protection of the profit (change add-profit-protection): the move in percent and the share. */
export type ProfitLevel = Schemas['ProfitLevelRequest'];

/** The most levels of a plan (spec trade-profit-protection «Параметры фиксации прибыли»). */
export const maxProfitLevels = 5;

/** The exchange of a set of the risk (change take-moex-idea-trades, design.md, decision 9): each has its own state and settings. */
export type RiskExchange = 'bybit' | 'tinvest';

/** The name of an exchange as the screens call it. */
export const exchangeNames: Readonly<Record<RiskExchange, string>> = {
  bybit: 'Bybit',
  tinvest: 'Т-Инвест',
};

/** The key of the state of the risk module of every exchange; a prefix, so one invalidation renews both. */
export const riskStateKey = ['risk', 'state'] as const;
/** The key of the settings of the risk module of every exchange. */
export const riskSettingsKey = ['risk', 'settings'] as const;
/** The key of the state of one exchange. */
export const riskStateKeyOf = (exchange: RiskExchange) => [...riskStateKey, exchange] as const;
/** The key of the settings of one exchange. */
export const riskSettingsKeyOf = (exchange: RiskExchange) =>
  [...riskSettingsKey, exchange] as const;

export async function getRiskState(exchange: RiskExchange): Promise<RiskState> {
  return unwrap(await api.GET('/api/risk/{exchange}/state', { params: { path: { exchange } } }));
}

export async function getRiskSettings(exchange: RiskExchange): Promise<RiskSettings> {
  return unwrap(await api.GET('/api/risk/{exchange}/settings', { params: { path: { exchange } } }));
}

/** Saves the settings of an exchange; a refused field comes back as an error at it. */
export async function saveRiskSettings(
  exchange: RiskExchange,
  request: RiskSettingsRequest,
): Promise<Written<RiskSettings>> {
  return written(
    await api.PUT('/api/risk/{exchange}/settings', {
      params: { path: { exchange } },
      body: request,
    }),
  );
}

/** What the broker says of the rate of its fee now (spec trade-risk «Подсказка ставки комиссии»). */
export type FeeProbe = Schemas['FeeProbeResponse'];

/** «Спросить у брокера»: the rate of the fee by a preview of a purchase; nothing is placed and nothing saved. */
export async function probeFee(): Promise<FeeProbe> {
  return unwrap(
    await api.POST('/api/risk/{exchange}/fee-probe', { params: { path: { exchange: 'tinvest' } } }),
  );
}

/** «Снять запрет» of one exchange: refused (409) while a trade still closes, with the reason. */
export async function liftHalt(
  exchange: RiskExchange,
): Promise<{ readonly ok: true } | { readonly ok: false; readonly reason: string }> {
  const result = await api.POST('/api/risk/{exchange}/halt/lift', {
    params: { path: { exchange } },
  });
  if (result.response.ok) {
    return { ok: true };
  }

  const problem = (result.error ?? {}) as { detail?: string; title?: string };
  return { ok: false, reason: problem.detail ?? problem.title ?? result.response.statusText };
}

/** Half the way to the liquidation in percent at the leverage, cut to a tenth: `16.6` at 3×, `5` at 10×. */
export function halfWayText(leverage: number): string {
  const half = Math.trunc((100 / (2 * leverage)) * 10) / 10;
  return String(half);
}

/** How often the state of the risk module is read again (spec idea-trades «Раздел „Сделки“»: at least every 5 s). */
export const riskRefreshMs = 5_000;
