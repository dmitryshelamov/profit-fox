import { Link } from '@tanstack/react-router';
import { type ReactNode, useEffect, useState } from 'react';

import { type Account, freeText } from '@/api/accounts';
import type { EntryPreview } from '@/api/trades';
import { priceIn, priceWords, signTone } from '@/pages/market/format';
import { SelectField } from '@/shared/ui/SelectField';
import { TextField } from '@/shared/ui/TextField';

import { currencyWord, lotsWords, plainPercent, plural, signedIn } from './format';

/**
 * The parts the window of the entry by an idea and the window of the entry by hand share (change add-manual-trades,
 * design.md, decision 6): the delay of the input, the rows of the count, the plan of the protection of the profit, the
 * account and the amount, the checks and the refusal of the server.
 */

/** The checks shown in the left column, in this order; every other check, a failed one whatever its code, in the right. */
const leftChecks = ['amount', 'total', 'position', 'margin'];
/** The same for a share: the sums and the places in the left, the switches, the session and the broker in the right. */
const leftShareChecks = ['amount', 'total', 'open', 'position', 'pairTrade', 'minimum'];

export function useDebounced<T>(value: T, ms: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), ms);
    return () => clearTimeout(timer);
  }, [value, ms]);
  return debounced;
}

/** A positive number as typed, with a comma or a point; null for an empty or a wrong one. */
export const parseAmount = (text: string): number | null => {
  const number = Number(text.trim().replace(',', '.'));
  return text.trim() !== '' && Number.isFinite(number) && number > 0 ? number : null;
};

/** How far `level` is from `price`, in percent without a sign: `3`. */
export const percentOf = (price: number, level: number) =>
  plainPercent((Math.abs(level - price) / price) * 100);

export function Row({ label, children }: { readonly label: string; readonly children: ReactNode }) {
  return (
    <div className="grid grid-cols-[170px_1fr] gap-3 py-1">
      <dt className="text-muted">{label}</dt>
      <dd className="font-mono">{children}</dd>
    </div>
  );
}

/** The rows of the size of the entry: the quantity, the margin on Bybit, the loss at the stop and the profit at the target. */
export function SizeRows({
  preview,
  symbol,
  stock,
}: {
  readonly preview: EntryPreview;
  readonly symbol: string;
  readonly stock: boolean;
}) {
  const coin = symbol.replace(/USDT$/, '');
  const currency = preview.currency;
  const word = currencyWord(currency);
  const quantity = Number(preview.quantity);
  const lots = Number(preview.lots ?? 0);
  const amount = Number(preview.amount);
  const share = (value: number) =>
    amount > 0 ? plainPercent((Math.abs(value) / amount) * 100) : '0';
  return (
    <>
      <Row label="Количество">
        {stock ? (
          <>
            {lotsWords(lots)} · {quantity} {plural(quantity, ['акция', 'акции', 'акций'])} ≈{' '}
            {Number(preview.value).toFixed(2)} {word}
          </>
        ) : (
          <>
            {quantity} {coin} ≈ {Number(preview.value).toFixed(2)} USDT
          </>
        )}
      </Row>
      {!stock && <Row label="Залог">{Number(preview.margin).toFixed(2)} USDT</Row>}
      <Row label="Потеря на стопе">
        {preview.lossAtStop === null || preview.lossAtStop === undefined ? (
          '—'
        ) : (
          <span className="text-err">
            −{Math.abs(Number(preview.lossAtStop)).toFixed(2)} {word} · −
            {share(Number(preview.lossAtStop))} % суммы
          </span>
        )}
      </Row>
      <Row label="Прибыль на цели">
        {preview.profitAtTarget === null || preview.profitAtTarget === undefined ? (
          '—'
        ) : (
          <span className={signTone(preview.profitAtTarget)}>
            {signedIn(preview.profitAtTarget, currency)} ·{' '}
            {Number(preview.profitAtTarget) < 0 ? '−' : '+'}
            {share(Number(preview.profitAtTarget))} % суммы
          </span>
        )}
      </Row>
    </>
  );
}

/** A price in the currency of the count: a share in roubles, a pair as it is. */
export const pricedIn =
  (preview: EntryPreview, stock: boolean) => (value: number | string | null | undefined) =>
    stock ? priceIn(value, preview.currency) : priceWords(value);

