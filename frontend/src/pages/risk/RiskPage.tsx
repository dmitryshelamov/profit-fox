import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { type ReactNode, useEffect, useState } from 'react';

import { exchangeAccountsKey, listExchangeAccounts } from '@/api/accounts';
import type { RequestError } from '@/api/client';
import {
  exchangeNames,
  getRiskSettings,
  halfWayText,
  liftHalt,
  maxProfitLevels,
  probeFee,
  type ProfitLevel,
  type RiskExchange,
  type RiskSettings,
  riskSettingsKeyOf,
  type RiskSettingsRequest,
  riskStateKey,
  saveRiskSettings,
} from '@/api/risk';
import { type LossLimitPreview, previewLossLimit, tradesKey } from '@/api/trades';
import { momentText } from '@/pages/market/format';
import { currencyWord, plural } from '@/pages/trades/format';
import { Button } from '@/shared/ui/Button';
import { Page, PageTitle } from '@/shared/ui/Page';
import { SelectField } from '@/shared/ui/SelectField';
import { Switch } from '@/shared/ui/Switch';
import { Tabs } from '@/shared/ui/Tabs';
import { TextField } from '@/shared/ui/TextField';

import { HaltBanner, RiskStrip } from './RiskStrip';
import { useRiskState } from './useRiskState';

/** The parameters of the form that are one number or one choice, by the names the API gives them. */
type Field = Exclude<keyof RiskSettingsRequest, 'profitProtection' | 'profitLevels'>;
type Draft = Readonly<Record<Field, string>>;

/** A row of a level as typed: its key in the list, the trigger and the share as text. */
interface LevelDraft {
  readonly key: number;
  readonly trigger: string;
  readonly share: string;
}

let nextLevelKey = 1;

const levelsOf = (levels: readonly ProfitLevel[] | null | undefined): readonly LevelDraft[] =>
  (levels ?? []).map((level) => ({
    key: nextLevelKey++,
    trigger: textOf(level.trigger),
    share: textOf(level.share),
  }));

const sameLevels = (one: readonly LevelDraft[], other: readonly LevelDraft[]) =>
  one.length === other.length &&
  one.every(
    (level, index) =>
      level.trigger === other[index]?.trigger && level.share === other[index]?.share,
  );

const textOf = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '' : String(value);

function draftOf(settings: RiskSettings): Draft {
  return {
    defaultAccountId: textOf(settings.defaultAccountId),
    defaultAmount: textOf(settings.defaultAmount),
    leverage: textOf(settings.leverage),
    maxAmount: textOf(settings.maxAmount),
    maxOpenTrades: textOf(settings.maxOpenTrades),
    maxTotalAmount: textOf(settings.maxTotalAmount),
    maxLossPercent: textOf(settings.maxLossPercent),
    maxDayLoss: textOf(settings.maxDayLoss),
    expiryMarginMinutes: textOf(settings.expiryMarginMinutes),
    entryWaitSeconds: textOf(settings.entryWaitSeconds),
    stopAttempts: textOf(settings.stopAttempts),
    breakevenTrigger: textOf(settings.breakevenTrigger),
    trailingTrigger: textOf(settings.trailingTrigger),
    trailingDistance: textOf(settings.trailingDistance),
    feePercent: textOf(settings.feePercent),
  };
}

/** The numeric fields of the set of an exchange: T-Invest has no leverage and no protection of the profit, only a fee. */
const numericFieldsOf = (exchange: RiskExchange): readonly Field[] => [
  'defaultAmount',
  ...(exchange === 'bybit' ? (['leverage'] as const) : []),
  'maxAmount',
  'maxOpenTrades',
  'maxTotalAmount',
  'maxLossPercent',
  'maxDayLoss',
  'expiryMarginMinutes',
  'entryWaitSeconds',
  'stopAttempts',
  ...(exchange === 'bybit'
    ? (['breakevenTrigger', 'trailingTrigger', 'trailingDistance'] as const)
    : (['feePercent'] as const)),
];

/** The fields of whole numbers: the server takes no fraction there. */
const wholeFields: readonly Field[] = [
  'leverage',
  'maxOpenTrades',
  'expiryMarginMinutes',
  'entryWaitSeconds',
  'stopAttempts',
];

/** The largest whole number the server takes. */
const maxWhole = 2_147_483_647;

