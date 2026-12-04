import { useMutation, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { type ReactNode, useState } from 'react';

import { riskRefreshMs } from '@/api/risk';
import {
  type Acted,
  getTrade,
  moveShareTradeEnd,
  moveTradeEnd,
  type Trade,
  tradesKey,
} from '@/api/trades';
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

import { AddsList, AddToTrade } from './AddToTrade';
import { fieldValue, opensWords, signedIn, signedPercent, spanText } from './format';
import { Protection, StopEditor } from './Protection';
import {
  addsText,
  amountText,
  carryText,
  endless,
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
            {trade.manual
              ? `вручную · без идеи · ${trade.accountName}`
              : `${String(trade.strategy)} v${String(trade.version)} · ${String(trade.timeframe)} · ${trade.accountName}`}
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
            <ShareEnd trade={trade} onRefresh={onRefresh} />
            <ShareProtection trade={trade} onRefresh={onRefresh} />
          </>
        ) : (
          <>
            <section aria-label="Срок" data-testid="trade-ends" className="flex flex-col gap-2">
              <h3 className="text-xs font-semibold text-muted uppercase">Срок</h3>
              {/* A trade by hand has no idea and no end of it (change add-manual-trades, design.md, decision 6). */}
              {!trade.manual && <Line label="Срок идеи">{momentText(trade.ideaUntil)}</Line>}
              {trade.state === 'open' ? (
                <EndEditor trade={trade} onRefresh={onRefresh} />
              ) : (
                <Line label="Срок сделки">
                  {endless(trade) ? 'без срока' : momentText(trade.until)}
                </Line>
              )}
            </section>
            <Protection trade={trade} onRefresh={onRefresh} />
            {/* Change add-to-trade, design.md, decision 10: the add of an open trade; the list stays in every state. */}
            {trade.state === 'open' && (
              <section
                aria-label="Добавить"
                className="flex flex-col gap-3 border-t border-line pt-4"
              >
                <div className="grid grid-cols-[110px_1fr] gap-3">
                  <h3 className="text-xs font-semibold text-muted uppercase">Добавить</h3>
                  <span className="text-xs text-muted">
                    докупить по рынку · срок, цель и плечо прежние
                  </span>
                </div>
                <AddToTrade
                  trade={trade}
                  note="Сервер повторит проверки при добавке и перед отправкой."
                  onAdded={onRefresh}
                />
              </section>
            )}
            {(trade.state === 'open' || trade.adds.length > 0) && <AddsList trade={trade} />}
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
    const adds = share ? null : addsText(trade);
    left = (
      <>
        <Line narrow label={amountLabel}>
          <span className="flex flex-col">
            <span>{amountText(trade)}</span>
            {adds !== null && <span className="font-sans text-[11px] text-muted">{adds}</span>}
          </span>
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
        {!trade.manual && (
          <Line narrow label="Итог идеи">
            <span className={signTone(trade.ideaResult)}>{changeText(trade.ideaResult)}</span>
          </Line>
        )}
      </>
    );
  } else {
    const percent =
      trade.unrealised === null || trade.unrealised === undefined
        ? null
        : (Number(trade.unrealised) / Number(trade.totalAmount)) * 100;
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
 * The end of a trade of a share (change edit-share-trade-stop-and-end, design.md, decisions 4 and 5; spec idea-trades «Срок
 * сделки по акции продлевается»): the moment the calendar closes it and the trading time left; an open trade moves it in
 * trading time of the main session with «+1 ч», «+4 ч», «+1 д» — one main session —, «Срок идеи» and «Сохранить срок», with
 * no field of a date. The draft is the duration from the moment of the idea in minutes, kept here and sent whole; the line
 * tells the time left now and after the save.
 */
function ShareEnd({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const session = useRiskState('tinvest');
  const holds = ['pending', 'open', 'closing', 'error'].includes(trade.state);
  const left = trade.tradingLeft;
  const editable =
    trade.state === 'open' &&
    trade.ideaAfter !== null &&
    trade.ideaAfter !== undefined &&
    left !== null &&
    left !== undefined;
  return (
    <section aria-label="Срок" data-testid="trade-ends" className="flex flex-col gap-2">
      <h3 className="text-xs font-semibold text-muted uppercase">Срок</h3>
      <Line label="Срок сделки">
        {momentText(trade.until)}
        {holds && !editable && left !== null && left !== undefined && (
          <span className="font-sans text-muted"> · осталось {tradingLeftText(Number(left))}</span>
        )}
      </Line>
      {editable && <ShareEndEditor trade={trade} onRefresh={onRefresh} />}
      {holds && session.data?.sessionOpen === false && (
        <p className="text-xs text-warn">
          сессия закрыта
          {session.data.opens === null || session.data.opens === undefined
            ? ''
            : `, откроется ${opensWords(session.data.opens, Date.now())}`}
        </p>
      )}
    </section>
  );
}

/**
 * The buttons of the end of an open trade of a share (design.md, decision 4): the draft — the duration of the trade from the
 * moment of its idea in minutes, its own or that of the idea — moves by an hour, four hours or the length of the main session;
 * «Срок идеи» puts the duration of the idea back. The line says how much trading time is left and how much would be after the
 * save, and that less than a minute is not saved; a refusal of the server stands under it.
 */
function ShareEndEditor({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const [draft, setDraft] = useState<number | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const idea = Number(trade.ideaAfter);
  const saved = Number(trade.tradingAfter ?? trade.ideaAfter);
  const value = draft ?? saved;
  const left = Number(trade.tradingLeft);
  const after = left + (value - saved) * minute;
  const near = after < minute;
  const session = trade.sessionMinutes;
  const save = useMutation({
    mutationFn: () => moveShareTradeEnd(trade.id, value),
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
  const put = (minutes: number) => {
    setRefusal(null);
    setDraft(minutes);
  };

  return (
    <div className="grid grid-cols-[110px_1fr] items-start gap-3">
      <span className="pt-1 text-muted">Продлить</span>
      <div className="flex flex-col gap-2">
        <span className="flex flex-wrap items-center gap-2">
          <Button size="sm" onClick={() => put(value + 60)}>
            +1 ч
          </Button>
          <Button size="sm" onClick={() => put(value + 240)}>
            +4 ч
          </Button>
          <Button
            size="sm"
            disabled={session === null || session === undefined}
            onClick={() => put(value + Number(session))}
          >
            +1 д
          </Button>
          <Button size="sm" disabled={value === idea} onClick={() => put(idea)}>
            Срок идеи
          </Button>
          <span className="flex-1" />
          <Button
            variant="primary"
            disabled={near || value === saved || save.isPending}
            onClick={() => save.mutate()}
          >
            Сохранить срок
          </Button>
        </span>
        <span data-testid="end-state" className="flex flex-col gap-0.5 text-xs">
          <span className="text-muted">
            осталось {tradingLeftText(left)}
            {value === saved ? '' : ` → станет ${tradingLeftText(Math.max(0, after))}`}
          </span>
          {near && (
            <span className="text-err">
              до срока меньше минуты торгового времени — сделку закрывает «Закрыть по рынку»
            </span>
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

/** What a stop order of the broker says of itself. */
const stopOrderStates: Readonly<Record<string, string>> = {
  pending: 'ставится у брокера',
  sent: 'стоит',
  filled: 'исполнена',
  cancelled: 'снята',
  rejected: 'не принята',
};

/**
 * The protection of a trade of a share (change edit-share-trade-stop-and-end, design.md, decision 5; spec idea-trades «Стоп
 * сделки по акции руками», «План сделки по акции не правится»): an open trade edits its stop as on Bybit — the field «Стоп
 * идеи», «Сохранить стоп», «Вернуть к риску» —, its stop set at the broker; any other state shows the stop as text. The target,
 * the stop orders at the broker and «без плана» stay text: a trade of a share has no plan of the profit.
 */
function ShareProtection({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const limit = limitPercent(trade);
  const orders = trade.stopOrders ?? [];
  return (
    <section aria-label="Защита" className="flex flex-col gap-2">
      <h3 className="text-xs font-semibold text-muted uppercase">Защита</h3>
      {trade.state === 'open' ? (
        <StopEditor trade={trade} onRefresh={onRefresh} />
      ) : (
        <Line label="Стоп">
          <span className="font-sans">
            <span className="font-mono text-err">{priceWords(trade.stop)}</span>
            <span className="text-muted">
              {' '}
              ·{' '}
              {trade.stopSource === 'hand'
                ? 'руками'
                : limit !== null
                  ? `по пределу потери ${limit} %`
                  : 'стоп идеи'}
            </span>
          </span>
        </Line>
      )}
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
            {/* The rows of the stop orders in their order: a stop moved back to a price has two rows of it. */}
            {orders.map((order, index) => (
              <li key={`${String(index)}-${order.kind}`}>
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
 * an end later than the end of the idea and refuses one nearer than a minute; the server decides. A trade by hand (change
 * add-manual-trades, design.md, decision 6) has no «Срок идеи» but «Без срока», which takes its end away; without an end its
 * field is empty and the line says so.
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
  const until = endless(trade) ? null : Number(trade.until);
  const ideaUntil = Number(trade.ideaUntil);
  const value = draft ?? (until === null ? null : minuteOf(until));
  const near = value !== null && value - now < minute;
  const later = value === null ? 0 : value - ideaUntil;
  const answered = {
    onSuccess: async (result: Acted) => {
      if (result.ok) {
        setRefusal(null);
        await onRefresh();
        setDraft(null);
      } else {
        setRefusal(result.reason);
      }
    },
    onError: (failure: Error) => setRefusal(failure.message),
  };
  const save = useMutation({
    mutationFn: (end: number) => moveTradeEnd(trade.id, end),
    ...answered,
  });
  const clear = useMutation({ mutationFn: () => moveTradeEnd(trade.id, null), ...answered });
  const move = (by: number) => {
    setRefusal(null);
    setDraft((value ?? minuteOf(now)) + by);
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
            value={value === null ? '' : fieldValue(value)}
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
            disabled={
              value === null ||
              near ||
              (until !== null && minuteOf(value) === minuteOf(until)) ||
              save.isPending ||
              clear.isPending
            }
            onClick={() => {
              if (value !== null) {
                save.mutate(value);
              }
            }}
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
          {!trade.manual && ideaUntil - now > minute && (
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
          {trade.manual && until !== null && (
            <Button
              size="sm"
              disabled={clear.isPending || save.isPending}
              onClick={() => {
                setRefusal(null);
                clear.mutate();
              }}
            >
              Без срока
            </Button>
          )}
        </span>
        <span data-testid="end-state" className="flex flex-col gap-0.5 text-xs">
          {value === null ? (
            <span className="text-muted">
              без срока — сделку закроют стоп, цель, «Закрыть по рынку» или стоп-кран
            </span>
          ) : near ? (
            <span className="text-err">
              срок ближе минуты — сделку закрывает «Закрыть по рынку»
            </span>
          ) : (
            <>
              <span className="text-muted">закроется через {spanText(value - now)}</span>
              {!trade.manual && later >= minute && (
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
