import { api, ApiError, type Schemas, unwrap } from './client';
import { pageOf, pageQuery, type PageRequest } from './lists';

/**
 * A trade by an idea (change take-idea-trades, spec idea-trades «Раздел „Сделки“»), or by hand without one — `manual`, its
 * fields of the idea empty (change add-manual-trades).
 */
export type Trade = Schemas['TradeResponse'];
export type TradePage = Schemas['TradePageResponse'];
/** The count of an entry for the dialog (spec idea-trades «Расчёт перед входом»). */
export type EntryPreview = Schemas['EntryPreviewResponse'];
export type EntryCheck = Schemas['EntryCheckResponse'];
/** A trade a new limit of the loss would give another stop (change apply-loss-limit-to-open-trades, design.md, decision 6). */
export type LossLimitPreview = Schemas['LossLimitPreviewResponse'];
export type AddPreview = Schemas['AddPreviewResponse'];
export type TradeAdd = Schemas['TradeAddResponse'];

/** The key of everything about trades: the lists, the count of an entry. */
export const tradesKey = ['trades'] as const;

/**
 * A page of the open trades — every state that holds its pair — or of the closed and cancelled ones; with `symbol`, only
 * those of that pair (change add-manual-trades, design.md, decision 5).
 */
export async function listTrades(
  state: 'open' | 'closed',
  request: PageRequest,
  symbol?: string,
): Promise<TradePage> {
  const query = { ...pageQuery(request), state, ...(symbol === undefined ? {} : { symbol }) };
  return pageOf(await api.GET('/api/trades', { params: { query } }));
}

/**
 * One trade as its row of the list gives it (change add-trade-window, design.md, decision 7): null when there is none (404).
 */
export async function getTrade(id: string): Promise<Trade | null> {
  const result = await api.GET('/api/trades/{id}', { params: { path: { id } } });
  if (result.response.status === 404) {
    return null;
  }

  return unwrap(result);
}

/** The feed of events of a trade and its totals (change add-trade-events, design.md, decision 3). */
export type TradeEvents = Schemas['TradeEventsResponse'];
export type TradeEvent = Schemas['TradeEventResponse'];

/**
 * The feed of events of a trade for its window (change add-trade-events, design.md, decision 4): its click, orders, fills,
 * payments of funding and close, oldest first, with the fees and the funding under it.
 */
export async function getTradeEvents(id: string): Promise<TradeEvents> {
  return unwrap(await api.GET('/api/trades/{id}/events', { params: { path: { id } } }));
}

/**
 * What a limit of the loss of `percent` would do to the trades waiting for their entry and open (change
 * apply-loss-limit-to-open-trades, design.md, decision 6): the trades whose stop would change, and which would close by the
 * market by the price now. Nothing is written.
 */
export async function previewLossLimit(percent: number): Promise<readonly LossLimitPreview[]> {
  return unwrap(
    await api.GET('/api/trades/settings/loss-limit-preview', { params: { query: { percent } } }),
  );
}

/** What the entry asks for: the idea, and the account and the amount — empty ones from the settings of «Риск». */
export interface EntryAsk {
  readonly ideaId: string;
  readonly accountId?: string | null;
  readonly amount?: number | null;
}

/** The count of an entry with every check, read at Bybit now; Bybit down is an {@link ApiError} of 503. */
export async function previewEntry(ask: EntryAsk): Promise<EntryPreview> {
  return unwrap(
    await api.POST('/api/trades/preview', {
      body: { ideaId: ask.ideaId, accountId: ask.accountId ?? null, amount: ask.amount ?? null },
    }),
  );
}

/**
 * What the entry by hand without an idea asks for (change add-manual-trades, design.md, decision 3): the pair of Bybit, the
 * side, the account and the amount — empty ones from the settings of «Риск» —, and the stop, the target and the end in
 * milliseconds typed, each empty for none.
 */
export interface ManualEntryAsk {
  readonly symbol: string;
  readonly side: 'long' | 'short';
  readonly accountId?: string | null;
  readonly amount?: number | null;
  readonly stop?: number | null;
  readonly target?: number | null;
  readonly until?: number | null;
}

function manualBody(ask: ManualEntryAsk) {
  return {
    symbol: ask.symbol,
    side: ask.side,
    accountId: ask.accountId ?? null,
    amount: ask.amount ?? null,
    stop: ask.stop ?? null,
    target: ask.target ?? null,
    until: ask.until ?? null,
  };
}

