import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { type ReactNode, useState } from 'react';

import {
  type AddPreview,
  addToTrade,
  type EntryCheck,
  previewAdd,
  type Trade,
  type TradeAdd,
  tradesKey,
} from '@/api/trades';
import { momentText, priceWords, signTone } from '@/pages/market/format';
import { Button } from '@/shared/ui/Button';
import { TextField } from '@/shared/ui/TextField';

import { parseAmount, Refusal, useDebounced } from './entryParts';
import { amountWords, plainPercent, signedUsdt } from './format';

/**
 * The count, the checks and «Добавить по рынку» of an add to an open trade of Bybit (change add-to-trade, design.md,
 * decisions 10 and 11; spec idea-trades «Расчёт добавки», «Добавка в окне сделки», «Добавка из строки „Сделок“»): one
 * component, drawn by the block «Добавить» of the window of the trade and by the window of the add from the row. The count
 * is asked 300 ms after the last key; the field keeps what is typed while the trade is read again and is emptied once the
 * add is written. The server repeats every check, at the add and before the send.
 */
export function AddToTrade({
  trade,
  onAdded,
  onCancel,
  note,
}: {
  readonly trade: Trade;
  /** The add is written: the trade with it. */
  readonly onAdded: (trade: Trade) => void | Promise<void>;
  /** «Не добавлять» of the window from the row; the block of the window of the trade has none. */
  readonly onCancel?: () => void;
  /** The words under the count, before the buttons. */
  readonly note: string;
}) {
  const [text, setText] = useState('');
  const [reasons, setReasons] = useState<readonly string[]>([]);
  const amount = useDebounced(parseAmount(text), 300);
  const typed = parseAmount(text);
  const count = useQuery({
    queryKey: [...tradesKey, 'add', trade.id, amount],
    queryFn: () => previewAdd(trade.id, amount ?? 0),
    enabled: amount !== null,
    placeholderData: keepPreviousData,
  });
  const preview = amount !== null && typed !== null ? count.data : undefined;
  const add = useMutation({
    mutationFn: (sum: number) => addToTrade(trade.id, sum),
    onSuccess: async (result) => {
      if (result.ok) {
        setText('');
        setReasons([]);
        await onAdded(result.trade);
        return;
      }

      // The checks shown are the ones of before the refusal: count again, so the list matches it.
      setReasons(result.reasons);
      void count.refetch();
    },
    onError: (failure) => setReasons([failure.message]),
  });
  const ready =
    preview !== undefined &&
    preview.passed &&
    amount === typed &&
    !count.isFetching &&
    !add.isPending;
  const left = preview?.amountLeft;
  // The count of the sum before, kept while the new one is typed or read, is dimmed: it is not the one to add.
  const stale = count.isPlaceholderData || amount !== typed;
  const amountFailed =
    preview?.checks.some((check) => check.code === 'amount' && !check.passed) === true;
  const invalid = text.trim() !== '' && typed === null;
  return (
    <div className="flex flex-col gap-3">
      <label className="grid grid-cols-[110px_150px_auto] items-center gap-3 text-xs">
        <span className="text-muted">Сумма</span>
        <TextField
          aria-label="Сумма добавки"
          mono
          inputMode="decimal"
          unit="USDT"
          value={text}
          aria-invalid={invalid || (amountFailed && !stale)}
          className={invalid || (amountFailed && !stale) ? 'border-err' : ''}
          onChange={(event) => {
            setText(event.target.value);
            setReasons([]);
          }}
        />
        <span className="text-faint">
          {left === null || left === undefined
            ? 'докупить по рынку'
            : `на сделку можно ещё ${amountWords(left)}`}
        </span>
      </label>
      {count.isError && amount !== null && (
        <p role="alert" className="text-xs text-err">
          {count.error.message}
        </p>
      )}
      {preview !== undefined && (
        <div className={`flex flex-col gap-3 ${stale ? 'opacity-50' : ''}`}>
          <AddCount trade={trade} preview={preview} />
          <AddChecks checks={preview.checks} />
        </div>
      )}
      <Refusal reasons={reasons} />
      <div className="flex items-center gap-3 border-t border-line pt-3">
        <p className="flex-1 text-xs text-muted">{note}</p>
        {onCancel && <Button onClick={onCancel}>Не добавлять</Button>}
        <Button
          variant="primary"
          disabled={!ready}
          onClick={() => {
            if (typed !== null) {
              add.mutate(typed);
            }
          }}
        >
          Добавить по рынку
        </Button>
      </div>
    </div>
  );
}

