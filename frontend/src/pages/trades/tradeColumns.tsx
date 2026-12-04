import { Link } from '@tanstack/react-router';

import { closeReasons, type Trade, tradeStates } from '@/api/trades';
import { SideBadge } from '@/pages/ideas/ideaColumns';
import {
  changeText,
  leftText,
  momentText,
  priceWords,
  signedAmount,
  signTone,
  tradingLeftText,
} from '@/pages/market/format';
import { zoneLabel } from '@/shared/time';
import { Badge, type BadgeTone } from '@/shared/ui/Badge';
import { Button } from '@/shared/ui/Button';
import type { PagedColumn } from '@/shared/ui/PagedTable';

import {
  amountWords,
  lotsWords,
  moneyWords,
  plainPercent,
  signedIn,
  signedPercent,
} from './format';

const stateTone: Record<string, BadgeTone> = {
  pending: 'run',
  open: 'ok',
  closing: 'warn',
  error: 'err',
  closed: 'muted',
  cancelled: 'muted',
};

export function StateBadge({ state }: { readonly state: string }) {
  return <Badge tone={stateTone[state] ?? 'muted'}>{tradeStates[state] ?? state}</Badge>;
}

const closeTone: Record<string, string> = {
  target: 'text-ok',
  trailing: 'text-ok',
  milestone: 'text-ok',
  stop: 'text-err',
  liquidation: 'text-err',
  adl: 'text-err',
  halt: 'text-warn',
};

/** Whether the trade is one of a share of MOEX through T-Invest: roubles, lots, no leverage (change take-moex-idea-trades). */
export const isShare = (trade: Pick<Trade, 'exchange'>): boolean => trade.exchange === 'tinvest';

/** The count of lots of a share trade: its quantity in shares over the lot. */
export function lotsOf(trade: Trade): number {
  const lot = Number(trade.lot);
  return lot > 0 ? Math.round(Number(trade.quantity) / lot) : 0;
}

/** The ticker of a share trade with the name of its company under it; a pair is its symbol alone. */
export function SymbolWords({ trade }: { readonly trade: Trade }) {
  return isShare(trade) && trade.company ? (
    <span className="flex flex-col">
      <span>{trade.symbol}</span>
      <span className="font-sans text-[11px] font-normal text-muted">{trade.company}</span>
    </span>
  ) : (
    <>{trade.symbol}</>
  );
}

/** The result of an open trade now: in the currency of the trade and the share of the amount. */
export function nowOf(trade: Trade) {
  if (trade.unrealised === null || trade.unrealised === undefined) {
    return <span className="text-faint">—</span>;
  }

  const percent = (Number(trade.unrealised) / Number(trade.totalAmount)) * 100;
  return (
    <span className={`flex flex-col items-end ${signTone(trade.unrealised)}`}>
      <span>{signedIn(trade.unrealised, trade.currency)}</span>
      <span className="text-xs">{signedPercent(percent)}</span>
    </span>
  );
}

/**
 * The page of the pair of a trade on the timeframe of its idea with the idea chosen: where the name of the pair in a row and
 * «График пары» in the window lead (change add-trade-window, design.md, decision 10). A trade by hand opens its pair on `1h`
 * with no idea chosen (change add-manual-trades, design.md, decision 5).
 */
export function pairPlace(trade: Trade) {
  return {
    to: '/market/$symbol',
    params: { symbol: trade.symbol },
    search:
      trade.manual || trade.ideaId === null || trade.ideaId === undefined
        ? { timeframe: '1h' }
        : { timeframe: trade.timeframe ?? '1h', idea: trade.ideaId },
  } as const;
}