/** The count of an entry by hand with every check, read at Bybit now; Bybit down is an {@link ApiError} of 503. */
export async function previewManualEntry(ask: ManualEntryAsk): Promise<EntryPreview> {
  return unwrap(await api.POST('/api/trades/manual/preview', { body: manualBody(ask) }));
}

/**
 * Enters by hand without an idea. The server repeats every check; the checks that failed (422) and a refusal of Bybit come
 * back as reasons, so the window stays open and shows them.
 */
export async function openManualTrade(ask: ManualEntryAsk): Promise<Entered> {
  const result = await api.POST('/api/trades/manual', { body: manualBody(ask) });
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  return { ok: false, reasons: reasonsOf(result.error, result.response) };
}

/** The answer to an entry: the trade written, or the reasons of the refusal. */
export type Entered =
  | { readonly ok: true; readonly trade: Trade }
  | { readonly ok: false; readonly reasons: readonly string[] };

/**
 * Enters the idea. The server repeats every check; the checks that failed (422) and a refusal of the state or of Bybit come
 * back as reasons, so the dialog stays open and shows them.
 */
export async function openTrade(ask: EntryAsk): Promise<Entered> {
  const result = await api.POST('/api/trades', {
    body: { ideaId: ask.ideaId, accountId: ask.accountId ?? null, amount: ask.amount ?? null },
  });
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  return { ok: false, reasons: reasonsOf(result.error, result.response) };
}

/**
 * The count of an add of `amount` USDT to an open trade with every check, read at Bybit now (change add-to-trade, design.md,
 * decision 9); Bybit down is an {@link ApiError} of 503.
 */
export async function previewAdd(id: string, amount: number): Promise<AddPreview> {
  return unwrap(
    await api.POST('/api/trades/{id}/add/preview', { params: { path: { id } }, body: { amount } }),
  );
}

/** The answer to «Добавить по рынку»: the trade with the add written, or the checks that failed and the reasons. */
export type Added =
  | { readonly ok: true; readonly trade: Trade }
  | {
      readonly ok: false;
      readonly checks: readonly EntryCheck[];
      readonly reasons: readonly string[];
    };

/**
 * «Добавить по рынку» (change add-to-trade, design.md, decision 9): an add of `amount` USDT to an open trade. The server
 * repeats every check; the checks that failed come back with 409, a refusal of Bybit as its reason, so the window stays
 * open and shows them.
 */
export async function addToTrade(id: string, amount: number): Promise<Added> {
  const result = await api.POST('/api/trades/{id}/add', {
    params: { path: { id } },
    body: { amount },
  });
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  const body = (result.error ?? {}) as { checks?: EntryCheck[] };
  return {
    ok: false,
    checks: Array.isArray(body.checks) ? body.checks : [],
    reasons: reasonsOf(result.error, result.response),
  };
}

/**
 * The answer to «Закрыть по рынку» or «Разобрана»: the trade, or why the server refused — and, for «Разобрана», whether the
 * owner may resolve without the check at Bybit (the key is not taken, the secret does not read).
 */
export type Acted =
  | { readonly ok: true; readonly trade: Trade }
  | { readonly ok: false; readonly reason: string; readonly canSkipCheck: boolean };

/**
 * «Сохранить срок» (change add-trade-window, design.md, decision 8): the end of an open trade moves to `until`, a moment in
 * milliseconds; the server refuses an end nearer than a minute and a trade not open with 409 and its text. `null` is «Без
 * срока» of a trade by hand (change add-manual-trades, design.md, decision 4): its end is taken away.
 */
export async function moveTradeEnd(id: string, until: number | null): Promise<Acted> {
  return acted(
    await api.PUT('/api/trades/{id}/until', {
      params: { path: { id } },
      body: until === null ? { clear: true } : { until },
    }),
  );
}

/**
 * «Сохранить срок» of a trade of a share (change edit-share-trade-stop-and-end, design.md, decision 4): its duration in trading
 * time from the moment of its idea becomes `tradingAfter` minutes, sent whole, so a repeat moves nothing more; the server
 * refuses less than a minute of trading time left and a trade not open with 409 and its text.
 */