/** The words of the source of a stop: «стоп идеи», «ваш стоп» of a trade by hand, «по пределу 3 %», «руками». */
function sourceWords(trade: Trade, source: string, limit: number | string | null | undefined) {
  if (source === 'hand') {
    return 'руками';
  }

  if (source === 'limit') {
    return limit === null || limit === undefined
      ? 'по пределу'
      : `по пределу ${plainPercent(Number(limit))} %`;
  }

  return trade.manual ? 'ваш стоп' : 'стоп идеи';
}

/** A row of the count; a wide one takes the whole width, a narrow one half of it, as «Цена сейчас» and «Количество». */
function CountRow({
  label,
  children,
  narrow = false,
}: {
  readonly label: string;
  readonly children: ReactNode;
  readonly narrow?: boolean;
}) {
  return (
    <>
      <dt className="text-muted">{label}</dt>
      <dd className={`font-mono ${narrow ? '' : 'col-span-3'}`}>{children}</dd>
    </>
  );
}

/** A sum of the count with its share of the amount of the trade after the add: `−5.94 USDT · −3.0 %`. */
function withShare(value: number | string, amount: number) {
  const number = Number(value);
  const share = amount > 0 ? (Math.abs(number) / amount) * 100 : 0;
  const sign = number < 0 ? '−' : '+';
  return `${sign}${Math.abs(number).toFixed(2)} USDT · ${sign}${share.toFixed(1)} %`;
}

/** The count of the add: the price, the quantity, the trade before and after it, the stop, the loss, the profit, the levels. */
function AddCount({ trade, preview }: { readonly trade: Trade; readonly preview: AddPreview }) {
  const coin = trade.symbol.replace(/USDT$/, '');
  const after = Number(preview.amountAfter);
  const moved = Number(preview.stopAfter) !== Number(preview.stopBefore);
  const loss = preview.lossAtStop;
  const gross = preview.lossAtStopGross;
  return (
    <dl
      aria-label="Расчёт добавки"
      className="grid grid-cols-[110px_1fr_90px_1fr] gap-x-3 gap-y-1.5 rounded-[10px] border border-line bg-app/40 px-4 py-3 text-xs"
    >
      <CountRow label="Цена сейчас" narrow>
        {priceWords(preview.price)}
      </CountRow>
      <CountRow label="Количество" narrow>
        {Number(preview.quantity)} {coin}
      </CountRow>
      <CountRow label="Сумма сделки">
        {amountWords(preview.amountBefore)} → {amountWords(preview.amountAfter)} USDT
      </CountRow>
      <CountRow label="Средняя входа">
        {priceWords(preview.averageBefore)} → {priceWords(preview.averageAfter)}
      </CountRow>
      <CountRow label="Стоп">
        <span className="flex flex-col">
          <span>
            {priceWords(preview.stopBefore)}{' '}
            {sourceWords(trade, preview.stopSourceBefore, preview.lossLimit)}
            {' → '}
            <span className={moved ? 'text-warn' : ''}>
              {priceWords(preview.stopAfter)}{' '}
              {sourceWords(trade, preview.stopSourceAfter, preview.lossLimit)}
            </span>
            {preview.stopSourceAfter === 'hand' && (
              <span className="ml-3 font-sans text-[11px] text-muted">добавка его не двигает</span>
            )}
          </span>
          {!moved && preview.stopSourceAfter !== 'hand' && (
            <span className="font-sans text-[11px] text-muted">
              Предел от новой средней {priceWords(preview.averageAfter)};{' '}
              {sourceWords(trade, preview.stopSourceAfter, preview.lossLimit)} ближе, добавка его не
              двигает.
            </span>
          )}
        </span>
      </CountRow>
      <CountRow label="Потеря на стопе">
        {loss === null || loss === undefined ? (
          '—'
        ) : (
          <span className="flex flex-col">
            <span className={signTone(loss)}>{withShare(loss, after)}</span>
            {gross !== null && gross !== undefined && (
              <span className="font-sans text-[11px] text-muted">
                до комиссий {signedUsdt(gross)} USDT
              </span>
            )}
          </span>
        )}
      </CountRow>
      {preview.target !== null && preview.target !== undefined && (
        <CountRow label="Прибыль на цели">
          {preview.profitAtTarget === null || preview.profitAtTarget === undefined ? (
            '—'
          ) : (
            <span className={signTone(preview.profitAtTarget)}>
              {withShare(preview.profitAtTarget, after)}
            </span>
          )}
        </CountRow>
      )}
      {preview.levels.map((level) => (
        <CountRow key={level.level} label={`Рубеж +${plainPercent(Number(level.trigger))} %`}>
          {level.priceBefore === null || level.priceBefore === undefined
            ? '—'
            : `${priceWords(level.priceBefore)} · ${String(Number(level.quantityBefore))}`}
          {' → '}
          {priceWords(level.priceAfter)} · {Number(level.quantityAfter)}
        </CountRow>
      ))}
    </dl>
  );
}

