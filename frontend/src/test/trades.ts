import type { RiskSettings, RiskState } from '@/api/risk';
import type { AddPreview, EntryPreview, Trade, TradeAdd, TradePage } from '@/api/trades';

import { type FakeRoute, json } from './fakeApi';

/**
 * An open trade of the tests: a long `SOLUSDT` of 100 USDT at 3×, +1.18 USDT now, its end the end of its idea; tests run in
 * UTC+3.
 */
export function trade(overrides: Partial<Trade> = {}): Trade {
  const until = Date.now() + (2 * 60 + 12) * 60_000 + 30_000;
  return {
    id: 'trade-sol',
    ideaId: 'idea-sol',
    exchange: 'bybit',
    currency: 'USDT',
    lot: 1,
    feeEstimated: false,
    feeUnconfirmed: false,
    symbol: 'SOLUSDT',
    side: 'long',
    strategy: 'breakout-long',
    version: 7,
    timeframe: '1h',
    ideaMoment: Date.UTC(2026, 10, 28, 11),
    until,
    ideaUntil: until,
    ideaEntry: 236.1,
    accountId: 'a1',
    accountName: 'Основной',
    amount: 100,
    // The amount with the adds (change add-to-trade): the amount at the entry unless the test gives adds.
    totalAmount: overrides.amount ?? 100,
    adds: [],
    leverage: 3,
    clickPrice: 237.4,
    quantity: 0.4,
    held: 31.65,
    stop: 231.38,
    stopSource: 'idea',
    target: 245.54,
    state: 'open',
    reason: null,
    closeReason: null,
    entryPrice: 237.42,
    exitPrice: null,
    fees: 0,
    funding: 0,
    result: null,
    resultShare: null,
    unrealised: 1.18,
    markedAt: Date.now(),
    createdAt: Date.UTC(2026, 10, 28, 11, 1),
    openedAt: Date.UTC(2026, 10, 28, 11, 1),
    closedAt: null,
    ideaResult: null,
    ideaStop: 231.38,
    stopMoved: false,
    stopRefusal: null,
    limitStop: 230.28,
    breakevenTrigger: null,
    breakevenPrice: null,
    trailingTrigger: null,
    trailingDistance: null,
    activeStop: 231.38,
    breakeven: false,
    levels: [],
    trailing: null,
    trailingRefusal: null,
    heldShare: null,
    manual: false,
    ...overrides,
  };
}

/**
 * An open trade by hand without an idea (change add-manual-trades): a long `SOLUSDT` of 100 USDT at 3× clicked at 238.42,
 * no end, the stop at the limit of 3 % and no target, unless the test gives others.
 */
export function manualTrade(overrides: Partial<Trade> = {}): Trade {
  return trade({
    id: 'trade-manual',
    ideaId: null,
    strategy: null,
    version: null,
    timeframe: null,
    ideaMoment: null,
    until: null,
    ideaUntil: null,
    ideaEntry: null,
    clickPrice: 238.42,
    entryPrice: 238.42,
    stop: 231.27,
    stopSource: 'limit',
    ideaStop: null,
    limitStop: 231.27,
    activeStop: 231.27,
    target: null,
    manual: true,
    ...overrides,
  });
}

/** A page of trades; the counts of the tabs are those of the rows unless given. */
export function tradePage(
  items: readonly Trade[],
  counts: {
    open?: number;
    closed?: number;
    closedResult?: number;
    closedFees?: number;
    openUnrealised?: number;
    shareClosedResult?: number;
    shareClosedFees?: number;
    shareOpenUnrealised?: number;
    sessionOpen?: boolean;
    opens?: number;
  } = {},
): FakeRoute {
  return () =>
    json({
      items: [...items],
      total: items.length,
      page: 1,
      pageSize: 50,
      open: counts.open ?? items.length,
      closed: counts.closed ?? 0,
      closedResult: counts.closedResult ?? 0,
      closedFees: counts.closedFees ?? 0,
      openUnrealised: counts.openUnrealised ?? 0,
      shareClosedResult: counts.shareClosedResult ?? 0,
      shareClosedFees: counts.shareClosedFees ?? 0,
      shareOpenUnrealised: counts.shareOpenUnrealised ?? 0,
      ...(counts.sessionOpen === undefined ? {} : { sessionOpen: counts.sessionOpen }),
      ...(counts.opens === undefined ? {} : { opens: counts.opens }),
    } satisfies TradePage);
}

