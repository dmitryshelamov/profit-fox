import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';

import { exchangeAccountsKey, listExchangeAccounts } from '@/api/accounts';
import type { Idea } from '@/api/ideas';
import { riskRefreshMs, riskStateKey } from '@/api/risk';
import { scoreText } from '@/api/scoring';
import { type EntryPreview, openTrade, previewEntry, tradesKey } from '@/api/trades';
import { changeText, momentText, tradingLeftText } from '@/pages/market/format';
import { Badge } from '@/shared/ui/Badge';
import { Button } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';

import {
  AccountFields,
  Checks,
  EntryHeading,
  parseAmount,
  percentOf,
  pricedIn,
  ProfitPlanBlock,
  Refusal,
  Row,
  SizeRows,
  useDebounced,
} from './entryParts';
import { amountWords } from './format';

function Count({ preview, idea }: { readonly preview: EntryPreview; readonly idea: Idea }) {
  const price = Number(preview.price);
  const stock = idea.exchange === 'tinvest';
  const priced = pricedIn(preview, stock);
  const protective =
    preview.stopSource === 'idea'
      ? `стоп идеи ${priced(preview.stop)} (предел ${percentOf(price, Number(preview.limitStop))} % — ${priced(preview.limitStop)})`
      : preview.ideaStop === null || preview.ideaStop === undefined
        ? `у идеи стопа нет · по пределу ${percentOf(price, Number(preview.stop))} % — ${priced(preview.stop)}`
        : `стоп идеи ${priced(preview.ideaStop)} дальше предела · по пределу ${percentOf(price, Number(preview.stop))} % — ${priced(preview.stop)}`;
  const toward = (value: number | string | null | undefined) =>
    value === null || value === undefined ? '—' : changeText(value);

  return (
    <>
      <div className="rounded-md border border-line bg-panel-2 p-4">
        <table aria-label="Уровни входа" className="w-full text-left text-[13px]">
          <thead className="text-[11px] text-muted uppercase">
            <tr>
              <th className="font-semibold" />
              <th className="text-left font-semibold">Идея</th>
              <th className="text-left font-semibold">Сейчас</th>
              <th className="text-left font-semibold">От текущей цены</th>
            </tr>
          </thead>
          <tbody className="font-mono">
            <tr>
              <td className="font-sans text-muted">Цена входа</td>
              <td>{priced(preview.ideaEntry)}</td>
              <td>{priced(preview.price)}</td>
              <td className="text-muted">
                {changeText(price / Number(preview.ideaEntry) - 1)} к идее
              </td>
            </tr>
            <tr>
              <td className="font-sans text-muted">Стоп</td>
              <td className="text-err">{priced(preview.ideaStop)}</td>
              <td className="text-err">{priced(preview.stop)}</td>
              <td className="text-err">{toward(preview.stopDistance)}</td>
            </tr>
            <tr>
              <td className="font-sans text-muted">Цель</td>
              <td className="text-ok">{priced(preview.ideaTarget)}</td>
              <td className="text-ok">{priced(preview.target)}</td>
              <td className="text-ok">{toward(preview.targetDistance)}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <dl aria-label="Расчёт входа" className="flex flex-col border-t border-line pt-3">
        <SizeRows preview={preview} symbol={idea.symbol} stock={stock} />
        <Row label="Защитный стоп">
          <span className={preview.stopSource === 'limit' ? 'text-warn' : ''}>{protective}</span>
        </Row>
        <Row label="Закрытие по сроку">
          {stock && preview.untilKnown === false ? (
            <>через {tradingLeftText(Number(preview.tradingLeft ?? 0))} · по рынку</>
          ) : (
            <>{momentText(preview.until)} по рынку</>
          )}
        </Row>
      </dl>
    </>
  );
}

/**
 * The entry dialog (change take-idea-trades, spec idea-trades «Диалог входа», «Расчёт перед входом»): the idea, its levels
 * against the price now, the account and the amount, the count read at Bybit every 5 s and at every change, the plan of the
 * protection of the profit (change add-profit-protection), and the checks.
 * The button names the action and the amount and waits for every check; the refusal of the server stays in the dialog.
 */