/** A number as typed, with a comma for the point; NaN when it is not one. */
const numberOf = (text: string) => Number(text.trim().replace(',', '.'));

/**
 * The request of a draft: an empty field is none; a text that is not a finite number, or a fraction or too large a number
 * in a field of whole numbers, is told at its field before anything is sent (review R2). A row of a level with both fields
 * empty is no level; one with a field empty or not a number is told at the levels (change add-profit-protection).
 */
function requestOf(
  exchange: RiskExchange,
  draft: Draft,
  protection: boolean,
  levels: readonly LevelDraft[],
): { request: RiskSettingsRequest; local: RequestError[] } {
  const local: RequestError[] = [];
  const values: Record<string, number | string | null> = {
    defaultAccountId: draft.defaultAccountId === '' ? null : draft.defaultAccountId,
  };
  for (const field of numericFieldsOf(exchange)) {
    const text = draft[field].trim().replace(',', '.');
    const number = Number(text);
    if (text === '') {
      values[field] = null;
    } else if (!Number.isFinite(number)) {
      values[field] = null;
      local.push({ code: 'NotANumber', field, reason: 'Введите число' });
    } else if (
      wholeFields.includes(field) &&
      (!Number.isInteger(number) || Math.abs(number) > maxWhole)
    ) {
      values[field] = null;
      local.push({ code: 'NotWhole', field, reason: 'Введите целое число' });
    } else {
      values[field] = number;
    }
  }

  const profitLevels: ProfitLevel[] = [];
  for (const level of exchange === 'bybit' ? levels : []) {
    if (level.trigger.trim() === '' && level.share.trim() === '') {
      continue;
    }

    const trigger = numberOf(level.trigger);
    const share = numberOf(level.share);
    if (
      level.trigger.trim() === '' ||
      level.share.trim() === '' ||
      !Number.isFinite(trigger) ||
      !Number.isFinite(share)
    ) {
      if (!local.some((error) => error.field === 'profitLevels')) {
        local.push({
          code: 'NotANumber',
          field: 'profitLevels',
          reason: 'Введите порог и долю рубежа числами',
        });
      }

      continue;
    }

    profitLevels.push({ trigger, share });
  }

  return {
    request: {
      ...values,
      profitProtection: exchange === 'bybit' && protection,
      profitLevels,
    } as unknown as RiskSettingsRequest,
    local,
  };
}

/**
 * «Риск» (change take-idea-trades, spec trade-risk «Раздел „Риск“», «Стоп-кран на экране»; change take-moex-idea-trades,
 * «Вкладки раздела „Риск“»): a tab for each exchange — «Bybit» and «Т-Инвест» —, each with the state of the module, the halt
 * with «Снять запрет» and all parameters of its set saved by its own button. A tab opened stays mounted, so the edits of
 * one tab survive a visit to the other.
 */
export function RiskPage({
  exchange = 'bybit',
  onExchange,
}: {
  readonly exchange?: RiskExchange;
  readonly onExchange?: (exchange: RiskExchange) => void;
}) {
  const [visited, setVisited] = useState<ReadonlySet<RiskExchange>>(() => new Set([exchange]));
  const shown = visited.has(exchange) ? visited : new Set([...visited, exchange]);
  if (shown !== visited) {
    setVisited(shown);
  }

  const exchanges: readonly RiskExchange[] = ['bybit', 'tinvest'];
  return (
    <Page>
      <PageTitle
        title="Риск"
        hint="Пределы и защита сделок по идеям. Параметры действуют на следующие входы; открытые сделки они не меняют — кроме предела потери Bybit: он пересчитывает их стопы."
      />
      <Tabs
        label="Биржи"
        value={exchange}
        className="border-b border-line"
        tabs={exchanges.map((one) => ({ value: one, label: exchangeNames[one] }))}
        onChange={(next) => onExchange?.(next)}
      />
      {exchanges
        .filter((one) => shown.has(one))
        .map((one) => (
          <div
            key={one}
            hidden={one !== exchange}
            role="tabpanel"
            aria-label={`Риск ${exchangeNames[one]}`}
            className="flex flex-col gap-10"
          >
            <ExchangeRisk exchange={one} />
          </div>
        ))}
    </Page>
  );
}

