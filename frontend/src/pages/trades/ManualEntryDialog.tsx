import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';

import { exchangeAccountsKey, listExchangeAccounts } from '@/api/accounts';
import { riskRefreshMs, riskStateKey } from '@/api/risk';
import { type EntryPreview, openManualTrade, previewManualEntry, tradesKey } from '@/api/trades';
import { momentText, priceWords } from '@/pages/market/format';
import { zoneLabel } from '@/shared/time';
import { Badge } from '@/shared/ui/Badge';
import { Button } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';
import { TextField } from '@/shared/ui/TextField';

import {
  AccountFields,
  Checks,
  EntryHeading,
  parseAmount,
  percentOf,
  ProfitPlanBlock,
  Refusal,
  Row,
  SizeRows,
  useDebounced,
} from './entryParts';
import { amountWords, fieldValue } from './format';

/** A price as typed: null for an empty field, NaN for one that is not a positive number. */
const parsePrice = (text: string): number | null =>
  text.trim() === '' ? null : (parseAmount(text) ?? Number.NaN);

/** How far a level is from the price now, signed: «−2.27 % от цены». */
function distanceText(price: number, level: number): string {
  const percent = ((level - price) / price) * 100;
  return `${percent >= 0 ? '+' : '−'}${Math.abs(percent).toFixed(2)} % от цены`;
}

/** The share of the limit of the loss the count names: «3», or null without a limit. */
const limitOf = (preview: EntryPreview | undefined): string | null =>
  preview?.limitStop === null || preview?.limitStop === undefined
    ? null
    : percentOf(Number(preview.price), Number(preview.limitStop));

/** The line under the field «Стоп»: the distance of a typed stop, the limit it gives way to, or what an empty one means. */
function stopHint(typed: number | null, preview: EntryPreview | undefined) {
  const limit = limitOf(preview);
  if (typed === null) {
    return <span>пусто — стоп по пределу{limit === null ? '' : ` ${limit} %`}</span>;
  }

  if (preview === undefined || Number.isNaN(typed)) {
    return null;
  }

  const price = Number(preview.price);
  const away = (price - typed) * (preview.side === 'short' ? -1 : 1) > 0;
  // Only once the count is of this very stop: a count of the stop typed before says nothing of it.
  const counted =
    preview.ideaStop !== null &&
    preview.ideaStop !== undefined &&
    Number(preview.ideaStop) === typed;
  if (away && counted && preview.stopSource === 'limit' && limit !== null) {
    return (
      <span className="text-warn">
        дальше предела {limit} % — уйдёт {priceWords(preview.stop)}
      </span>
    );
  }

  return <span className={away ? '' : 'text-err'}>{distanceText(price, typed)}</span>;
}

/** The line under the field «Цель»: the distance of a typed target or that an empty one gives none. */
function targetHint(typed: number | null, preview: EntryPreview | undefined) {
  if (typed === null) {
    return <span>пусто — без цели</span>;
  }

  if (preview === undefined || Number.isNaN(typed)) {
    return null;
  }

  const price = Number(preview.price);
  const toward = (typed - price) * (preview.side === 'short' ? -1 : 1) > 0;
  return <span className={toward ? 'text-ok' : 'text-err'}>{distanceText(price, typed)}</span>;
}

/** «Защитный стоп» of an entry by hand: the typed stop, the limit it gave way to, or the limit alone. */
function protectiveText(preview: EntryPreview): string {
  const price = Number(preview.price);
  if (preview.stop === null || preview.stop === undefined) {
    return 'стопа нет: задайте предел потери на сделку';
  }

  if (preview.stopSource === 'idea') {
    return preview.limitStop === null || preview.limitStop === undefined
      ? `ваш стоп ${priceWords(preview.stop)}`
      : `ваш стоп ${priceWords(preview.stop)} (предел ${percentOf(price, Number(preview.limitStop))} % — ${priceWords(preview.limitStop)})`;
  }

  const limit = `по пределу ${percentOf(price, Number(preview.stop))} % — ${priceWords(preview.stop)}`;
  return preview.ideaStop === null || preview.ideaStop === undefined
    ? `стоп не задан · ${limit}`
    : `${limit} (ваш ${priceWords(preview.ideaStop)} дальше)`;
}

