import { afterEach, describe, expect, it, vi } from 'vitest';

import { bodiesOf, fakeApi, json } from '@/test/fakeApi';
import {
  addPreview,
  manualTrade,
  preview as entryPreview,
  trade,
  tradeAdd,
  tradePage,
} from '@/test/trades';

import {
  addToTrade,
  changeTradePlan,
  closeReasons,
  dropTradeHandStop,
  getTrade,
  listTrades,
  moveTradeEnd,
  openManualTrade,
  previewAdd,
  previewLossLimit,
  previewManualEntry,
  setTradeHandStop,
} from './trades';

// Change add-trade-window, task 5.1 (design.md, decisions 7 and 8): one trade by its id, and «Сохранить срок».
describe('the window of a trade on the API', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('moves the end of a trade and gives the trade', async () => {
    const moved = trade({ until: Date.UTC(2026, 10, 29, 15) });
    const requests = fakeApi({ 'PUT /api/trades/trade-sol/until': () => json(moved) });

    expect(await moveTradeEnd('trade-sol', Date.UTC(2026, 10, 29, 15))).toEqual({
      ok: true,
      trade: moved,
    });
    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/until')).toEqual([
      { until: Date.UTC(2026, 10, 29, 15) },
    ]);
  });

  it('gives the refusal of the server on 409', async () => {
    fakeApi({
      'PUT /api/trades/trade-sol/until': () =>
        json(
          { status: 409, detail: 'Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“.' },
          409,
        ),
    });

    expect(await moveTradeEnd('trade-sol', Date.now())).toEqual({
      ok: false,
      reason: 'Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“.',
      canSkipCheck: false,
    });
  });

  it('reads one trade, and none when it is not there', async () => {
    fakeApi({ 'GET /api/trades/trade-sol': () => json(trade()) });

    expect((await getTrade('trade-sol'))?.symbol).toBe('SOLUSDT');
    expect(await getTrade('missing')).toBeNull();
  });
});

// Change apply-loss-limit-to-open-trades, task 7.1 (design.md, decisions 5 and 6): what a new limit of the loss would do to
// the open trades, and the reason of a close by it.
describe('a new limit of the loss on the API', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('asks for the trades a limit would give another stop and gives them', async () => {
    const rows = [
      {
        tradeId: 't-nes',
        symbol: 'NESUSDT',
        side: 'short',
        stop: 0.3446,
        newStop: 0.3226,
        newSource: 'limit',
        closes: true,
        lossPercent: -5.01,
        priceKnown: true,
      },
    ];
    const requests = fakeApi({
      'GET /api/trades/settings/loss-limit-preview': () => json(rows),
    });

    expect(await previewLossLimit(3)).toEqual(rows);
    expect(new URL(requests[0]!.url).searchParams.get('percent')).toBe('3');
  });

  it('names the close by the limit of the loss', () => {
    expect(closeReasons.lossLimit).toBe('по пределу потери');
  });
});

// Change edit-trade-stop-and-plan, task 7.1 (design.md, decision 9): «Сохранить стоп» and «Сохранить план».
describe('the stop and the plan of a trade on the API', () => {
  afterEach(() => vi.unstubAllGlobals());

  // Change hand-stop-over-loss-limit, task 5.1 (design.md, decisions 6 and 9): the stop set by hand and «Вернуть к риску».
  it('sets the stop by hand and gives the trade', async () => {
    const changed = trade({ stop: 228, stopSource: 'hand' });
    const requests = fakeApi({ 'PUT /api/trades/trade-sol/stop': () => json(changed) });

    expect(await setTradeHandStop('trade-sol', 228)).toEqual({ ok: true, trade: changed });
    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/stop')).toEqual([{ stop: 228 }]);
  });

  it('gives the refusal of the stop by hand on 409', async () => {
    fakeApi({
      'PUT /api/trades/trade-sol/stop': () =>
        json({ status: 409, detail: 'Сделка уже закрывается.' }, 409),
    });

    expect(await setTradeHandStop('trade-sol', 233)).toEqual({
      ok: false,
      reason: 'Сделка уже закрывается.',
    });
  });

  it('takes the stop by hand back to the risk and gives the trade', async () => {
    const back = trade({ stop: 230.28, stopSource: 'limit' });
    const requests = fakeApi({ 'DELETE /api/trades/trade-sol/stop': () => json(back) });

    expect(await dropTradeHandStop('trade-sol')).toEqual({ ok: true, trade: back });
    expect(requests.map((request) => request.method)).toEqual(['DELETE']);
  });

  it('gives the refusal of the return to the risk on 409', async () => {
    fakeApi({
      'DELETE /api/trades/trade-sol/stop': () =>
        json({ status: 409, detail: 'Стоп по «Риску» 97 уже за ценой 96.' }, 409),
    });

    expect(await dropTradeHandStop('trade-sol')).toEqual({
      ok: false,
      reason: 'Стоп по «Риску» 97 уже за ценой 96.',
    });
  });

  it('changes the plan and gives the trade', async () => {
    const changed = trade({ trailingTrigger: 1.5, trailingDistance: 0.7 });
    const requests = fakeApi({ 'PUT /api/trades/trade-sol/plan': () => json(changed) });
    const plan = {
      levels: [{ trigger: 3, share: 30 }],
      trailingTrigger: 1.5,
      trailingDistance: 0.7,
    };

    expect(await changeTradePlan('trade-sol', plan)).toEqual({ ok: true, trade: changed });
    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-sol/plan')).toEqual([plan]);
  });

  it('gives the refusal of the plan on 409', async () => {
    fakeApi({
      'PUT /api/trades/trade-sol/plan': () =>
        json({ status: 409, detail: 'Сделка уже закрывается.' }, 409),
    });

    expect(
      await changeTradePlan('trade-sol', {
        levels: [],
        trailingTrigger: null,
        trailingDistance: null,
      }),
    ).toEqual({ ok: false, reason: 'Сделка уже закрывается.', errors: [] });
  });

  it('gives the errors of the rows on 422', async () => {
    fakeApi({
      'PUT /api/trades/trade-sol/plan': () =>
        json(
          {
            errors: [
              { code: 'passed', reason: 'цена 241.00 уже прошла рубеж 239.79', field: 'levels[0]' },
              { code: 'distance', reason: 'расстояние больше порога', field: 'trailingDistance' },
            ],
          },
          422,
        ),
    });

    expect(
      await changeTradePlan('trade-sol', {
        levels: [{ trigger: 1, share: 50 }],
        trailingTrigger: 1,
        trailingDistance: 2,
      }),
    ).toEqual({
      ok: false,
      reason: 'цена 241.00 уже прошла рубеж 239.79; расстояние больше порога',
      errors: [
        { field: 'levels[0]', reason: 'цена 241.00 уже прошла рубеж 239.79' },
        { field: 'trailingDistance', reason: 'расстояние больше порога' },
      ],
    });
  });
});