/** The tab of one exchange: the line of the switches of the server, the halt, the state and the form. */
function ExchangeRisk({ exchange }: { readonly exchange: RiskExchange }) {
  const state = useRiskState(exchange);
  const settings = useQuery({
    queryKey: riskSettingsKeyOf(exchange),
    queryFn: () => getRiskSettings(exchange),
  });
  const share = exchange === 'tinvest';

  return (
    <>
      {settings.data?.savedAt != null && (
        <span className="text-xs text-muted">Сохранено {momentText(settings.data.savedAt)}</span>
      )}
      {state.isError && (
        <p role="alert" className="text-err">
          {state.error.message}
        </p>
      )}
      {share && state.data && !state.data.tradingEnabled && (
        <p role="status" className="text-warn">
          Торговля по акциям выключена на сервере: вход невозможен. Параметры набора править можно.
        </p>
      )}
      {share && state.data?.tradingEnabled && !state.data.shortsEnabled && (
        <p role="status" className="text-warn">
          Шорты по акциям выключены на сервере: вход в шорт невозможен. Параметры набора править
          можно.
        </p>
      )}
      {state.data?.halt.haltedAt != null && (
        <HaltWithLift exchange={exchange} halt={state.data.halt} />
      )}
      {state.data &&
        (state.data.limitsSet ? (
          <RiskStrip state={state.data} />
        ) : (
          <p
            role="status"
            className="rounded-[10px] border border-line bg-panel px-6 py-5 text-warn"
          >
            {share
              ? 'Пределы Т-Инвест не заданы: вход в идеи акций невозможен. Заполните параметры ниже и сохраните.'
              : 'Пределы не заданы: вход в идеи невозможен. Заполните параметры ниже и сохраните.'}
          </p>
        ))}
      {settings.isError && (
        <p role="alert" className="text-err">
          {settings.error.message}
        </p>
      )}
      {settings.data && <RiskForm exchange={exchange} saved={settings.data} />}
    </>
  );
}

function HaltWithLift({
  exchange,
  halt,
}: {
  readonly exchange: RiskExchange;
  readonly halt: NonNullable<ReturnType<typeof useRiskState>['data']>['halt'];
}) {
  const client = useQueryClient();
  const [refusal, setRefusal] = useState<string | null>(null);
  const lift = useMutation({
    mutationFn: () => liftHalt(exchange),
    onSuccess: (result) => {
      if (result.ok) {
        setRefusal(null);
        void client.invalidateQueries({ queryKey: riskStateKey });
      } else {
        setRefusal(result.reason);
      }
    },
    onError: (failure) => setRefusal(failure.message),
  });

  return (
    <HaltBanner halt={halt} exchange={exchange}>
      <div className="flex shrink-0 flex-col items-end gap-2">
        <Button disabled={lift.isPending} onClick={() => lift.mutate()}>
          Снять запрет
        </Button>
        {refusal !== null && (
          <p role="alert" className="max-w-[260px] text-right text-xs text-err">
            {refusal}
          </p>
        )}
      </div>
    </HaltBanner>
  );
}

function Group({
  title,
  hint,
  aside,
  children,
  className = '',
}: {
  readonly title: string;
  readonly hint: string;
  readonly aside?: ReactNode;
  readonly children: ReactNode;
  readonly className?: string;
}) {
  return (
    <section
      aria-label={title}
      className={`flex flex-col gap-4 rounded-[10px] border border-line bg-panel p-6 ${className}`}
    >
      <div className="flex items-start justify-between gap-4">
        <div className="flex flex-col gap-1">
          <h2 className="text-base font-bold">{title}</h2>
          <p className="text-xs text-muted">{hint}</p>
        </div>
        {aside}
      </div>
      {children}
    </section>
  );
}

/** How long after the last keystroke the preview of a new loss limit is asked for (design.md, decision 7). */
const previewDelayMs = 300;

/** A move of the price in percent with its sign and one digit after the point: `−5.0 %`. */
const signedPercent = (value: number) =>
  `${value < 0 ? '−' : value > 0 ? '+' : ''}${Math.abs(value).toFixed(1)} %`;

const stopMove = (row: LossLimitPreview) =>
  `${row.symbol} ${String(row.stop)} → ${String(row.newStop)}${row.priceKnown ? '' : ' (цена неизвестна)'}`;