export function Checks({
  preview,
  share,
}: {
  readonly preview: EntryPreview;
  readonly share: boolean;
}) {
  const places = share ? leftShareChecks : leftChecks;
  const left = preview.checks.filter((check) => places.includes(check.code));
  const right = preview.checks.filter((check) => !places.includes(check.code));
  const column = (label: string, items: typeof left) => (
    <ul aria-label={label} className="flex flex-col gap-1.5">
      {items.map((check) => (
        <li
          key={check.code}
          data-code={check.code}
          data-passed={check.passed}
          className={`flex gap-2 text-xs ${check.passed ? 'text-muted' : 'text-err'}`}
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
  );

  return (
    <div className="grid grid-cols-2 gap-x-6 border-t border-line pt-4">
      {column('Проверки слева', left)}
      {column('Проверки справа', right)}
    </div>
  );
}

/**
 * The block «Фиксация прибыли» (change add-profit-protection, spec trade-profit-protection «План в расчёте входа»): the plan
 * the trade would get from «Риск», in prices estimated from the price now — or that it is off or not set, with the way to
 * «Риск». Nothing in it is edited.
 */
export function ProfitPlanBlock({
  preview,
  coin,
}: {
  readonly preview: EntryPreview;
  readonly coin: string;
}) {
  const plan = preview.profitPlan;
  const levels = plan.levels;
  const skipped = levels.some((level) => level.skip !== null && level.skip !== undefined);
  return (
    <section
      aria-label="Фиксация прибыли"
      className="flex flex-col gap-1 border-t border-line pt-3"
    >
      <div className="flex items-baseline justify-between">
        <h3 className="text-[11px] font-semibold text-muted uppercase">Фиксация прибыли</h3>
        {plan.state === 'planned' && (
          <span className="text-[11px] text-faint">из настроек риска · оценка от текущей цены</span>
        )}
      </div>
      {plan.state === 'planned' ? (
        <dl className="flex flex-col">
          {plan.breakevenTrigger !== null && plan.breakevenTrigger !== undefined && (
            <Row label="Стоп в ноль">
              {priceWords(plan.breakevenPrice)} после {priceWords(plan.breakevenTriggerPrice)} (+
              {Number(plan.breakevenTrigger)} %)
            </Row>
          )}
          {levels.map((level) => (
            <Row
              key={level.number}
              label={`Рубеж ${String(level.number)} · +${String(Number(level.trigger))} %`}
            >
              {level.skip !== null && level.skip !== undefined ? (
                <span className="text-warn">
                  {level.skip}
                  {level.skip.startsWith('меньше минимума') ? ` ${coin}` : ''}
                </span>
              ) : level.price === null || level.price === undefined ? (
                `${String(Number(level.share))} % позиции`
              ) : (
                `${String(Number(level.quantity))} ${coin} по ${priceWords(level.price)} · ${String(Number(level.share))} %`
              )}
            </Row>
          ))}
          {plan.trailingTrigger !== null && plan.trailingTrigger !== undefined && (
            <Row label="Трейлинг">
              {plan.trailingDistancePrice === null || plan.trailingDistancePrice === undefined
                ? `${String(Number(plan.trailingDistance))} % от лучшей цены после +${String(Number(plan.trailingTrigger))} %`
                : `${String(Number(plan.trailingDistancePrice))} от лучшей цены после ${priceWords(plan.trailingActivePrice)}`}
            </Row>
          )}
          {skipped && (
            <p className="pt-1 text-xs text-muted">
              Вход возможен: такие рубежи не ставятся, остальной план действует.
            </p>
          )}
        </dl>
      ) : (
        <p className="text-xs text-muted">
          {plan.state === 'off' ? 'Выключена' : 'Не задана'} в «Риске»: сделку закроют стоп, цель
          или срок.{' '}
          <Link to="/risk" className="text-accent hover:underline">
            Настроить в «Риске» →
          </Link>
        </p>
      )}
    </section>
  );
}

/** The account of the entry with its free money, the amount and — on Bybit — the leverage of the settings. */
export function AccountFields({
  accounts,
  account,
  onAccount,
  amount,
  invalid,
  onAmount,
  preview,
  share,
}: {
  readonly accounts: readonly Account[];
  readonly account: string;
  readonly onAccount: (id: string) => void;
  readonly amount: string;
  readonly invalid: boolean;
  readonly onAmount: (text: string) => void;
  readonly preview: EntryPreview | undefined;
  readonly share: boolean;
}) {
  return (
    <div className="flex items-start gap-4">
      <label className="flex min-w-0 flex-1 flex-col gap-1.5 text-xs text-muted">
        Аккаунт
        <SelectField
          aria-label="Аккаунт"
          value={account}
          onChange={(event) => onAccount(event.target.value)}
        >
          {account === '' && <option value="">Не выбран</option>}
          {accounts.map((item) => (
            <option key={item.id} value={item.id}>
              {item.name}
            </option>
          ))}
        </SelectField>
        <span className="text-faint">
          {preview?.free === null || preview?.free === undefined
            ? share
              ? 'свободные рубли не прочитаны'
              : 'свободные USDT не прочитаны'
            : `свободно ${freeText(Number(preview.free))} ${share ? '₽' : 'USDT'}`}
        </span>
      </label>
      <label className="flex w-[150px] flex-col gap-1.5 text-xs text-muted">
        Сумма сделки
        <TextField
          aria-label="Сумма сделки"
          mono
          inputMode="decimal"
          unit={share ? '₽' : 'USDT'}
          value={amount}
          aria-invalid={invalid}
          className={invalid ? 'border-err' : ''}
          onChange={(event) => onAmount(event.target.value)}
        />
        <span className="text-faint">
          {share ? 'стоимость позиции, целые лоты' : 'стоимость позиции'}
        </span>
      </label>
      {!share && (
        <label className="flex w-[90px] flex-col gap-1.5 text-xs text-muted">
          Плечо
          <TextField
            aria-label="Плечо"
            mono
            readOnly
            value={preview ? `${String(preview.leverage)}×` : ''}
          />
          <span className="text-faint">из настроек</span>
        </label>
      )}
    </div>
  );
}

/** Why the server refused the entry: the window stays open with it. */
export function Refusal({ reasons }: { readonly reasons: readonly string[] }) {
  return reasons.length > 0 ? (
    <div role="alert" className="rounded-md border border-err bg-err-bg px-4 py-3 text-xs text-err">
      {reasons.map((reason) => (
        <p key={reason}>{reason}</p>
      ))}
    </div>
  ) : null;
}

/** The heading of an entry window with its «×». */
export function EntryHeading({ onClose }: { readonly onClose: () => void }) {
  return (
    <div className="flex items-center justify-between">
      <h2 className="text-base font-bold">Вход в сделку</h2>
      <button
        type="button"
        aria-label="Закрыть окно"
        className="cursor-pointer text-lg leading-none text-muted hover:text-text"
        onClick={onClose}
      >
        ×
      </button>
    </div>
  );
}