export async function moveShareTradeEnd(id: string, tradingAfter: number): Promise<Acted> {
  return acted(
    await api.PUT('/api/trades/{id}/until', {
      params: { path: { id } },
      body: { tradingAfter },
    }),
  );
}

/** The answer to «Сохранить стоп» and «Вернуть к риску»: the trade, or why the server refused. */
export type StopChanged =
  { readonly ok: true; readonly trade: Trade } | { readonly ok: false; readonly reason: string };

/**
 * «Сохранить стоп» (change hand-stop-over-loss-limit, design.md, decisions 6 and 9): the stop of an open trade is set by
 * hand to `stop`, a price, as typed; the server refuses a trade not open, a stop past the price or half the way to the
 * liquidation with 409 and its text.
 */
export async function setTradeHandStop(id: string, stop: number): Promise<StopChanged> {
  return stopChanged(
    await api.PUT('/api/trades/{id}/stop', { params: { path: { id } }, body: { stop } }),
  );
}

/**
 * «Вернуть к риску» (change hand-stop-over-loss-limit, design.md, decisions 4 and 6): the stop set by hand goes back to the
 * stop of the idea and the loss limit of «Риск»; the server refuses a trade without one or whose new stop the price has
 * passed with 409 and its text.
 */
export async function dropTradeHandStop(id: string): Promise<StopChanged> {
  return stopChanged(await api.DELETE('/api/trades/{id}/stop', { params: { path: { id } } }));
}

function stopChanged(result: { data?: Trade; error?: unknown; response: Response }): StopChanged {
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  return { ok: false, reason: reasonsOf(result.error, result.response).join('; ') };
}

/** The plan the window sends: the levels that should stand — not the filled ones — and the trailing stop, or none. */
export interface TradePlan {
  readonly levels: readonly { readonly trigger: number; readonly share: number }[];
  readonly trailingTrigger: number | null;
  readonly trailingDistance: number | null;
}

/** A refusal of one field of the plan: `levels[n]` (n is the index in the levels sent), `levels`, `trailingTrigger`, `trailingDistance`. */
export interface PlanError {
  readonly field: string | null;
  readonly reason: string;
}

/** The answer to «Сохранить план»: the trade, or the reason and the errors of the rows (422). */
export type PlanChanged =
  | { readonly ok: true; readonly trade: Trade }
  | { readonly ok: false; readonly reason: string; readonly errors: readonly PlanError[] };

/**
 * «Сохранить план» (change edit-trade-stop-and-plan, design.md, decision 9): the levels and the trailing stop of an open
 * trade. A state the plan cannot change in is a 409 with its text; the checks of the rows fail with 422 and their fields.
 */
export async function changeTradePlan(id: string, plan: TradePlan): Promise<PlanChanged> {
  const result = await api.PUT('/api/trades/{id}/plan', {
    params: { path: { id } },
    body: { ...plan, levels: [...plan.levels] },
  });
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  const body = (result.error ?? {}) as { errors?: { field?: string | null; reason: string }[] };
  const errors = Array.isArray(body.errors)
    ? body.errors.map((one) => ({ field: one.field ?? null, reason: one.reason }))
    : [];
  return { ok: false, reason: reasonsOf(result.error, result.response).join('; '), errors };
}

/** «Закрыть по рынку»: the close order is written, and the trading Worker sends it. */
export async function closeTrade(id: string): Promise<Acted> {
  return acted(await api.POST('/api/trades/{id}/close', { params: { path: { id } } }));
}

/**
 * «Разобрана»: a trade in «Ошибка» whose position is gone at Bybit is closed «на бирже». With `skipCheck` the owner confirms
 * the position on Bybit closed; the server takes it only when it cannot check (review R1).
 */
export async function resolveTrade(id: string, skipCheck = false): Promise<Acted> {
  return acted(
    await api.POST('/api/trades/{id}/resolve', {
      params: { path: { id }, query: skipCheck ? { unchecked: true } : {} },
    }),
  );
}

function acted(result: { data?: Trade; error?: unknown; response: Response }): Acted {
  if (result.response.ok && result.data) {
    return { ok: true, trade: result.data };
  }

  const body = (result.error ?? {}) as { canSkipCheck?: unknown };
  return {
    ok: false,
    reason: reasonsOf(result.error, result.response).join('; '),
    canSkipCheck: body.canSkipCheck === true,
  };
}