/** The checks of the add, a failed one with its reason. */
function AddChecks({ checks }: { readonly checks: readonly EntryCheck[] }) {
  return (
    <div className="grid grid-cols-[110px_1fr] gap-3 text-xs">
      <span className="text-muted">Проверки</span>
      <ul aria-label="Проверки добавки" className="flex flex-col gap-1">
        {checks.map((check) => (
          <li
            key={check.code}
            data-code={check.code}
            data-passed={check.passed}
            className={`flex gap-2 ${check.passed ? 'text-text' : 'text-err'}`}
          >
            <span aria-hidden="true" className={check.passed ? 'text-ok' : 'text-err'}>
              {check.passed ? '✓' : '✕'}
            </span>
            <span>
              <span className="sr-only">{check.passed ? 'Пройдена: ' : 'Не пройдена: '}</span>
              {check.text}
            </span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Where an add is: waiting for its fills, filled at its price, or why it was cancelled or refused. */
function addState(add: TradeAdd): { text: string; tone: string } {
  switch (add.state) {
    case 'filled':
      return { text: 'исполнена', tone: 'text-ok' };
    case 'cancelled':
      return { text: add.reason ? `отменена: ${add.reason}` : 'отменена', tone: 'text-muted' };
    case 'rejected':
      return { text: add.reason ? `отклонена: ${add.reason}` : 'отклонена', tone: 'text-err' };
    default:
      return { text: 'ждёт исполнения', tone: 'text-warn' };
  }
}

/**
 * «Добавки» of the window of a trade (spec idea-trades «Добавка в окне сделки»): when each add was written, its sum, the
 * quantity and the price of its fills, and where it is or why it was cancelled. A trade without adds says so.
 */
export function AddsList({ trade }: { readonly trade: Trade }) {
  const coin = trade.symbol.replace(/USDT$/, '');
  const adds = trade.adds;
  return (
    <section aria-label="Добавки" className="grid grid-cols-[110px_1fr] gap-3 text-xs">
      <h3 className="text-xs font-semibold text-muted uppercase">Добавки</h3>
      {adds.length === 0 ? (
        <p className="text-muted">добавок нет</p>
      ) : (
        <ul className="flex flex-col gap-1">
          {adds.map((add) => {
            const state = addState(add);
            return (
              <li key={add.at} className="flex flex-wrap gap-x-3 font-mono">
                <span>{momentText(add.at)}</span>
                <span>{amountWords(add.amount)} USDT</span>
                {add.price !== null && add.price !== undefined && (
                  <span>
                    {Number(add.quantity)} {coin} по {priceWords(add.price)}
                  </span>
                )}
                <span className={`font-sans ${state.tone}`}>{state.text}</span>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
