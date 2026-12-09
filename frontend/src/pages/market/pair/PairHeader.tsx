import { Link } from '@tanstack/react-router';

import type { MarketPair } from '@/api/market';
import { isInstrumentKind, kindWords } from '@/modules/instrument-kind/useInstrumentKind';
import { PairTradeMark } from '@/pages/trades/ManualEntry';
import { Badge } from '@/shared/ui/Badge';
import { useNow } from '@/shared/ui/useNow';

import {
  amountIn,
  amountText,
  changeText,
  priceIn,
  rateText,
  signTone,
  tradingText,
} from '../format';

/** The time to the next payment as «01:27:55»; a dash when it is not known. */
export function untilPayment(next: number | null | undefined, now: number): string {
  if (next === null || next === undefined) {
    return '—';
  }

  const left = Math.max(0, Math.floor((next - now) / 1000));
  const parts = [Math.floor(left / 3600), Math.floor((left % 3600) / 60), left % 60];
  return parts.map((part) => String(part).padStart(2, '0')).join(':');
}

/**
 * The header of the page of a pair (spec market-overview «Страница пары»): the symbol, its kind and its market, and the
 * figures of the pair — the price with its change, the turnover, the open interest, funding and the time to the payment;
 * a share of MOEX has its lot, its short and its trading instead.
 */
export function PairHeader({
  symbol,
  pair,
  problem,
}: {
  readonly symbol: string;
  readonly pair: MarketPair | undefined;
  readonly problem: string | null;
}) {
  const now = useNow();
  const figure = (title: string, value: string, tone = 'text-text', extra?: string) => (
    <div className="flex flex-col gap-1">
      <span className="text-[11px] font-semibold text-muted uppercase">{title}</span>
      <span className={`font-mono text-[16px] ${tone}`} aria-label={title}>
        {value}
        {extra !== undefined && <span className="ml-2 text-[12px]">{extra}</span>}
      </span>
    </div>
  );

  return (
    <header className="flex flex-wrap items-end justify-between gap-6">
      <div className="flex flex-col gap-1">
        <Link to="/market" className="text-[12px] text-muted hover:text-text">
          ← Рынок
        </Link>
        <span className="flex items-center gap-3">
          <h1 className="font-mono text-[22px] font-bold">{symbol}</h1>
          {pair && isInstrumentKind(pair.kind) && (
            // The kind of the pair, a quiet word as the captions of the figures (change add-instrument-kind-filter).
            <span aria-label="Вид пары" className="text-[12px] text-muted">
              {kindWords[pair.kind].one}
            </span>
          )}
          <Badge tone="muted">{pair?.share ? 'акция · MOEX' : 'бессрочный · Bybit'}</Badge>
          {pair && !pair.share && <PairTradeMark symbol={symbol} />}
        </span>
        {pair?.share?.name && (
          <span aria-label="Название" className="text-[13px] text-muted">
            {pair.share.name}
          </span>
        )}
      </div>
      {problem !== null && (
        <p role="alert" className="text-err">
          {problem}
        </p>
      )}
      {pair && (
        <div className="flex flex-wrap items-end gap-10">
          <div className="flex flex-col gap-1">
            <span className="text-[11px] font-semibold text-muted uppercase">Цена</span>
            <span className="font-mono text-[16px]" aria-label="Цена">
              {priceIn(pair.price, pair.currency)}
              <span className={`ml-2 text-[12px] ${signTone(pair.change24h)}`}>
                {changeText(pair.change24h)} за 24 ч
              </span>
            </span>
          </div>
          {figure('Оборот 24 ч', amountIn(pair.turnover24h, pair.currency))}
          {pair.share ? (
            // A share has no open interest and no funding (change add-moex-shares): its lot, its short and its trading.
            <>
              {figure('Лот', `${Number(pair.share.lot)} шт`)}
              {figure('Шорт', pair.share.shortEnabled ? 'шорт разрешён' : 'шорт запрещён')}
              {figure(
                'Торги',
                tradingText(pair.trading),
                pair.trading?.open ? 'text-ok' : 'text-muted',
              )}
            </>
          ) : (
            <>
              {figure('OI', amountText(pair.openInterestUsdt))}
              {figure('Фандинг', rateText(pair.fundingRate), 'text-warn')}
              {figure(
                'До выплаты',
                untilPayment(pair.nextFunding == null ? null : Number(pair.nextFunding), now),
              )}
            </>
          )}
        </div>
      )}
    </header>
  );
}