// Change add-manual-trades, task 6.1 (design.md, decisions 3–5): the entry by hand, «Без срока» and the trades of a pair.
describe('the entry by hand on the API', () => {
  afterEach(() => vi.unstubAllGlobals());

  const ask = {
    symbol: 'SOLUSDT',
    side: 'long',
    accountId: 'a1',
    amount: 100,
    stop: 233,
    target: null,
    until: Date.UTC(2026, 11, 5, 15),
  } as const;

  it('counts the entry by hand with the typed levels in the body', async () => {
    const preview = entryPreview({ ideaEntry: null, ideaTarget: null });
    const requests = fakeApi({ 'POST /api/trades/manual/preview': () => json(preview) });

    expect(await previewManualEntry(ask)).toEqual(preview);
    expect(await bodiesOf(requests, 'POST', '/api/trades/manual/preview')).toEqual([
      {
        symbol: 'SOLUSDT',
        side: 'long',
        accountId: 'a1',
        amount: 100,
        stop: 233,
        target: null,
        until: Date.UTC(2026, 11, 5, 15),
      },
    ]);
  });

  it('enters by hand and gives the trade, empty fields sent as null', async () => {
    const entered = manualTrade();
    const requests = fakeApi({ 'POST /api/trades/manual': () => json(entered, 201) });

    expect(await openManualTrade({ symbol: 'XRPUSDT', side: 'short' })).toEqual({
      ok: true,
      trade: entered,
    });
    expect(await bodiesOf(requests, 'POST', '/api/trades/manual')).toEqual([
      {
        symbol: 'XRPUSDT',
        side: 'short',
        accountId: null,
        amount: null,
        stop: null,
        target: null,
        until: null,
      },
    ]);
  });

  it('gives the checks that did not pass on 422', async () => {
    fakeApi({
      'POST /api/trades/manual': () =>
        json(
          { checks: [{ code: 'levels', passed: false, text: 'Стоп лонга 240 выше цены 238.42' }] },
          422,
        ),
    });

    expect(await openManualTrade(ask)).toEqual({
      ok: false,
      reasons: ['Стоп лонга 240 выше цены 238.42'],
    });
  });

  it('takes the end of a trade by hand away with clear', async () => {
    const cleared = manualTrade();
    const requests = fakeApi({ 'PUT /api/trades/trade-manual/until': () => json(cleared) });

    expect(await moveTradeEnd('trade-manual', null)).toEqual({ ok: true, trade: cleared });
    expect(await bodiesOf(requests, 'PUT', '/api/trades/trade-manual/until')).toEqual([
      { clear: true },
    ]);
  });

  it('asks for the trades of one pair', async () => {
    const requests = fakeApi({ 'GET /api/trades': tradePage([manualTrade()]) });

    await listTrades(
      'open',
      { sort: { field: 'created', descending: true }, page: 1, pageSize: 50 },
      'SOLUSDT',
    );

    expect(new URL(requests[0]!.url).searchParams.get('symbol')).toBe('SOLUSDT');
  });
});

// Change add-to-trade, task 6.1 (design.md, decision 9): the count of an add and the add.
describe('the add to a trade on the API', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('asks for the count of an add with its sum and gives it', async () => {
    const requests = fakeApi({
      'POST /api/trades/trade-sol/add/preview': () => json(addPreview()),
    });

    expect(await previewAdd('trade-sol', 100)).toEqual(addPreview());
    expect(await bodiesOf(requests, 'POST', '/api/trades/trade-sol/add/preview')).toEqual([
      { amount: 100 },
    ]);
  });

  it('adds and gives the trade with the add', async () => {
    const added = trade({ totalAmount: 205, adds: [tradeAdd()] });
    fakeApi({ 'POST /api/trades/trade-sol/add': () => json(added) });

    expect(await addToTrade('trade-sol', 105)).toEqual({ ok: true, trade: added });
  });

  it('gives the checks that failed on 409', async () => {
    const failed = { code: 'open', passed: false, text: 'Прошлая добавка ещё не исполнилась' };
    fakeApi({ 'POST /api/trades/trade-sol/add': () => json({ checks: [failed] }, 409) });

    expect(await addToTrade('trade-sol', 105)).toEqual({
      ok: false,
      checks: [failed],
      reasons: ['Прошлая добавка ещё не исполнилась'],
    });
  });
});
