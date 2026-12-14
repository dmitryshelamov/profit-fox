import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';

import { riskRefreshMs } from '@/api/risk';
import { listTrades, tradesKey } from '@/api/trades';
import { useRiskState } from '@/pages/risk/useRiskState';
import { Badge } from '@/shared/ui/Badge';

import { ManualEntryDialog } from './ManualEntryDialog';
import { entryBlock } from './TradeCell';

/**
 * «Лонг» and «Шорт» of the page of a pair of Bybit (change add-manual-trades, design.md, decision 6; spec manual-trades
 * «Кнопки „Лонг“ и „Шорт“»): each opens the window of the entry by hand into its side. Both are disabled with the reason in
 * their hint when the state of the risk module alone forbids an entry — the emergency stop, the limits, the accounts, the
 * trading Worker. A trade of the pair does not disable them: one trade a pair is per account, and the window checks it.
 */
export function ManualEntryButtons({ symbol }: { readonly symbol: string }) {
  const risk = useRiskState('bybit');
  const [side, setSide] = useState<'long' | 'short' | null>(null);
  const reason = entryBlock(risk.data, risk.isError ? 'error' : 'pending');
  // Filled in the colours of the sides, as the mockup draws them; otherwise the look of a button of the bench.
  const look = (tone: string) =>
    `inline-flex h-8 min-w-[88px] shrink-0 cursor-pointer items-center justify-center rounded-md px-3 text-[13px] font-semibold whitespace-nowrap text-on-accent transition-colors enabled:hover:brightness-110 disabled:cursor-not-allowed disabled:opacity-45 ${tone}`;
  return (
    <span className="flex items-center gap-2">
      <button
        type="button"
        className={look('bg-ok')}
        title={reason ?? undefined}
        disabled={reason !== null}
        onClick={() => setSide('long')}
      >
        Лонг
      </button>
      <button
        type="button"
        className={look('bg-err')}
        title={reason ?? undefined}
        disabled={reason !== null}
        onClick={() => setSide('short')}
      >
        Шорт
      </button>
      {side !== null && (
        <ManualEntryDialog symbol={symbol} side={side} onClose={() => setSide(null)} />
      )}
    </span>
  );
}

/**
 * «в сделке» beside the symbol of a pair a trade holds (spec manual-trades «По паре уже есть сделка»): a link to the window of
 * that trade; nothing while no trade holds the pair.
 */
export function PairTradeMark({ symbol }: { readonly symbol: string }) {
  const held = useQuery({
    queryKey: [...tradesKey, 'pair', symbol],
    queryFn: () =>
      listTrades(
        'open',
        { sort: { field: 'created', descending: true }, page: 1, pageSize: 50 },
        symbol,
      ),
    refetchInterval: riskRefreshMs,
    retry: false,
  });
  const trade = held.data?.items[0];
  return trade ? (
    <Link to="/trades" search={{ trade: trade.id }} aria-label={`Сделка ${symbol}`}>
      <Badge tone="run">в сделке</Badge>
    </Link>
  ) : null;
}