const pair: PagedColumn<Trade> = {
  key: 'symbol',
  title: 'Пара',
  text: true,
  className: 'font-mono font-semibold',
  // A click on the name is not a click on the row: the row opens the window of the trade.
  cell: (trade) => (
    <Link
      {...pairPlace(trade)}
      className="hover:underline"
      onClick={(event) => event.stopPropagation()}
    >
      <SymbolWords trade={trade} />
    </Link>
  ),
};
const account: PagedColumn<Trade> = {
  key: 'account',
  title: 'Аккаунт',
  text: true,
  className: 'text-muted',
  cell: (trade) => trade.accountName,
};
const idea: PagedColumn<Trade> = {
  key: 'strategy',
  title: 'Идея',
  text: true,
  // A trade by hand has no idea: «вручную» and «без идеи» in its place (change add-manual-trades, design.md, decision 6).
  cell: (trade) =>
    trade.manual ? (
      <span className="flex flex-col font-mono">
        <span>вручную</span>
        <span className="font-sans text-xs text-muted">без идеи</span>
      </span>
    ) : (
      <span className="flex flex-col font-mono">
        <span>{trade.strategy}</span>
        <span className="text-xs text-muted">
          v{String(trade.version)} · {trade.timeframe}
        </span>
      </span>
    ),
};
const side: PagedColumn<Trade> = {
  key: 'side',
  title: 'Сторона',
  text: true,
  cell: (trade) => <SideBadge side={trade.side} />,
};
/** The amount and the leverage of a trade: `100 · 3×`; of a share the amount in roubles and the lots: `3 690 ₽ · 3 лота`. */
export function amountText(trade: Trade): string {
  return isShare(trade)
    ? `${moneyWords(trade.amount, trade.currency)} · ${lotsWords(lotsOf(trade))}`
    : `${Number(trade.totalAmount)} · ${String(trade.leverage)}×`;
}

/** An add of the trade waits for its fills or is sent: the row gives no «Добавить» until it is filled or cancelled. */
export const addWaits = (trade: Trade): boolean =>
  trade.adds.some((add) => add.state === 'pending' || add.state === 'sent');

/** The amount at the entry and of the adds of a trade that has adds: «вход 100 + добавки 105» (change add-to-trade). */
export function addsText(trade: Trade): string | null {
  const added = Number(trade.totalAmount) - Number(trade.amount);
  // One add, as on board 33, is «добавка»; more of them are «добавки».
  const counted = trade.adds.filter(
    (add) => add.state === 'pending' || add.state === 'sent' || add.state === 'filled',
  );
  const word = counted.length > 1 ? 'добавки' : 'добавка';
  return added > 0 ? `вход ${amountWords(trade.amount)} + ${word} ${amountWords(added)}` : null;
}

/**
 * The amount of a trade that holds its pair with the share of the position left after its levels sold (change
 * add-profit-protection). The window of the trade shows the same cell (change add-trade-window, design.md, decision 11).
 */
export function openAmountCell(trade: Trade) {
  const share =
    trade.heldShare === null || trade.heldShare === undefined ? null : Number(trade.heldShare);
  const text = amountText(trade);
  const left = share !== null && share > 0 && share < 1 ? share : null;
  const adds = isShare(trade) ? null : addsText(trade);
  return left !== null || adds !== null ? (
    <span className="flex flex-col items-end">
      <span>{text}</span>
      {adds !== null && <span className="font-sans text-[11px] text-muted">{adds}</span>}
      {left !== null && (
        <span className="font-sans text-[11px] text-muted">
          осталось {plainPercent(left * 100)} %
        </span>
      )}
    </span>
  ) : (
    text
  );
}

/** The share of the click price a stop at the loss limit is away, `3`; null when the stop of the trade is not the limit's. */
export function limitPercent(trade: Trade): string | null {
  const reference = Number(trade.clickPrice);
  return !trade.breakeven && trade.stopSource === 'limit' && reference > 0
    ? plainPercent((Math.abs(Number(trade.stop) - reference) / reference) * 100)
    : null;
}

/**
 * The stop in force: the breakeven marked «в ноль», or the stop of the trade with «по пределу N %» when the limit gave it and
 * «руками» when the owner set it in the window (change hand-stop-over-loss-limit, design.md, decision 9).
 */
export function stopCell(trade: Trade) {
  const limit = limitPercent(trade);
  return (
    <span className="flex flex-col items-end">
      <span className="text-err">
        {priceWords(trade.breakeven ? trade.activeStop : trade.stop)}
      </span>
      {trade.breakeven && <span className="font-sans text-[11px] text-ok">в ноль</span>}
      {limit !== null && (
        <span className="font-sans text-[11px] text-warn">по пределу {limit} %</span>
      )}
      {!trade.breakeven && trade.stopSource === 'hand' && (
        <span className="font-sans text-[11px] text-warn">руками</span>
      )}
    </span>
  );
}