/**
 * The window of the entry by hand without an idea (change add-manual-trades, design.md, decision 6; spec manual-trades «Окно
 * ручного входа»): the pair, the side and the price now; the stop, the target and the end — each may stay empty, the end in
 * the local time —, the account and the amount, the leverage of the settings; the count read at Bybit every 5 s and at
 * every change, the plan of the protection of the profit and the checks. The button names the action and the amount and
 * waits for every check; the refusal of the server stays in the window.
 */
export function ManualEntryDialog({
  symbol,
  side,
  onClose,
}: {
  readonly symbol: string;
  readonly side: 'long' | 'short';
  readonly onClose: () => void;
}) {
  const client = useQueryClient();
  const accounts = useQuery({
    queryKey: exchangeAccountsKey('bybit'),
    queryFn: () => listExchangeAccounts('bybit'),
  });
  // Empty until the owner changes them: the server fills them from the settings of «Риск».
  const [accountId, setAccountId] = useState<string | null>(null);
  const [amountText, setAmountText] = useState<string | null>(null);
  const [stopText, setStopText] = useState('');
  const [targetText, setTargetText] = useState('');
  const [until, setUntil] = useState<number | null>(null);
  const [refusal, setRefusal] = useState<readonly string[]>([]);

  const asked = {
    amountText: useDebounced(amountText, 300),
    stopText: useDebounced(stopText, 300),
    targetText: useDebounced(targetText, 300),
    until: useDebounced(until, 300),
  };
  const amount = asked.amountText === null ? null : parseAmount(asked.amountText);
  const stop = parsePrice(asked.stopText);
  const target = parsePrice(asked.targetText);
  const typedStop = parsePrice(stopText);
  const typedTarget = parsePrice(targetText);
  const invalid =
    (amountText !== null && parseAmount(amountText) === null) ||
    Number.isNaN(typedStop) ||
    Number.isNaN(typedTarget);
  const settled =
    asked.amountText === amountText &&
    asked.stopText === stopText &&
    asked.targetText === targetText &&
    asked.until === until;

  const preview = useQuery({
    queryKey: [
      ...tradesKey,
      'manual-preview',
      symbol,
      side,
      accountId,
      amount,
      stop,
      target,
      asked.until,
    ],
    queryFn: () =>
      previewManualEntry({ symbol, side, accountId, amount, stop, target, until: asked.until }),
    enabled: !invalid,
    placeholderData: keepPreviousData,
    refetchInterval: riskRefreshMs,
    retry: false,
  });
  const data = preview.data;
  const shownAmount = amountText ?? (data ? String(Number(data.amount)) : '');
  const shownAccount = accountId ?? data?.accountId ?? '';
  const typed = parseAmount(shownAmount);

  const enter = useMutation({
    mutationFn: () =>
      openManualTrade({
        symbol,
        side,
        accountId: accountId ?? data?.accountId ?? null,
        amount: typed,
        stop: typedStop,
        target: typedTarget,
        until,
      }),
    onSuccess: (result) => {
      if (result.ok) {
        void client.invalidateQueries({ queryKey: tradesKey });
        void client.invalidateQueries({ queryKey: riskStateKey });
        void client.invalidateQueries({ queryKey: ['ideas'] });
        void client.invalidateQueries({ queryKey: ['pair-ideas'] });
        onClose();
      } else {
        setRefusal(result.reasons);
      }
    },
    onError: (failure) => setRefusal([failure.message]),
  });

  const ready =
    data !== undefined &&
    data.passed &&
    !preview.isPlaceholderData &&
    !invalid &&
    typed !== null &&
    settled &&
    !enter.isPending;
  const changed = (set: (text: string) => void) => (text: string) => {
    setRefusal([]);
    set(text);
  };

  return (
    <Dialog label="Вход в сделку" className="w-[600px]" onClose={onClose}>
      <EntryHeading onClose={onClose} />
      <div className="flex flex-col gap-1">
        <span className="flex items-center gap-3">
          <span className="font-mono text-[15px] font-bold">{symbol}</span>
          <Badge tone={side === 'short' ? 'err' : 'ok'}>{side === 'short' ? 'шорт' : 'лонг'}</Badge>
        </span>
        <span className="text-xs text-muted">
          без идеи · по рынку · цена сейчас {data ? priceWords(data.price) : '—'}
        </span>
      </div>
      <div className="grid grid-cols-3 gap-4">
        <label className="flex flex-col gap-1.5 text-xs text-muted">
          Стоп
          <TextField
            aria-label="Стоп"
            mono
            inputMode="decimal"
            placeholder="по пределу"
            value={stopText}
            aria-invalid={Number.isNaN(typedStop)}
            className={Number.isNaN(typedStop) ? 'border-err' : ''}
            onChange={(event) => changed(setStopText)(event.target.value)}
          />
          <span data-testid="stop-hint" className="text-faint">
            {stopHint(typedStop, data)}
          </span>
        </label>
        <label className="flex flex-col gap-1.5 text-xs text-muted">
          Цель
          <TextField
            aria-label="Цель"
            mono
            inputMode="decimal"
            placeholder="—"
            value={targetText}
            aria-invalid={Number.isNaN(typedTarget)}
            className={Number.isNaN(typedTarget) ? 'border-err' : ''}
            onChange={(event) => changed(setTargetText)(event.target.value)}
          />
          <span data-testid="target-hint" className="text-faint">
            {targetHint(typedTarget, data)}
          </span>
        </label>
        <label className="flex flex-col gap-1.5 text-xs text-muted">
          Срок, {zoneLabel()}
          <input
            aria-label="Срок"
            type="datetime-local"
            step={60}
            value={until === null ? '' : fieldValue(until)}
            onChange={(event) => {
              setRefusal([]);
              const picked = new Date(event.target.value).getTime();
              setUntil(event.target.value === '' || Number.isNaN(picked) ? null : picked);
            }}
            className="h-9 rounded-md border border-line bg-app px-2 font-mono text-[13px] text-text"
          />
          <span data-testid="until-hint" className="text-faint">
            {until === null ? 'пусто — без срока' : `закроется по рынку ${momentText(until)}`}
          </span>
        </label>
      </div>
      <AccountFields
        accounts={accounts.data ?? []}
        account={shownAccount}
        onAccount={(id) => {
          setRefusal([]);
          setAccountId(id);
        }}
        amount={shownAmount}
        invalid={amountText !== null && parseAmount(amountText) === null}
        onAmount={changed(setAmountText)}
        preview={data}
        share={false}
      />
      {preview.isError && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          Расчёт не получен: {preview.error.message}
        </p>
      )}
      {data && (
        <dl aria-label="Расчёт входа" className="flex flex-col border-t border-line pt-3">
          <SizeRows preview={data} symbol={symbol} stock={false} />
          <Row label="Защитный стоп">
            <span className={data.stopSource === 'limit' ? 'text-warn' : ''}>
              {protectiveText(data)}
            </span>
          </Row>
          <Row label="Закрытие по сроку">
            {data.until === null || data.until === undefined
              ? 'нет · до стопа, цели или «Закрыть»'
              : `${momentText(data.until)} по рынку`}
          </Row>
        </dl>
      )}
      {data && <ProfitPlanBlock preview={data} coin={symbol.replace(/USDT$/, '')} />}
      {data && <Checks preview={data} share={false} />}
      <Refusal reasons={refusal} />
      <span className="flex justify-end gap-2">
        <Button onClick={onClose}>Отмена</Button>
        <Button
          variant="primary"
          disabled={!ready}
          onClick={() => {
            setRefusal([]);
            enter.mutate();
          }}
        >
          {side === 'short' ? 'Продать' : 'Купить'} на {typed === null ? '—' : amountWords(typed)}{' '}
          USDT
        </Button>
      </span>
    </Dialog>
  );
}