/** The state of the risk module with limits set: −4.20 of −50, 2 of 5 trades, 300 of 1 000 USDT, a Worker and one stream. */
export function riskState(overrides: Partial<RiskState> = {}): RiskState {
  return {
    limitsSet: true,
    missing: [],
    dayLoss: 4.2,
    daySum: -4.2,
    dayLimit: 50,
    dayFrom: Date.UTC(2026, 10, 28),
    openTrades: 2,
    maxOpenTrades: 5,
    openAmount: 300,
    maxTotalAmount: 1000,
    halt: { haltedAt: null, loss: null, limit: null, notClosed: [], liftedAt: null },
    traderAlive: true,
    trader: 'worker-a',
    accounts: 1,
    bybitAccounts: 1,
    streamed: 1,
    polled: [],
    exchange: 'bybit',
    currency: 'USDT',
    exchangeAccounts: 1,
    tradingEnabled: true,
    shortsEnabled: true,
    ...overrides,
  };
}

/**
 * The state of the risk module of T-Invest with limits set (roubles): −1 200 of −5 000, 1 of 5 trades, 9 201 of 100 000, the
 * main session open, one account of T-Invest.
 */
export function shareRiskState(overrides: Partial<RiskState> = {}): RiskState {
  return riskState({
    exchange: 'tinvest',
    currency: 'RUB',
    dayLoss: 1200,
    daySum: -1200,
    dayLimit: 5000,
    openTrades: 1,
    maxOpenTrades: 5,
    openAmount: 9201,
    maxTotalAmount: 100000,
    accounts: 1,
    bybitAccounts: 0,
    exchangeAccounts: 1,
    sessionOpen: true,
    ...overrides,
  });
}

/** The set of T-Invest as saved: roubles, no leverage, a fee of 0.05 % a side. */
export function shareSettings(overrides: Partial<RiskSettings> = {}): RiskSettings {
  return riskSettings({
    defaultAccountId: 'a9',
    defaultAmount: 10000,
    leverage: null,
    maxAmount: 20000,
    maxOpenTrades: 5,
    maxTotalAmount: 100000,
    maxLossPercent: 3,
    maxDayLoss: 5000,
    feePercent: 0.05,
    ...overrides,
  });
}

/**
 * An open long `SBER` of 3 lots of 10 shares worth 9 201 ₽ at 306.70, stop 298.00, target 318.00, 90 minutes of trading time
 * left, with the stop and the target standing at the broker.
 */
export function shareTrade(overrides: Partial<Trade> = {}): Trade {
  return trade({
    id: 'trade-sber',
    ideaId: 'idea-sber',
    symbol: 'SBER',
    exchange: 'tinvest',
    currency: 'RUB',
    company: 'Сбер Банк',
    lot: 10,
    accountId: 'a9',
    accountName: 'Акции',
    amount: 9201,
    totalAmount: overrides.amount ?? 9201,
    leverage: 1,
    clickPrice: 306.7,
    quantity: 30,
    held: 9201,
    entryPrice: 306.7,
    stop: 298,
    stopSource: 'idea',
    target: 318,
    ideaStop: 298,
    limitStop: 297.5,
    activeStop: 298,
    unrealised: 120,
    tradingLeft: 90 * 60_000,
    stopOrders: [
      { kind: 'stop', price: 298, quantity: 30, status: 'sent', refusal: null },
      { kind: 'target', price: 318, quantity: 30, status: 'sent', refusal: null },
    ],
    ...overrides,
  });
}

/** The settings of the tests: 3×, 100 USDT, limits 200 / 5 / 1 000 / 3 % / 50, the defaults of time and attempts. */
export function riskSettings(overrides: Partial<RiskSettings> = {}): RiskSettings {
  return {
    defaultAccountId: 'a1',
    defaultAmount: 100,
    leverage: 3,
    maxAmount: 200,
    maxOpenTrades: 5,
    maxTotalAmount: 1000,
    maxLossPercent: 3,
    maxDayLoss: 50,
    expiryMarginMinutes: 1,
    entryWaitSeconds: 30,
    stopAttempts: 3,
    savedAt: Date.UTC(2026, 10, 28, 11, 20),
    profitProtection: false,
    ...overrides,
  };
}

