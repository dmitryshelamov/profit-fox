import { afterEach, describe, expect, it, vi } from 'vitest';

import { bodiesOf, fakeApi, json } from '@/test/fakeApi';
import { trade } from '@/test/trades';

import { closeReasons, getTrade, moveTradeEnd, previewLossLimit } from './trades';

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