function reasonsOf(error: unknown, response: Response): string[] {
  const body = (error ?? {}) as {
    checks?: EntryCheck[];
    errors?: { reason: string }[];
    detail?: string;
    title?: string;
  };
  if (Array.isArray(body.checks)) {
    return body.checks.map((check) => check.text);
  }

  if (Array.isArray(body.errors)) {
    return body.errors.map((problem) => problem.reason);
  }

  return [body.detail ?? body.title ?? new ApiError(response.status, response.statusText).message];
}

/** The words the broker gives a token it does not take (spec exchange-accounts): the line over «Сделки» leads to «Аккаунты». */
export const tokenRefused = 'Т-Инвест не принимает токен аккаунта';

/**
 * The lines over the table about a trade of a share that the broker leaves loose (spec idea-trades «Парная стоп-заявка
 * снимается»): a stop order still standing at the broker after the trade closed, and a position of the account that no
 * trade opened because the order filled after the trade closed.
 */
export function brokerLines(trade: Trade): readonly string[] {
  if (trade.exchange !== 'tinvest' || (trade.state !== 'closed' && trade.state !== 'cancelled')) {
    return [];
  }

  const lines: string[] = [];
  for (const order of trade.stopOrders ?? []) {
    if (order.status === 'sent') {
      lines.push(
        `У закрытой сделки ${trade.symbol} у брокера ещё стоит стоп-заявка${order.refusal ? ` (${order.refusal})` : ''}; стенд повторяет снятие`,
      );
    } else if (order.status === 'filled' && order.refusal) {
      lines.push(
        `Позиция ${trade.symbol} на счёте «${trade.accountName}» открыта не сделкой: ${order.refusal}. Вход по ${trade.symbol} этим счётом невозможен.`,
      );
    }
  }

  return lines;
}

/** Whether the trade stands in «Ошибка» because the broker does not take the token of its account. */
export const tokenRefusedTrade = (trade: Trade): boolean =>
  trade.state === 'error' && (trade.reason ?? '').startsWith(tokenRefused);

/** The state of a trade in words (spec idea-trades «Состояния сделки»). */
export const tradeStates: Readonly<Record<string, string>> = {
  pending: 'Ждёт входа',
  open: 'Открыта',
  closing: 'Закрывается',
  closed: 'Закрыта',
  cancelled: 'Отменена',
  error: 'Ошибка',
};

/** The reason of a close in words (spec idea-trades «Причина закрытия»). */
export const closeReasons: Readonly<Record<string, string>> = {
  target: 'по цели',
  stop: 'по стопу',
  time: 'по сроку',
  manual: 'вручную',
  halt: 'стоп-кран',
  'no-stop': 'без стопа',
  liquidation: 'ликвидирована',
  adl: 'закрыта биржей (ADL)',
  exchange: 'на бирже',
  breakeven: 'в безубыток',
  trailing: 'по трейлингу',
  milestone: 'по рубежу',
  lossLimit: 'по пределу потери',
};

/**
 * What a trade of a plan did not place (change add-profit-protection, spec trade-profit-protection «Фиксация прибыли в
 * „Сделках“»): each level refused or skipped, and the trailing stop refused, as the lines under the table say them.
 */
export function notPlaced(trade: Trade): readonly string[] {
  const coin = trade.symbol.replace(/USDT$/, '');
  const lines = trade.levels
    .filter((level) => level.status === 'rejected')
    .map((level) => {
      const reason = level.refusal ?? 'Bybit отклонил заявку';
      return `${trade.symbol} · рубеж ${String(level.level)} не поставлен: ${reason}${reason.startsWith('меньше минимума') ? ` ${coin}` : ''}`;
    });
  // Cancelled before a close that Bybit refused (review of the main session, finding 7): the trade is open without them.
  for (const level of trade.levels.filter((one) => one.status === 'cancelled')) {
    lines.push(
      `${trade.symbol} · рубеж ${String(level.level)} не стоит: ${level.refusal ?? 'заявка снята'}`,
    );
  }

  if (trade.trailing === 'refused') {
    lines.push(
      `${trade.symbol} · трейлинг не поставлен: ${trade.trailingRefusal ?? 'Bybit отклонил запрос'}. Стоп сделки стоит.`,
    );
  }

  return lines;
}