const closeText = (row: LossLimitPreview) =>
  row.lossPercent === null || row.lossPercent === undefined
    ? row.symbol
    : `${row.symbol}, ${signedPercent(Number(row.lossPercent))}`;

/**
 * Under the loss limit, while the draft differs from the saved limit and is a number above nought (change
 * apply-loss-limit-to-open-trades, design.md, decision 7; spec trade-risk «Предупреждение о смене предела»): the trades the
 * new limit gives another stop, and those it closes by the market by the price now. Asked for a moment after the last
 * keystroke; an empty line is not shown, and nothing is shown while the answer is not there.
 */
function LossLimitWarning({
  exchange,
  draft,
  saved,
}: {
  readonly exchange: RiskExchange;
  readonly draft: string;
  readonly saved: number | string | null | undefined;
}) {
  const percent = numberOf(draft);
  const wanted =
    draft.trim() !== '' &&
    Number.isFinite(percent) &&
    percent > 0 &&
    (saved === null || saved === undefined || percent !== Number(saved))
      ? percent
      : null;
  const [asked, setAsked] = useState<number | null>(null);
  useEffect(() => {
    const timer = setTimeout(() => setAsked(wanted), previewDelayMs);
    return () => clearTimeout(timer);
  }, [wanted]);
  const preview = useQuery({
    queryKey: [...tradesKey, 'loss-limit-preview', asked],
    queryFn: () => previewLossLimit(asked ?? 0),
    enabled: exchange === 'bybit' && asked !== null && asked === wanted,
    retry: false,
  });

  // The limit of T-Invest moves no stop of an open trade (spec trade-risk «Предел потери Т-Инвест у открытых сделок»).
  if (exchange === 'tinvest') {
    return wanted === null ? null : (
      <p role="status" aria-label="Смена предела потери" className="text-xs text-muted">
        Открытые сделки по акциям сохраняют свои стопы: новый предел действует на следующие входы.
      </p>
    );
  }

  if (wanted === null || asked !== wanted || !preview.data) {
    return null;
  }

  const moves = preview.data.filter((row) => !row.closes);
  const closes = preview.data.filter((row) => row.closes);
  if (moves.length === 0 && closes.length === 0) {
    return null;
  }

  return (
    <div role="status" aria-label="Смена предела потери" className="flex flex-col gap-1 text-xs">
      {moves.length > 0 && (
        <p className="text-muted">Стоп сменится: {moves.map(stopMove).join(', ')}</p>
      )}
      {closes.length > 0 && (
        <p className="text-warn">Закроются по рынку: {closes.map(closeText).join('; ')}</p>
      )}
    </div>
  );
}

/**
 * The field of the fee of the broker with «Спросить у брокера» (spec trade-risk «Подсказка ставки комиссии»): the rate the
 * broker names for a purchase now, marked when it differs from the saved one, or the reason it did not answer. The hint
 * never changes the field or the saved rate.
 */
function FeeField({
  field,
  saved,
}: {
  readonly field: ReactNode;
  readonly saved: number | string | null | undefined;
}) {
  const probe = useMutation({ mutationFn: probeFee });
  const answer = probe.data;
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-end gap-3">
        {field}
        <Button disabled={probe.isPending} onClick={() => probe.mutate()}>
          Спросить у брокера
        </Button>
      </div>
      {probe.isError && (
        <p role="alert" className="text-xs text-err">
          {probe.error.message}
        </p>
      )}
      {answer && (
        <p role="status" aria-label="Подсказка комиссии" className="text-xs">
          {answer.percent === null ? (
            <span className="text-warn">{answer.problem ?? 'Брокер не назвал ставку'}</span>
          ) : (
            <>
              <span className="text-muted">
                по ответу брокера сейчас: {Number(answer.percent).toFixed(2)} %
              </span>
              {answer.differs && (
                <span className="text-warn">
                  {' '}
                  · отличается от сохранённой
                  {saved === null || saved === undefined ? '' : ` ${String(Number(saved))} %`}
                </span>
              )}
            </>
          )}
        </p>
      )}
    </div>
  );
}