/** The target with the levels filled of those placed (change add-profit-protection). */
export function targetCell(trade: Trade) {
  // A level skipped, refused or cancelled — before a close Bybit refused — does not stand.
  const placed = trade.levels.filter(
    (level) => level.status !== 'rejected' && level.status !== 'cancelled',
  );
  const filled = placed.filter((level) => level.status === 'filled').length;
  const target =
    trade.target === null || trade.target === undefined ? (
      <span className="text-faint">—</span>
    ) : (
      <span className="text-ok">{priceWords(trade.target)}</span>
    );
  return placed.length === 0 ? (
    target
  ) : (
    <span className="flex flex-col items-end">
      {target}
      <span className="font-sans text-[11px] text-muted">
        рубежи {filled} из {placed.length}
      </span>
    </span>
  );
}

/** How a closed trade ended, or why a cancelled one did not enter. */
export function exitReasonCell(trade: Trade) {
  return trade.state === 'cancelled' ? (
    <span className="text-faint">отменена{trade.reason ? ` · ${trade.reason}` : ''}</span>
  ) : (
    <span className={closeTone[trade.closeReason ?? ''] ?? 'text-muted'}>
      {closeReasons[trade.closeReason ?? ''] ?? '—'}
    </span>
  );
}

/**
 * Whether the end of the trade is not the end of its idea: the owner moved it (change add-trade-window). A trade by hand has
 * no idea to move its end off (change add-manual-trades).
 */
export function endMoved(trade: Trade): boolean {
  return !trade.manual && Number(trade.until) !== Number(trade.ideaUntil);
}

/** The name of a row of the lists: the pair, the strategy and the timeframe — a trade by hand has none, «вручную» in place. */
export const tradeRowLabel = (trade: Trade): string =>
  trade.manual
    ? `${trade.symbol} вручную`
    : `${trade.symbol} ${String(trade.strategy)} ${String(trade.timeframe)}`;

/** A trade by hand without an end: no end closes it (change add-manual-trades, design.md, decision 4). */
export const endless = (trade: Trade): boolean => trade.until === null || trade.until === undefined;

const amount: PagedColumn<Trade> = {
  key: 'amount',
  title: 'Сумма · плечо',
  numeric: true,
  cell: amountText,
};

const openAmount: PagedColumn<Trade> = { ...amount, cell: openAmountCell };

/**
 * The state of a trade with what it waits for (spec idea-trades «Закрытие вне основной сессии»): a close written outside
 * the main session says «ждёт открытия основной сессии» with the time the server names.
 */
export function stateCell(trade: Trade) {
  return trade.waiting ? (
    <span className="flex flex-col items-start gap-1">
      <StateBadge state={trade.state} />
      <span className="max-w-[170px] font-sans text-[11px] whitespace-normal text-warn">
        {trade.waiting}
      </span>
    </span>
  ) : (
    <StateBadge state={trade.state} />
  );
}

/**
 * The time left of an open trade: the end of its idea, or for a share the trading time left — with «сессия закрыта» when the
 * main session is closed and the clock of the end does not run (spec idea-trades «Открытая сделка по акции»).
 */
export function leftCell(trade: Trade, now: number, sessionOpen: boolean | null | undefined) {
  if (isShare(trade)) {
    const left = trade.tradingLeft;
    return (
      <span className="flex flex-col items-end font-sans">
        <span>
          {left === null || left === undefined
            ? leftText(Number(trade.until) - now)
            : tradingLeftText(Number(left))}
        </span>
        {sessionOpen === false && <span className="text-[11px] text-warn">сессия закрыта</span>}
      </span>
    );
  }

  // «срок изменён» once the owner moved the end of the trade off the end of its idea (change add-trade-window).
  return (
    <span className="flex flex-col items-end font-sans">
      <span>{endless(trade) ? 'без срока' : leftText(Number(trade.until) - now)}</span>
      {endMoved(trade) && <span className="text-[11px] text-warn">срок изменён</span>}
    </span>
  );
}

/** The marks of the fee of a trade: «комиссия уточняется» while the broker has not named it, «не подтверждена» after three days. */
export function FeeMarks({ trade }: { readonly trade: Trade }) {
  return (
    <>
      {trade.feeUnconfirmed ? (
        <span className="font-sans text-[11px] text-warn">комиссия не подтверждена брокером</span>
      ) : (
        trade.feeEstimated && (
          <span className="font-sans text-[11px] text-warn">комиссия уточняется</span>
        )
      )}
    </>
  );
}

/** The carry charge of a share trade, the funding of Bybit in the place of a share: `28.00 ₽`; none when it is nought. */
export const carryText = (trade: Trade): string | null =>
  isShare(trade) && Number(trade.funding) !== 0
    ? `${Math.abs(Number(trade.funding)).toFixed(2)} ₽`
    : null;