/** The settings of a fresh bench: no limits, the defaults of time and attempts. */
export function emptySettings(): RiskSettings {
  return riskSettings({
    defaultAccountId: null,
    defaultAmount: null,
    leverage: null,
    maxAmount: null,
    maxOpenTrades: null,
    maxTotalAmount: null,
    maxLossPercent: null,
    maxDayLoss: null,
    savedAt: null,
  });
}

const passed = (code: string, text: string) => ({ code, passed: true, text });

/** The count of an entry of the long idea `SOLUSDT` at 237.40 for 100 USDT with every check passed. */
export function preview(overrides: Partial<EntryPreview> = {}): EntryPreview {
  return {
    side: 'long',
    price: 237.4,
    amount: 100,
    leverage: 3,
    quantity: 0.4,
    value: 94.96,
    margin: 31.65,
    ideaEntry: 236.1,
    ideaStop: 231.38,
    ideaTarget: 245.54,
    stop: 231.38,
    stopSource: 'idea',
    limitStop: 230.28,
    exchange: 'bybit',
    currency: 'USDT',
    untilKnown: true,
    stopDistance: -0.0254,
    target: 245.54,
    targetDistance: 0.0343,
    lossAtStop: -2.51,
    profitAtTarget: 3.16,
    liquidation: 159.5,
    needed: 33.4,
    until: Date.UTC(2026, 10, 28, 15),
    accountId: 'a1',
    accountName: 'Основной',
    free: 1250.4,
    checks: [
      passed('amount', 'Сумма не больше 200 USDT'),
      passed('total', 'В сделках 300 из 1 000 USDT'),
      passed('position', 'По SOLUSDT сделок и позиций нет'),
      passed('margin', 'Аккаунт в режиме изолированной маржи'),
      passed('open', 'Открытых сделок 2 из 5'),
      passed('free', 'Свободных USDT хватает'),
      passed('liquidation', 'Стоп ближе ликвидации (≈ 159.5)'),
    ],
    passed: true,
    profitPlan: {
      state: 'off',
      breakevenTrigger: null,
      breakevenTriggerPrice: null,
      breakevenPrice: null,
      levels: [],
      trailingTrigger: null,
      trailingDistance: null,
      trailingActivePrice: null,
      trailingDistancePrice: null,
    },
    ...overrides,
  };
}

/**
 * The count of an add of 100 USDT to the open long `SOLUSDT` of 100 USDT entered at 237.42, at 241.00 (change add-to-trade,
 * board 25): the mean 239.21, the stop of the idea 231.38 pulled to 232.04 by the limit of 3 % from it, every check passed.
 */
export function addPreview(overrides: Partial<AddPreview> = {}): AddPreview {
  return {
    side: 'long',
    price: 241,
    amount: 100,
    leverage: 3,
    quantity: 0.4,
    value: 96.4,
    margin: 32.13,
    amountBefore: 100,
    amountAfter: 200,
    heldBefore: 0.4,
    heldAfter: 0.8,
    averageBefore: 237.42,
    averageAfter: 239.21,
    stopBefore: 231.38,
    stopSourceBefore: 'idea',
    stopAfter: 232.04,
    stopSourceAfter: 'limit',
    lossLimit: 3,
    lossAtStopGross: -5.74,
    lossAtStop: -5.94,
    target: 245.54,
    profitAtTarget: 4.85,
    liquidation: 160.67,
    needed: 33.44,
    amountLeft: 200,
    levels: [],
    free: 412.5,
    checks: [
      passed('open', 'Сделка открыта, ждущей добавки нет'),
      passed('amount', 'Сумма на сделку 200 из 300 USDT'),
      passed('total', 'В сделках 500 из 1 000 USDT'),
      passed('free', 'Свободно 412.50 USDT, залог добавки с комиссиями 33.44'),
      passed('time', 'До срока сделки 2 ч 12 мин, запас 1 мин'),
      passed('liquidation', 'Стоп 232.04 ближе половины пути до ликвидации'),
    ],
    passed: true,
    ...overrides,
  };
}

/** An add of a trade: 105 USDT written at 13:48 of 29.11 and waiting for its fills, unless the test gives others. */
export function tradeAdd(overrides: Partial<TradeAdd> = {}): TradeAdd {
  return {
    at: Date.UTC(2026, 10, 29, 10, 48),
    amount: 105,
    quantity: 0.4,
    price: null,
    state: 'pending',
    reason: null,
    ...overrides,
  };
}
