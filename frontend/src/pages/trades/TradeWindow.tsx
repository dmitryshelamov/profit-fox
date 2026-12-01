import { useMutation, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { type ReactNode, useState } from 'react';

import { riskRefreshMs } from '@/api/risk';
import { getTrade, moveTradeEnd, type Trade, tradesKey } from '@/api/trades';
import { SideBadge } from '@/pages/ideas/ideaColumns';
import {
  changeText,
  momentText,
  priceWords,
  signTone,
  tradingLeftText,
} from '@/pages/market/format';
import { useRiskState } from '@/pages/risk/useRiskState';
import { Button, buttonLook } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';
import { useNow } from '@/shared/ui/useNow';

import { opensWords, signedIn, signedPercent, spanText } from './format';
import { Protection } from './Protection';
import {
  amountText,
  carryText,
  exitReasonCell,
  FeeMarks,
  isShare,
  limitPercent,
  openAmountCell,
  pairPlace,
  StateBadge,
  stopCell,
  targetCell,
} from './tradeColumns';
import { TradeEvents } from './TradeEvents';

const minute = 60_000;
const hour = 60 * minute;

/** The states in which a trade holds its pair: the window reads it again as the list does. */
const holding = ['pending', 'open', 'closing', 'error'];

/** A moment cut to its minute: the field of the end has no seconds. */
const minuteOf = (ms: number) => Math.floor(ms / minute) * minute;

/**
 * A moment as the value of `<input type="datetime-local">` in the zone of the browser: «2026-11-29T18:00». The year has at
 * least four digits: while the owner types it the field reports «0002-11-29T18:00», and «2-11-29T18:00» would clear it.
 */
function fieldValue(ms: number): string {
  const at = new Date(ms);
  const two = (value: number) => String(value).padStart(2, '0');
  return `${String(at.getFullYear()).padStart(4, '0')}-${two(at.getMonth() + 1)}-${two(at.getDate())}T${two(at.getHours())}:${two(at.getMinutes())}`;
}

/**
 * The window of a trade (change add-trade-window, design.md, decisions 7, 8, 9 and 11; spec idea-trades «Окно сделки»,
 * «Срок в окне сделки», «Закрытие из окна сделки»): the summary of the trade with the marks of its row, the end of its idea
 * and its own end — a field with its buttons for an open trade —, the feed of its events (change add-trade-events), the link
 * to the chart, «Закрыть по рынку» and «Готово».
 * It reads the trade by its id, starting from its row when the page of the list has it, and again every 5 s while the
 * trade holds its pair.
 */
export function TradeWindow({
  id,
  initial,
  onClose,
  onCloseTrade,
  onRefresh,
}: {
  readonly id: string;
  /** The row of the trade on the page of the list, if it is there. */
  readonly initial?: Trade;
  readonly onClose: () => void;
  /** «Закрыть по рынку»: the question of the row takes the place of the window. */
  readonly onCloseTrade: (trade: Trade) => void;
  /** Reads the lists, the window and the risk again; resolves once they are read. */
  readonly onRefresh: () => Promise<void>;
}) {
  const query = useQuery({
    queryKey: [...tradesKey, 'one', id],
    queryFn: () => getTrade(id),
    initialData: initial,
    refetchInterval: (current) =>
      current.state.data && holding.includes(current.state.data.state) ? riskRefreshMs : false,
  });
  const trade = query.data;

  if (trade === null) {
    return (
      <Dialog label="Сделка не найдена" title="Сделка не найдена" onClose={onClose}>
        <p className="text-muted">Сделки с этим номером нет: её адрес устарел.</p>
        <span className="flex justify-end">
          <Button onClick={onClose}>Закрыть окно</Button>
        </span>
      </Dialog>
    );
  }

  if (trade === undefined) {
    return (
      <Dialog label="Сделка" className="w-[560px]" onClose={onClose}>
        {query.isError ? (
          <p role="alert" className="text-err">
            {query.error.message}
          </p>
        ) : (
          <p className="text-muted">Читаем сделку…</p>
        )}
        <span className="flex justify-end">
          <Button onClick={onClose}>Закрыть окно</Button>
        </span>
      </Dialog>
    );
  }

  return (
    <Dialog
      label={`Сделка ${trade.symbol}`}
      className="max-h-[calc(100dvh-2rem)] w-[560px] overflow-hidden"
      onClose={onClose}
    >
      <header className="flex shrink-0 items-start gap-3">
        <span className="flex flex-1 flex-col gap-1">
          <span className="flex items-center gap-2">
            <h2 className="font-mono text-base font-bold">{trade.symbol}</h2>
            {isShare(trade) && trade.company && <span className="text-muted">{trade.company}</span>}
            <SideBadge side={trade.side} />
            <StateBadge state={trade.state} />
          </span>
          <span className="text-muted">
            {trade.strategy} v{String(trade.version)} · {trade.timeframe} · {trade.accountName}
          </span>
        </span>
        <Button variant="plain" size="sm" aria-label="Закрыть окно" onClick={onClose}>
          ×
        </Button>
      </header>
      {/* The body scrolls when the window is taller than the screen; the header and the footer stay in view. */}
      <div
        data-testid="trade-body"
        className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto pr-1"
      >
        <Summary trade={trade} />
        {trade.state === 'error' && trade.reason && <p className="text-err">{trade.reason}</p>}
        {isShare(trade) ? (
          <>
            <ShareWaiting trade={trade} />
            <ShareEnd trade={trade} />
            <ShareProtection trade={trade} />
          </>
        ) : (
          <>
            <section aria-label="Срок" data-testid="trade-ends" className="flex flex-col gap-2">
              <h3 className="text-xs font-semibold text-muted uppercase">Срок</h3>
              <Line label="Срок идеи">{momentText(trade.ideaUntil)}</Line>
              {trade.state === 'open' ? (
                <EndEditor trade={trade} onRefresh={onRefresh} />
              ) : (
                <Line label="Срок сделки">{momentText(trade.until)}</Line>
              )}
            </section>
            <Protection trade={trade} onRefresh={onRefresh} />
          </>
        )}
        <TradeEvents trade={trade} />
      </div>
      <footer className="flex shrink-0 items-center gap-2 border-t border-line pt-4">
        <Link {...pairPlace(trade)} className={buttonLook('ghost')}>
          График пары →
        </Link>
        <span className="flex-1" />
        {trade.state === 'open' && (
          <Button
            variant="danger"
            className="border border-err"
            onClick={() => onCloseTrade(trade)}
          >
            Закрыть по рынку
          </Button>
        )}
        <Button onClick={onClose}>Готово</Button>
      </footer>
    </Dialog>
  );
}

function Line({
  label,
  narrow = false,
  children,
}: {
  readonly label: string;
  /** A line of the summary: its name and value are cells of the grid of its column, the value on one line. */
  readonly narrow?: boolean;
  readonly children: ReactNode;
}) {
  return narrow ? (
    <>
      <dt className="text-muted">{label}</dt>
      <dd className="font-mono whitespace-nowrap">{children}</dd>
    </>
  ) : (
    <div className="grid grid-cols-[110px_1fr] items-start gap-3">
      <dt className="text-muted">{label}</dt>
      <dd className="font-mono">{children}</dd>
    </div>
  );
}

/** The summary in two columns by the state of the trade (design.md, decision 11), with the cells of its row. */
function Summary({ trade }: { readonly trade: Trade }) {
  const share = isShare(trade);
  const usdt = (value: number | string | null | undefined) =>
    `${Number(value ?? 0).toFixed(2)} ${share ? '₽' : 'USDT'}`;
  const amountLabel = share ? 'Сумма · лоты' : 'Сумма · плечо';
  // The funding of Bybit is, for a share, the carry charge of the broker (spec idea-trades «Плата за перенос позиции»).
  const fundingLine = share ? (
    <Line narrow label="Плата за перенос">
      {carryText(trade) ?? usdt(0)}
    </Line>
  ) : (
    <Line narrow label="Фандинг">
      {usdt(trade.funding)}
    </Line>
  );
  const feesLine = (
    <Line narrow label="Комиссии">
      <span className="flex flex-col">
        <span>{usdt(trade.fees)}</span>
        <FeeMarks trade={trade} />
      </span>
    </Line>
  );
  let left: ReactNode;
  let right: ReactNode = null;
  if (trade.state === 'cancelled') {
    left = (
      <>
        <Line narrow label={amountLabel}>
          {amountText(trade)}
        </Line>
        <Line narrow label="Причина отмены">
          <span className="font-sans">{trade.reason ?? '—'}</span>
        </Line>
      </>
    );
  } else if (trade.state === 'closed') {
    left = (
      <>
        <Line narrow label={amountLabel}>
          {amountText(trade)}
        </Line>
        <Line narrow label="Вход">
          {priceWords(trade.entryPrice)} · {momentText(trade.openedAt)}
        </Line>
        <Line narrow label="Выход">
          {priceWords(trade.exitPrice)} · {momentText(trade.closedAt)}
        </Line>
        <Line narrow label="Чем закрыта">
          {exitReasonCell(trade)}
        </Line>
      </>
    );
    right = (
      <>
        <Line narrow label="Итог">
          <span className={signTone(trade.result)}>
            {signedIn(trade.result, trade.currency)} · {changeText(trade.resultShare, 1)}
          </span>
        </Line>
        {feesLine}
        {fundingLine}
        <Line narrow label="Итог идеи">
          <span className={signTone(trade.ideaResult)}>{changeText(trade.ideaResult)}</span>
        </Line>
      </>
    );
  } else {
    const percent =
      trade.unrealised === null || trade.unrealised === undefined
        ? null
        : (Number(trade.unrealised) / Number(trade.amount)) * 100;
    left = (
      <>
        <Line narrow label={amountLabel}>
          <span className="inline-flex">{openAmountCell(trade)}</span>
        </Line>
        <Line narrow label="Вход">
          {priceWords(trade.entryPrice)}
        </Line>
        <Line narrow label="Стоп">
          <span className="inline-flex">{stopCell(trade)}</span>
        </Line>
        <Line narrow label="Цель">
          <span className="inline-flex">{targetCell(trade)}</span>
        </Line>
      </>
    );
    right = (
      <>
        <Line narrow label="Сейчас">
          <span className={signTone(trade.unrealised)}>
            {percent === null
              ? '—'
              : `${signedIn(trade.unrealised, trade.currency)} · ${signedPercent(percent)}`}
          </span>
        </Line>
        {feesLine}
        {fundingLine}
      </>
    );
  }

  return (
    <div
      data-testid="trade-summary"
      className="grid grid-cols-[auto_auto] justify-between gap-x-4 rounded-[10px] border border-line bg-app/40 px-4 py-3 text-xs"
    >
      <dl className="grid h-fit grid-cols-[auto_auto] items-start gap-x-3 gap-y-1.5">{left}</dl>
      {right !== null && (
        <dl className="grid h-fit grid-cols-[auto_auto] items-start gap-x-3 gap-y-1.5">{right}</dl>
      )}
    </div>
  );
}

/** A close that waits for the main session: what the server says of it, with the time of the opening. */
function ShareWaiting({ trade }: { readonly trade: Trade }) {
  return trade.waiting ? <p className="text-warn">{trade.waiting}</p> : null;
}

/**
 * The end of a trade of a share as text (design.md, decision 20; spec idea-trades «Срок акции без правки»): the moment the
 * calendar closes it or the trading time left, with no field and no buttons — the server does not move it.
 */
function ShareEnd({ trade }: { readonly trade: Trade }) {
  const session = useRiskState('tinvest');
  const holds = ['pending', 'open', 'closing', 'error'].includes(trade.state);
  const left = trade.tradingLeft;
  return (
    <section aria-label="Срок" data-testid="trade-ends" className="flex flex-col gap-2">
      <h3 className="text-xs font-semibold text-muted uppercase">Срок</h3>
      <Line label="Срок сделки">
        {momentText(trade.until)}
        {holds && left !== null && left !== undefined && (
          <span className="font-sans text-muted"> · осталось {tradingLeftText(Number(left))}</span>
        )}
      </Line>
      {holds && session.data?.sessionOpen === false && (
        <p className="text-xs text-warn">
          сессия закрыта
          {session.data.opens === null || session.data.opens === undefined
            ? ''
            : `, откроется ${opensWords(session.data.opens, Date.now())}`}
        </p>
      )}
      {trade.state === 'open' && (
        <p className="text-xs text-faint">
          Срок сделки по акции задаёт календарь торгов: в окне он не меняется.
        </p>
      )}
    </section>
  );
}

/** What a stop order of the broker says of itself. */
const stopOrderStates: Readonly<Record<string, string>> = {
  pending: 'ставится у брокера',
  sent: 'стоит',
  filled: 'исполнена',
  cancelled: 'снята',
  rejected: 'не принята',
};

/**
 * The protection of a trade of a share as text (design.md, decision 20; spec idea-trades «Стоп акции без правки»): the stop
 * with its source, the target, the stop orders at the broker and that there is no plan of the profit — nothing is edited.
 */
function ShareProtection({ trade }: { readonly trade: Trade }) {
  const limit = limitPercent(trade);
  const orders = trade.stopOrders ?? [];
  return (
    <section aria-label="Защита" className="flex flex-col gap-2">
      <h3 className="text-xs font-semibold text-muted uppercase">Защита</h3>
      <Line label="Стоп">
        <span className="font-sans">
          <span className="font-mono text-err">{priceWords(trade.stop)}</span>
          <span className="text-muted">
            {' '}
            · {limit !== null ? `по пределу потери ${limit} %` : 'стоп идеи'}
          </span>
        </span>
      </Line>
      <Line label="Цель">
        {trade.target === null || trade.target === undefined ? (
          <span className="font-sans text-muted">нет</span>
        ) : (
          <span className="text-ok">{priceWords(trade.target)}</span>
        )}
      </Line>
      {orders.length > 0 && (
        <Line label="У брокера">
          <ul aria-label="Стоп-заявки" className="flex flex-col gap-0.5 font-sans">
            {orders.map((order) => (
              <li key={`${order.kind}-${String(order.price)}`}>
                {order.kind === 'target' ? 'тейк-профит' : 'стоп-лосс'}{' '}
                <span className="font-mono">{priceWords(order.price)}</span> ·{' '}
                {Number(order.quantity)} акц. · {stopOrderStates[order.status] ?? order.status}
                {order.refusal ? <span className="text-warn"> · {order.refusal}</span> : null}
              </li>
            ))}
          </ul>
        </Line>
      )}
      <Line label="План">
        <span className="font-sans text-muted">
          без плана: у сделки по акции нет фиксации прибыли
        </span>
      </Line>
    </section>
  );
}

/**
 * The end of an open trade (design.md, decision 8): a field in the local time with a step of a minute, «+1 ч», «+4 ч»,
 * «+1 д» from the end in the field, «Срок идеи» while it is more than a minute away, and «Сохранить срок». The end not saved
 * stays in the field when the trade is read again. The line under the field tells when the trade would close, warns about
 * an end later than the end of the idea and refuses one nearer than a minute; the server decides.
 */
function EndEditor({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const now = useNow(1000);
  const [draft, setDraft] = useState<number | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const until = Number(trade.until);
  const ideaUntil = Number(trade.ideaUntil);
  const value = draft ?? minuteOf(until);
  const near = value - now < minute;
  const later = value - ideaUntil;
  const save = useMutation({
    mutationFn: () => moveTradeEnd(trade.id, value),
    onSuccess: async (result) => {
      if (result.ok) {
        setRefusal(null);
        await onRefresh();
        setDraft(null);
      } else {
        setRefusal(result.reason);
      }
    },
    onError: (failure) => setRefusal(failure.message),
  });
  const move = (by: number) => {
    setRefusal(null);
    setDraft(value + by);
  };

  return (
    <div className="grid grid-cols-[110px_1fr] items-start gap-3">
      <label htmlFor="trade-end" className="pt-1.5 text-muted">
        Срок сделки
      </label>
      <div className="flex flex-col gap-2">
        <span className="flex items-center gap-2">
          <input
            id="trade-end"
            type="datetime-local"
            step={60}
            value={fieldValue(value)}
            onChange={(event) => {
              const picked = new Date(event.target.value).getTime();
              if (!Number.isNaN(picked)) {
                setRefusal(null);
                setDraft(picked);
              }
            }}
            className={`h-8 rounded-md border bg-app px-2 font-mono ${near ? 'border-err' : 'border-line'}`}
          />
          <span className="flex-1" />
          <Button
            variant="primary"
            disabled={near || minuteOf(value) === minuteOf(until) || save.isPending}
            onClick={() => save.mutate()}
          >
            Сохранить срок
          </Button>
        </span>
        <span className="flex flex-wrap gap-2">
          <Button size="sm" onClick={() => move(hour)}>
            +1 ч
          </Button>
          <Button size="sm" onClick={() => move(4 * hour)}>
            +4 ч
          </Button>
          <Button size="sm" onClick={() => move(24 * hour)}>
            +1 д
          </Button>
          {ideaUntil - now > minute && (
            <Button
              size="sm"
              onClick={() => {
                setRefusal(null);
                setDraft(ideaUntil);
              }}
            >
              Срок идеи
            </Button>
          )}
        </span>
        <span data-testid="end-state" className="flex flex-col gap-0.5 text-xs">
          {near ? (
            <span className="text-err">
              срок ближе минуты — сделку закрывает «Закрыть по рынку»
            </span>
          ) : (
            <>
              <span className="text-muted">закроется через {spanText(value - now)}</span>
              {later >= minute && (
                <span className="text-warn">
                  на {spanText(later)} позже срока идеи — это время сделка идёт вне статистики идеи
                </span>
              )}
            </>
          )}
        </span>
        {refusal !== null && (
          <p role="alert" className="text-err">
            {refusal}
          </p>
        )}
      </div>
    </div>
  );
}