/** The columns of the open trades; `actions` draws the button of a row (spec idea-trades «Раздел „Сделки“»). */
export function openTradeColumns(
  now: number,
  onClose: (trade: Trade) => void,
  onResolve: (trade: Trade) => void,
  resolving: string | null = null,
  sessionOpen: boolean | null | undefined = undefined,
  onAdd?: (trade: Trade) => void,
): readonly PagedColumn<Trade>[] {
  return [
    pair,
    account,
    idea,
    side,
    openAmount,
    {
      key: 'entry',
      title: 'Вход',
      numeric: true,
      cell: (trade) => priceWords(trade.entryPrice),
    },
    { key: 'stop', title: 'Стоп', numeric: true, cell: stopCell },
    { key: 'target', title: 'Цель', numeric: true, cell: targetCell },
    {
      key: 'left',
      title: 'До срока',
      numeric: true,
      cell: (trade) => leftCell(trade, now, sessionOpen),
    },
    { key: 'now', title: 'Сейчас', numeric: true, cell: nowOf },
    {
      key: 'state',
      title: 'Состояние',
      text: true,
      cell: stateCell,
    },
    {
      key: 'action',
      title: '',
      unsorted: true,
      cell: (trade) =>
        trade.state === 'open' ? (
          <span className="flex justify-end gap-1">
            {/* Change add-to-trade, design.md, decision 11: an add from the row, of an open trade of Bybit only. */}
            {onAdd && !isShare(trade) && !addWaits(trade) && (
              <Button
                variant="plain"
                size="sm"
                aria-label={`Добавить ${trade.symbol}`}
                onClick={(event) => {
                  event.stopPropagation();
                  onAdd(trade);
                }}
              >
                Добавить
              </Button>
            )}
            <Button
              variant="plain"
              size="sm"
              aria-label={`Закрыть ${trade.symbol}`}
              onClick={(event) => {
                event.stopPropagation();
                onClose(trade);
              }}
            >
              Закрыть
            </Button>
          </span>
        ) : trade.state === 'error' ? (
          <Button
            variant="plain"
            size="sm"
            aria-label={`Разобрана ${trade.symbol}`}
            disabled={resolving === trade.id}
            onClick={(event) => {
              event.stopPropagation();
              onResolve(trade);
            }}
          >
            Разобрана
          </Button>
        ) : null,
    },
  ];
}

/** The columns of the closed and cancelled trades. */
export const closedTradeColumns: readonly PagedColumn<Trade>[] = [
  pair,
  account,
  idea,
  side,
  amount,
  {
    key: 'entryTime',
    title: `Вход, ${zoneLabel()}`,
    numeric: true,
    cell: (trade) => momentText(trade.openedAt),
  },
  {
    key: 'exitTime',
    title: `Выход, ${zoneLabel()}`,
    numeric: true,
    cell: (trade) => momentText(trade.closedAt),
  },
  {
    key: 'exitReason',
    title: 'Чем закрыта',
    text: true,
    className: 'pl-8',
    cell: exitReasonCell,
  },
  {
    key: 'fees',
    title: 'Комиссии',
    numeric: true,
    cell: (trade) => {
      if (trade.state === 'cancelled') {
        return '—';
      }

      const carry = carryText(trade);
      return (
        <span className="flex flex-col items-end">
          <span>{Number(trade.fees).toFixed(2)}</span>
          <FeeMarks trade={trade} />
          {carry !== null && (
            <span className="font-sans text-[11px] text-muted">плата за перенос {carry}</span>
          )}
        </span>
      );
    },
  },
  {
    key: 'result',
    title: 'Итог, USDT · ₽',
    numeric: true,
    cell: (trade) => (
      <span className={signTone(trade.result)}>
        {isShare(trade) ? signedIn(trade.result, trade.currency) : signedAmount(trade.result)}
      </span>
    ),
  },
  {
    key: 'share',
    title: 'Итог',
    numeric: true,
    cell: (trade) => (
      <span className={signTone(trade.resultShare)}>{changeText(trade.resultShare, 1)}</span>
    ),
  },
  {
    key: 'ideaResult',
    title: 'Итог идеи',
    numeric: true,
    cell: (trade) => (
      <span className={signTone(trade.ideaResult)}>{changeText(trade.ideaResult)}</span>
    ),
  },
];