function RiskForm({
  exchange,
  saved,
}: {
  readonly exchange: RiskExchange;
  readonly saved: RiskSettings;
}) {
  const client = useQueryClient();
  const share = exchange === 'tinvest';
  const money = currencyWord(share ? 'RUB' : 'USDT');
  // Only the accounts of the exchange: an idea of a pair of Bybit is entered by one of them, of a share by one of T-Invest.
  const accounts = useQuery({
    queryKey: exchangeAccountsKey(exchange),
    queryFn: () => listExchangeAccounts(exchange),
  });
  const base = draftOf(saved);
  const [edits, setEdits] = useState<Partial<Record<Field, string>>>({});
  const [errors, setErrors] = useState<readonly RequestError[]>([]);
  // The switch and the levels as saved, and as edited: null while not edited.
  const [baseLevels, setBaseLevels] = useState(() => levelsOf(saved.profitLevels));
  const [levelsEdit, setLevelsEdit] = useState<readonly LevelDraft[] | null>(null);
  const [protectionEdit, setProtectionEdit] = useState<boolean | null>(null);
  const value = (field: Field) => edits[field] ?? base[field];
  const levels = levelsEdit ?? baseLevels;
  const protection = protectionEdit ?? saved.profitProtection ?? false;
  const changed = [
    ...(Object.keys(edits) as Field[]).filter((field) => edits[field] !== base[field]),
    ...(protection !== (saved.profitProtection ?? false) ? ['profitProtection'] : []),
    ...(sameLevels(levels, baseLevels) ? [] : ['profitLevels']),
  ];
  const draft = Object.fromEntries(
    (Object.keys(base) as Field[]).map((field) => [field, value(field)]),
  ) as Draft;

  const save = useMutation({
    mutationFn: () => {
      const { request, local } = requestOf(exchange, draft, protection, levels);
      if (local.length > 0) {
        return Promise.resolve({ ok: false as const, errors: local });
      }

      return saveRiskSettings(exchange, request);
    },
    onSuccess: (result) => {
      if (result.ok) {
        client.setQueryData(riskSettingsKeyOf(exchange), result.value);
        void client.invalidateQueries({ queryKey: riskStateKey });
        setEdits({});
        setBaseLevels(levelsOf(result.value.profitLevels));
        setLevelsEdit(null);
        setProtectionEdit(null);
        setErrors([]);
      } else {
        setErrors(result.errors);
      }
    },
    onError: (failure) => setErrors([{ code: 'Failed', reason: failure.message }]),
  });

  const edit = (field: Field, text: string) => {
    setEdits((old) => ({ ...old, [field]: text }));
    setErrors((old) => old.filter((error) => error.field !== field));
  };
  const editLevels = (next: readonly LevelDraft[]) => {
    setLevelsEdit(next);
    setErrors((old) => old.filter((error) => error.field !== 'profitLevels'));
  };
  const errorsAt = (field: Field | 'profitLevels') =>
    errors.filter((error) => error.field === field).map((error) => error.reason);
  const general = errors.filter((error) => !error.field).map((error) => error.reason);

  const numberField = (field: Field, label: string, unit: string, className = 'w-[180px]') => {
    const reasons = errorsAt(field);
    const id = `risk-${field}`;
    return (
      <div className="flex flex-col gap-1.5">
        <label htmlFor={id} className="text-xs text-muted">
          {label}
        </label>
        <TextField
          id={id}
          mono
          inputMode="decimal"
          autoComplete="off"
          unit={unit}
          value={value(field)}
          aria-invalid={reasons.length > 0}
          aria-describedby={reasons.length > 0 ? `${id}-error` : undefined}
          className={`${className} ${reasons.length > 0 ? 'border-err' : ''}`}
          onChange={(event) => edit(field, event.target.value)}
        />
        {reasons.length > 0 && (
          <span id={`${id}-error`} role="alert" className="text-xs text-err">
            {reasons.join('; ')}
          </span>
        )}
      </div>
    );
  };

  const leverage = Number(value('leverage'));
  const leverageKnown =
    value('leverage').trim() !== '' && Number.isInteger(leverage) && leverage >= 1;
  const amount = Number(value('defaultAmount'));
  const accountReasons = errorsAt('defaultAccountId');
  const levelReasons = errorsAt('profitLevels');
  const breakeven = numberOf(value('breakevenTrigger'));
  const trailingStart = numberOf(value('trailingTrigger'));
  const trailingDistance = numberOf(value('trailingDistance'));

  return (
    <form
      aria-label="Параметры риска"
      className="flex flex-col gap-5"
      onSubmit={(event) => {
        event.preventDefault();
        if (changed.length > 0) {
          save.mutate();
        }
      }}
    >
      <div className="grid grid-cols-2 gap-5 max-[1000px]:grid-cols-1">
        <Group
          title="Размер сделки"
          hint={
            share
              ? 'С чем открывается диалог входа. Аккаунт и сумму в диалоге можно сменить; плеча у акций нет.'
              : 'С чем открывается диалог входа. Аккаунт и сумму в диалоге можно сменить, плечо — только здесь.'
          }
        >
          <div className="flex flex-wrap gap-4">
            <div className="flex flex-col gap-1.5">
              <label htmlFor="risk-defaultAccountId" className="text-xs text-muted">
                Аккаунт по умолчанию
              </label>
              <SelectField
                id="risk-defaultAccountId"
                className="w-[200px]"
                value={value('defaultAccountId')}
                aria-invalid={accountReasons.length > 0}
                onChange={(event) => edit('defaultAccountId', event.target.value)}
              >
                <option value="">Не выбран</option>
                {(accounts.data ?? []).map((account) => (
                  <option key={account.id} value={account.id}>
                    {account.name}
                  </option>
                ))}
              </SelectField>
              {accountReasons.length > 0 && (
                <span role="alert" className="text-xs text-err">
                  {accountReasons.join('; ')}
                </span>
              )}
            </div>
            {numberField('defaultAmount', 'Сумма по умолчанию', money, 'w-[160px]')}
            {!share && numberField('leverage', 'Плечо', '×', 'w-[120px]')}
          </div>
          {share ? (
            <p className="text-xs text-faint">
              Сумма — стоимость позиции; покупаются целые лоты, не дороже суммы.
            </p>
          ) : (
            <p className="text-xs text-faint">
              Сумма — стоимость позиции.
              {leverageKnown && amount > 0 && (
                <>
                  {' '}
                  Залог при {leverage}× — около {Math.round(amount / leverage)} USDT.
                </>
              )}{' '}
              Плечо — целое от 1 до 20.
            </p>
          )}
        </Group>
        <Group
          title="Пределы входа"
          hint="Вход сверх любого из трёх отклоняется. Считаются сделки всех аккаунтов."
        >
          <div className="flex flex-wrap gap-4">
            {numberField('maxAmount', 'Сумма на сделку', money, 'w-[160px]')}
            {numberField('maxOpenTrades', 'Открытых сделок', 'шт.', 'w-[140px]')}
            {numberField('maxTotalAmount', 'Общая сумма в сделках', money, 'w-[170px]')}
          </div>
        </Group>
        <Group
          title="Защита сделки"
          hint="У каждой сделки стоп на бирже. Он срабатывает, даже когда стенд выключен."
        >
          {numberField('maxLossPercent', 'Потеря на сделку не больше', '%')}
          {!share && leverageKnown && (
            <p className="text-xs text-muted">
              меньше {halfWayText(leverage)} % при плече {leverage}× — половина пути до ликвидации
            </p>
          )}
          {share && <p className="text-xs text-muted">больше 0 и меньше 50 %</p>}
          <LossLimitWarning
            exchange={exchange}
            draft={value('maxLossPercent')}
            saved={saved.maxLossPercent}
          />
          <p className="text-xs text-muted">
            Стоп идеи ближе предела — действует стоп идеи. Стопа нет или он дальше — стоп встаёт на
            заданный процент от цены в момент клика.
          </p>
        </Group>
        {share && (
          <Group
            title="Издержки"
            hint="Ставка комиссии брокера за сторону сделки: по ней считается оценка, пока брокер не назвал комиссию."
          >
            <FeeField
              field={numberField('feePercent', 'Комиссия брокера', '%', 'w-[150px]')}
              saved={saved.feePercent}
            />
            <p className="text-xs text-faint">от 0 до 1 % за сторону · на вход и на выход</p>
          </Group>
        )}
        <Group
          title="Стоп-кран"
          hint="Закрывает все сделки по рынку и запрещает вход, пока вы не снимете запрет."
        >
          {numberField('maxDayLoss', 'Убыток за день не больше', money)}
          <p className="text-xs text-muted">
            {share
              ? 'Считается: итоги сделок по акциям, закрытых за московские сутки, плюс результат открытых сейчас по последней цене основной сессии.'
              : 'Считается: итоги сделок, закрытых за сутки UTC, плюс результат открытых сейчас по цене маркировки Bybit.'}
          </p>
          <p className="text-xs text-warn">
            Работает, только пока работает торговый Worker. Без него сделки защищены своими стопами
            на бирже.
          </p>
        </Group>
      </div>
      {!share && (
        <Group
          title="Фиксация прибыли"
          hint="Что стенд делает, когда сделка ушла в плюс. Три части включаются по отдельности: пустые поля — часть выключена."
          aside={
            <span className="flex items-center gap-3 text-xs font-semibold">
              {protection ? 'Включена' : 'Выключена'}
              <Switch
                label="Фиксация прибыли"
                checked={protection}
                onChange={(next) => setProtectionEdit(next)}
              />
            </span>
          }
        >
          {!protection && (
            <p className="text-xs text-muted">
              Поля остаются на месте и сохраняются, но не действуют: новые сделки ведутся как раньше
              — только стоп и цель на бирже. Сделка, открытая с планом, свой план выполняет дальше.
            </p>
          )}
          <div className="grid grid-cols-3 gap-6 max-[1000px]:grid-cols-1">
            <div className="flex flex-col gap-3">
              <h3 className="text-[11px] font-semibold text-muted uppercase">Безубыток</h3>
              <div className="flex items-end gap-3">
                {numberField('breakevenTrigger', 'Перенести стоп в ноль после', '%', 'w-[150px]')}
                <span className="pb-1 text-xs text-faint">
                  от 0.2 до 20
                  <br />
                  пусто — выключено
                </span>
              </div>
              {Number.isFinite(breakeven) && breakeven > 0 && (
                <p className="text-xs text-muted">
                  Вход 100.00: цена прошла {(100 + breakeven).toFixed(2)} — стоп всей позиции встаёт
                  на 100.11. Это вход плюс комиссии входа и выхода.
                </p>
              )}
            </div>
            <fieldset aria-label="Рубежи" className="flex flex-col gap-3">
              <h3 className="text-[11px] font-semibold text-muted uppercase">Рубежи</h3>
              {levels.map((level, index) => {
                const number = index + 1;
                const put = (change: Partial<LevelDraft>) =>
                  editLevels(
                    levels.map((other) => (other === level ? { ...other, ...change } : other)),
                  );
                return (
                  <div key={level.key} className="flex items-end gap-2">
                    <label className="flex flex-col gap-1.5 text-xs text-muted">
                      {index === 0 && 'Цена прошла'}
                      <TextField
                        aria-label={`Цена прошла, рубеж ${String(number)}`}
                        mono
                        inputMode="decimal"
                        autoComplete="off"
                        unit="%"
                        value={level.trigger}
                        aria-invalid={levelReasons.length > 0}
                        className={`w-[110px] ${levelReasons.length > 0 ? 'border-err' : ''}`}
                        onChange={(event) => put({ trigger: event.target.value })}
                      />
                    </label>
                    <label className="flex flex-col gap-1.5 text-xs text-muted">
                      {index === 0 && 'Продать'}
                      <TextField
                        aria-label={`Продать, рубеж ${String(number)}`}
                        mono
                        inputMode="decimal"
                        autoComplete="off"
                        unit="% позиции"
                        value={level.share}
                        aria-invalid={levelReasons.length > 0}
                        className={`w-[160px] ${levelReasons.length > 0 ? 'border-err' : ''}`}
                        onChange={(event) => put({ share: event.target.value })}
                      />
                    </label>
                    <button
                      type="button"
                      aria-label={`Удалить рубеж ${String(number)}`}
                      className="h-8 cursor-pointer px-1 text-muted hover:text-text"
                      onClick={() => editLevels(levels.filter((other) => other !== level))}
                    >
                      ×
                    </button>
                  </div>
                );
              })}
              {levelReasons.length > 0 && (
                <span role="alert" className="text-xs text-err">
                  {levelReasons.join('; ')}
                </span>
              )}
              <div className="flex items-center gap-3">
                <Button
                  disabled={levels.length >= maxProfitLevels}
                  onClick={() =>
                    editLevels([...levels, { key: nextLevelKey++, trigger: '', share: '' }])
                  }
                >
                  + Добавить рубеж
                </Button>
                <span className="text-xs text-faint">
                  {levels.length >= maxProfitLevels
                    ? 'рубежей пять — больше добавить нельзя'
                    : 'до 5 строк · сумма долей не больше 100 %'}
                </span>
              </div>
              <p className="text-xs text-muted">
                Лимитные заявки на Bybit сразу после входа: исполняются и при выключенном стенде.
              </p>
            </fieldset>
            <div className="flex flex-col gap-3">
              <h3 className="text-[11px] font-semibold text-muted uppercase">Трейлинг</h3>
              <div className="flex flex-wrap gap-3">
                {numberField('trailingTrigger', 'Включить после', '%', 'w-[150px]')}
                {numberField('trailingDistance', 'Расстояние от лучшей цены', '%', 'w-[150px]')}
              </div>
              {Number.isFinite(trailingStart) &&
                trailingStart > 0 &&
                Number.isFinite(trailingDistance) &&
                trailingDistance > 0 && (
                  <p className="text-xs text-muted">
                    Вход 100.00: после {(100 + trailingStart).toFixed(2)} стоп идёт на{' '}
                    {trailingDistance.toFixed(2)} ниже лучшей цены и закрывает остаток позиции.
                    Ведёт Bybit, работает и при выключенном стенде.
                  </p>
                )}
              <span className="text-xs text-faint">оба поля или ни одного · пусто — выключено</span>
            </div>
          </div>
          <div className="flex flex-col gap-1 border-t border-line pt-3 text-xs">
            <p className="text-faint">
              Проценты — движение цены от цены входа, без плеча: +1 % цены при плече{' '}
              {leverageKnown ? leverage : 1}× — это +{leverageKnown ? leverage : 1} % к залогу.
            </p>
            <p className="text-warn">
              Стоп в ноль переносит стенд: пока торговый Worker не работает, стоп остаётся на
              прежнем месте.
            </p>
          </div>
        </Group>
      )}
      <Group
        title="Сроки и попытки"
        hint="Запас по времени и защита от сбоев. Пустыми не бывают: без правки действуют числа по умолчанию."
      >
        <div className="flex flex-wrap gap-8">
          <div className="flex flex-col gap-1.5">
            {numberField('expiryMarginMinutes', 'Не входить, если до срока идеи меньше', 'мин')}
            <span className="text-xs text-faint">
              от 1 до 60 · по умолчанию 1{share ? ' · в торговом времени' : ''}
            </span>
          </div>
          <div className="flex flex-col gap-1.5">
            {numberField('entryWaitSeconds', 'Ждать приёма входа', 'с')}
            <span className="text-xs text-faint">
              от 10 до 120 · по умолчанию 30. {share ? 'Брокер' : 'Bybit'} не принял заявку — отмена
            </span>
          </div>
          <div className="flex flex-col gap-1.5">
            {numberField('stopAttempts', 'Попыток вернуть стоп', 'шт.')}
            <span className="text-xs text-faint">
              от 1 до 10 · по умолчанию 3. Потом — закрытие по рынку
            </span>
          </div>
        </div>
      </Group>
      {general.length > 0 && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          {general.join('; ')}
        </p>
      )}
      <div className="flex items-center justify-between gap-4 rounded-[10px] border border-line bg-panel px-6 py-4">
        {changed.length > 0 ? (
          <span role="status" className="text-warn">
            {changed.length}{' '}
            {plural(changed.length, [
              'несохранённая правка',
              'несохранённые правки',
              'несохранённых правок',
            ])}{' '}
            · вход считает по прежним
          </span>
        ) : (
          <span role="status" className="text-muted">
            Правок нет.
            {saved.savedAt != null && <> Параметры сохранены {momentText(saved.savedAt)}.</>}
          </span>
        )}
        <span className="flex gap-2">
          <Button
            disabled={changed.length === 0 || save.isPending}
            onClick={() => {
              setEdits({});
              setLevelsEdit(null);
              setProtectionEdit(null);
              setErrors([]);
            }}
          >
            Сбросить правки
          </Button>
          <Button type="submit" variant="primary" disabled={changed.length === 0 || save.isPending}>
            Сохранить
          </Button>
        </span>
      </div>
    </form>
  );
}