export function EntryDialog({
  idea,
  onClose,
}: {
  readonly idea: Idea;
  readonly onClose: () => void;
}) {
  const client = useQueryClient();
  // Only the accounts of the exchange of the idea: a pair of Bybit is entered by an account of Bybit, a share by one of
  // T-Invest (change add-tinvest-accounts, take-moex-idea-trades).
  const share = idea.exchange === 'tinvest';
  const accounts = useQuery({
    queryKey: exchangeAccountsKey(share ? 'tinvest' : 'bybit'),
    queryFn: () => listExchangeAccounts(share ? 'tinvest' : 'bybit'),
  });
  // Empty until the owner changes them: the server fills them from the settings of «Риск».
  const [accountId, setAccountId] = useState<string | null>(null);
  const [amountText, setAmountText] = useState<string | null>(null);
  const asked = useDebounced(amountText, 300);
  const amount = asked === null ? null : parseAmount(asked);
  const invalid = amountText !== null && parseAmount(amountText) === null;
  const preview = useQuery({
    queryKey: [...tradesKey, 'preview', idea.id, accountId, amount],
    queryFn: () => previewEntry({ ideaId: idea.id, accountId, amount }),
    enabled: !invalid,
    placeholderData: keepPreviousData,
    refetchInterval: riskRefreshMs,
    retry: false,
  });
  const data = preview.data;
  const [refusal, setRefusal] = useState<readonly string[]>([]);
  const enter = useMutation({
    mutationFn: () =>
      openTrade({
        ideaId: idea.id,
        accountId: accountId ?? data?.accountId ?? null,
        // The amount the dialog shows, as the button names it — not the default of the settings now (review R4).
        amount: parseAmount(shownAmount),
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

  const shownAmount = amountText ?? (data ? String(Number(data.amount)) : '');
  const shownAccount = accountId ?? data?.accountId ?? '';
  const typed = parseAmount(shownAmount);
  const side = idea.side === 'short' ? 'Продать' : 'Купить';
  const ready =
    data !== undefined &&
    data.passed &&
    !preview.isPlaceholderData &&
    !invalid &&
    typed !== null &&
    amountText === asked &&
    !enter.isPending;

  return (
    <Dialog label="Вход в сделку" className="w-[700px]" onClose={onClose}>
      <EntryHeading onClose={onClose} />
      <div className="flex flex-col gap-1">
        <span className="flex items-center gap-3">
          <span className="font-mono text-[15px] font-bold">
            {share && data?.company ? `${idea.symbol} · ${data.company}` : idea.symbol}
          </span>
          <Badge tone={idea.side === 'short' ? 'err' : 'ok'}>
            {idea.side === 'short' ? 'шорт' : 'лонг'}
          </Badge>
        </span>
        <span className="text-xs text-muted">
          {idea.strategy} v{String(idea.version)} · {idea.timeframe} · балл {scoreText(idea.score)}{' '}
          · появилась {momentText(idea.moment)} · срок {momentText(idea.until)}
        </span>
      </div>
      {preview.isError && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          Расчёт не получен: {preview.error.message}
        </p>
      )}
      {data && <Count preview={data} idea={idea} />}
      <AccountFields
        accounts={accounts.data ?? []}
        account={shownAccount}
        onAccount={setAccountId}
        amount={shownAmount}
        invalid={invalid}
        onAmount={(text) => {
          setRefusal([]);
          setAmountText(text);
        }}
        preview={data}
        share={share}
      />
      {data && !share && <ProfitPlanBlock preview={data} coin={idea.symbol.replace(/USDT$/, '')} />}
      {data && <Checks preview={data} share={share} />}
      <Refusal reasons={refusal} />
      {share && idea.side === 'short' && (
        <p className="text-xs text-muted">
          Это шорт на маржинальном счёте: плата за перенос позиции через ночь в расчёт не входит.
        </p>
      )}
      {share && idea.side !== 'short' && (
        <p className="text-xs text-muted">Плата брокера за перенос в расчёт не входит.</p>
      )}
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
          {side} на {typed === null ? '—' : amountWords(typed)} {share ? '₽' : 'USDT'}
        </Button>
      </span>
    </Dialog>
  );
}
