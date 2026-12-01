import { useState } from 'react';

import type { Idea } from '@/api/ideas';
import type { RiskState } from '@/api/risk';
import { tradeStates } from '@/api/trades';
import { useRiskState } from '@/pages/risk/useRiskState';
import { Badge } from '@/shared/ui/Badge';
import { Button } from '@/shared/ui/Button';

import { EntryDialog } from './EntryDialog';
import { opensWords } from './format';

/**
 * Why an entry into a pair of Bybit is impossible by the state of the risk module alone (spec idea-trades «Кнопка „Войти“ у
 * идеи»), or none: no request to the exchange is made for it.
 */
export function entryBlock(
  state: RiskState | undefined,
  reading: 'pending' | 'error' | 'ready',
): string | null {
  if (state === undefined) {
    return reading === 'error' ? 'не удалось прочитать состояние риска' : 'читаем состояние риска';
  }

  if (state.halt.haltedAt !== null && state.halt.haltedAt !== undefined) {
    return 'вход запрещён стоп-краном';
  }

  if (!state.limitsSet) {
    return 'задайте пределы в разделе «Риск»';
  }

  if (Number(state.accounts) === 0) {
    return 'добавьте аккаунт в «Аккаунтах»';
  }

  // An idea of a pair of Bybit is entered by an account of Bybit only (change add-tinvest-accounts, spec exchange-accounts
  // «Только аккаунт Т-Инвест»).
  if (Number(state.bybitAccounts) === 0) {
    return 'добавьте аккаунт Bybit в «Аккаунтах»';
  }

  return state.traderAlive ? null : 'нет торгового Worker’а: вход некому отправить';
}

/**
 * Why an entry into a share is impossible by the state of the risk module of T-Invest alone (change take-moex-idea-trades,
 * spec idea-trades «Кнопка „Войти“ у идеи акции»), or none: the switches of the server, the account, the limits, the halt
 * of T-Invest — a halt of Bybit is not here —, the shorts for a short and the main session.
 */
export function shareEntryBlock(
  state: RiskState | undefined,
  reading: 'pending' | 'error' | 'ready',
  side: string,
  now: number,
): string | null {
  if (state === undefined) {
    return reading === 'error' ? 'не удалось прочитать состояние риска' : 'читаем состояние риска';
  }

  if (!state.tradingEnabled) {
    return 'торговля по акциям выключена на сервере';
  }

  if (Number(state.exchangeAccounts) === 0) {
    return 'добавьте аккаунт Т-Инвест в «Аккаунтах»';
  }

  if (!state.limitsSet) {
    return 'задайте пределы Т-Инвест в разделе «Риск»';
  }

  if (state.halt.haltedAt !== null && state.halt.haltedAt !== undefined) {
    return 'вход по акциям запрещён стоп-краном Т-Инвест';
  }

  if (side === 'short' && !state.shortsEnabled) {
    return 'шорты по акциям выключены на сервере';
  }

  if (state.sessionOpen === false) {
    return state.opens === null || state.opens === undefined
      ? 'основная сессия закрыта'
      : `основная сессия закрыта, откроется ${opensWords(state.opens, now)}`;
  }

  return state.traderAlive ? null : 'нет торгового Worker’а: вход некому отправить';
}

/**
 * The column «Сделка» of the tables of ideas (spec idea-trades «Кнопка „Войти“ у идеи»): the state of the trade of the
 * idea, or «Войти» of an open idea — disabled with the reason in its hint — which opens the entry dialog. A click in it
 * is not a click on the row.
 */
export function TradeCell({ idea }: { readonly idea: Idea }) {
  const share = idea.exchange === 'tinvest';
  const risk = useRiskState(share ? 'tinvest' : 'bybit');
  const [entering, setEntering] = useState(false);
  const trade = idea.trade;
  if (trade) {
    return (
      <Badge tone={['pending', 'open', 'closing'].includes(trade.state) ? 'run' : 'muted'}>
        {['pending', 'open', 'closing'].includes(trade.state)
          ? 'в сделке'
          : (tradeStates[trade.state] ?? trade.state).toLowerCase()}
      </Badge>
    );
  }

  if (idea.state !== 'open') {
    return null;
  }

  // An idea of a share reads the risk of T-Invest, an idea of a pair the risk of Bybit: a halt of one does not shut the other.
  const reading = risk.isError ? 'error' : 'pending';
  const reason = share
    ? shareEntryBlock(risk.data, reading, idea.side, Date.now())
    : entryBlock(risk.data, reading);
  return (
    <span className="font-sans" onClick={(event) => event.stopPropagation()}>
      <Button
        variant="primary"
        size="sm"
        aria-label={`Войти ${idea.symbol}`}
        title={reason ?? undefined}
        disabled={reason !== null}
        onClick={() => setEntering(true)}
      >
        Войти
      </Button>
      {entering && <EntryDialog idea={idea} onClose={() => setEntering(false)} />}
    </span>
  );
}
