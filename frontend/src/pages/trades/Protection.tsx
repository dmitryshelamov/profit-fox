import { useMutation } from '@tanstack/react-query';
import { type ReactNode, useRef, useState } from 'react';

import {
  changeTradePlan,
  dropTradeHandStop,
  type PlanError,
  setTradeHandStop,
  type StopChanged,
  type Trade,
  type TradePlan,
} from '@/api/trades';
import { priceWords } from '@/pages/market/format';
import { Button } from '@/shared/ui/Button';

import { isShare, limitPercent } from './tradeColumns';

type Level = Trade['levels'][number];

/** A number typed in a field, a comma allowed; null for a blank or a word. */
function typed(text: string): number | null {
  const clean = text.trim().replace(',', '.');
  if (clean === '') {
    return null;
  }

  const value = Number(clean);
  return Number.isFinite(value) ? value : null;
}

const fieldText = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '' : String(Number(value));

const isNumber = (value: number | string | null | undefined): value is number | string =>
  value !== null && value !== undefined && !Number.isNaN(Number(value));

/** The price `percent` away from the entry on the side of the profit of the trade. */
const priceAt = (trade: Trade, percent: number) =>
  Number(trade.entryPrice) * (1 + (trade.side === 'long' ? percent : -percent) / 100);

/** What a level says of itself (change edit-trade-stop-and-plan, spec idea-trades «Защита в окне сделки»). */
function levelState(level: Level | undefined): { text: string; refused: boolean } {
  switch (level?.status) {
    case 'filled':
      return { text: 'исполнен', refused: false };
    case 'sent':
      return { text: 'стоит', refused: false };
    case 'pending':
      return { text: 'ставится на бирже', refused: false };
    case 'rejected':
      return { text: level.refusal ?? 'Bybit отклонил заявку', refused: true };
    case 'cancelled':
      return { text: level.refusal ?? 'заявка снята', refused: true };
    default:
      return { text: '', refused: false };
  }
}

/** The state of the trailing stop of a trade that has one. */
function trailingState(trade: Trade): { text: string; refused: boolean } {
  switch (trade.trailing) {
    case 'placed':
      return { text: 'стоит', refused: false };
    case 'clearing':
      return { text: 'снимается на бирже', refused: false };
    case 'refused':
      return { text: trade.trailingRefusal ?? 'Bybit отклонил запрос', refused: true };
    default:
      return { text: 'ставится на бирже', refused: false };
  }
}

const breakevenText = (trade: Trade) =>
  isNumber(trade.breakevenTrigger)
    ? `после +${String(Number(trade.breakevenTrigger))} %${isNumber(trade.breakevenPrice) ? ` → ${priceWords(trade.breakevenPrice)}` : ''}`
    : 'не задан';

function Row({
  label,
  children,
  top = false,
}: {
  readonly label: string;
  readonly children: ReactNode;
  /** The label stands at the top of a tall value, not at its first line. */
  readonly top?: boolean;
}) {
  return (
    <div className="grid grid-cols-[110px_1fr] items-start gap-3">
      <span className={`text-muted ${top ? 'pt-1.5' : ''}`}>{label}</span>
      <div className="font-mono">{children}</div>
    </div>
  );
}

/** A stop set by hand in the window (change hand-stop-over-loss-limit, design.md, decision 1). */
const byHand = (trade: Trade) => trade.stopSource === 'hand';

/** The stop of the field «Стоп идеи»: the stop set by hand, or else the stop of the idea at the click (decision 9). */
const fieldStop = (trade: Trade) => (byHand(trade) ? trade.stop : trade.ideaStop);

/**
 * The name of the field of the stop: «Стоп идеи», or «Стоп» for a trade by hand, whose typed stop has the place of the stop of
 * an idea (change add-manual-trades, design.md, decision 2).
 */
const stopLabel = (trade: Trade) => (trade.manual ? 'Стоп' : 'Стоп идеи');

/** A price of the trade: in roubles for a share (change edit-share-trade-stop-and-end). */
const priceOf = (trade: Trade, value: number | string | null | undefined) =>
  isShare(trade) ? `${priceWords(value)} ₽` : priceWords(value);

/**
 * The stop of the trade in force with where it comes from: «стоп идеи», «по пределу N %» — of a share «по пределу потери N %»,
 * as its window said before (change take-moex-idea-trades) —, «руками» or «в ноль».
 */
function ActiveStop({ trade }: { readonly trade: Trade }) {
  const limit = limitPercent(trade);
  const note = trade.breakeven
    ? 'в ноль'
    : byHand(trade)
      ? 'руками'
      : limit === null
        ? trade.manual
          ? 'ваш стоп'
          : 'стоп идеи'
        : `по пределу${isShare(trade) ? ' потери' : ''} ${limit} %`;
  return (
    <>
      {priceWords(trade.activeStop)} · <span className="font-sans text-muted">{note}</span>
    </>
  );
}

/**
 * The protection of a trade in its window (change edit-trade-stop-and-plan, design.md, decision 10; spec idea-trades «Защита в
 * окне сделки»): the stop of the idea and the stop in force, the breakeven, the levels and the trailing stop. An open trade
 * edits the stop, the levels not filled and the trailing stop; a trade in any other state shows them as text. Drafts are local
 * state, so the window reading the trade again does not wipe them.
 */
export function Protection({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const open = trade.state === 'open';
  return (
    <section
      aria-label="Защита сделки"
      data-testid="trade-protection"
      className="flex flex-col gap-2"
    >
      <h3 className="flex items-baseline gap-3 text-xs font-semibold text-muted uppercase">
        Защита сделки
        <span className="font-normal normal-case">
          {/* A trade by hand has no idea to keep (review of change add-manual-trades). */}
          {trade.manual
            ? 'только эта сделка: «Риск» не меняется'
            : 'только эта сделка: идея и «Риск» не меняются'}
        </span>
      </h3>
      {open ? (
        <>
          <StopEditor trade={trade} onRefresh={onRefresh} />
          <Row label="Безубыток">
            {breakevenText(trade)}
            {isNumber(trade.breakevenTrigger) && (
              <span className="ml-3 font-sans text-xs text-faint">из «Риска», не меняется</span>
            )}
          </Row>
          <PlanEditor trade={trade} onRefresh={onRefresh} />
        </>
      ) : (
        <>
          <Row label="Стоп сделки">
            <ActiveStop trade={trade} />
          </Row>
          <PlanText trade={trade} />
        </>
      )}
    </section>
  );
}

/**
 * The stop of an open trade (change hand-stop-over-loss-limit, design.md, decision 9): the stop in force with «Вернуть к
 * риску» while it is set by hand, and the field «Стоп идеи» — the stop by hand, or else the stop of the idea at the click —
 * with «Сохранить стоп», which sets the price typed as the stop by hand. The line under the field says the stop is being
 * set at Bybit or gives the refusal of Bybit; a refusal of the server to either button stands under it. A trade of a share
 * (change edit-share-trade-stop-and-end, design.md, decision 5) has the same editor: its prices in roubles, its stop set at
 * the broker — the server puts it on the step of the price of the share.
 */
export function StopEditor({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const [draft, setDraft] = useState<string | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const current = fieldStop(trade);
  const saved = fieldText(current);
  const text = draft ?? saved;
  const value = typed(text);
  const valid = value !== null && value > 0;
  const same = valid && isNumber(current) && value === Number(current);
  const answered = {
    onSuccess: async (result: StopChanged) => {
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
    mutationFn: (price: number) => setTradeHandStop(trade.id, price),
    ...answered,
  });
  const drop = useMutation({ mutationFn: () => dropTradeHandStop(trade.id), ...answered });

  return (
    <>
      <div className="grid grid-cols-[110px_1fr] items-center gap-3">
        <span className="text-muted">Стоп сделки</span>
        <span className="flex items-center gap-2">
          <span className="font-mono">
            <ActiveStop trade={trade} />
          </span>
          <span className="flex-1" />
          {byHand(trade) && (
            <Button
              disabled={drop.isPending || save.isPending}
              onClick={() => {
                setRefusal(null);
                drop.mutate();
              }}
            >
              Вернуть к риску
            </Button>
          )}
        </span>
      </div>
      <div className="grid grid-cols-[110px_1fr] items-start gap-3">
        <label htmlFor="trade-idea-stop" className="pt-1.5 text-muted">
          {stopLabel(trade)}
        </label>
        <div className="flex flex-col gap-1.5">
          <span className="flex items-center gap-2">
            <input
              id="trade-idea-stop"
              type="text"
              inputMode="decimal"
              value={text}
              onChange={(event) => {
                setRefusal(null);
                setDraft(event.target.value);
              }}
              className={`h-8 w-32 rounded-md border bg-app px-2 font-mono ${text !== '' && !valid ? 'border-err' : 'border-line'}`}
            />
            {isNumber(current) && (
              <span className="text-xs text-muted">сейчас {priceOf(trade, current)}</span>
            )}
            <span className="flex-1" />
            <Button
              variant="primary"
              disabled={!valid || same || save.isPending || drop.isPending}
              onClick={() => {
                if (value !== null) {
                  save.mutate(value);
                }
              }}
            >
              Сохранить стоп
            </Button>
          </span>
          <span data-testid="stop-state" className="text-xs">
            {trade.stopMoved ? (
              <span className="text-warn">
                {isShare(trade) ? 'ставится у брокера' : 'ставится на бирже'}
              </span>
            ) : trade.stopRefusal ? (
              <span className="text-err">{trade.stopRefusal}</span>
            ) : null}
          </span>
          {refusal !== null && (
            <p role="alert" className="text-err">
              {refusal}
            </p>
          )}
        </div>
      </div>
    </>
  );
}

/** A level the owner edits: its fields as typed, and the number of the level at the server when it is not new. */
interface DraftLevel {
  readonly key: string;
  readonly level: number | null;
  readonly trigger: string;
  readonly share: string;
}

interface Draft {
  readonly levels: readonly DraftLevel[];
  readonly trailingTrigger: string;
  readonly trailingDistance: string;
}

const standing = (trade: Trade) => trade.levels.filter((level) => level.status !== 'filled');

/** The plan of the trade as the fields of the window start from. */
function draftOf(trade: Trade): Draft {
  return {
    levels: standing(trade).map((level) => ({
      key: `level-${String(level.level)}`,
      level: level.level as number,
      trigger: fieldText(level.trigger),
      share: fieldText(level.share),
    })),
    trailingTrigger: fieldText(trade.trailingTrigger),
    trailingDistance: fieldText(trade.trailingDistance),
  };
}

const cell = 'h-8 w-20 rounded-md border bg-app px-2 font-mono disabled:opacity-45';

/**
 * The levels and the trailing stop of an open trade (design.md, decision 10): the levels filled read only, the others with
 * their trigger and share, «+ рубеж», the trailing stop and one «Сохранить план». The price and the quantity of a row not
 * saved are counted here from the entry and the quantity of the trade as a hint; the server decides, and its refusals
 * stand at their rows with the input kept.
 */
function PlanEditor({
  trade,
  onRefresh,
}: {
  readonly trade: Trade;
  readonly onRefresh: () => Promise<void>;
}) {
  const [draft, setDraft] = useState<Draft | null>(null);
  const [errors, setErrors] = useState<readonly PlanError[]>([]);
  const [refusal, setRefusal] = useState<string | null>(null);
  const added = useRef(0);
  const current = draft ?? draftOf(trade);
  const filled = trade.levels.filter((level) => level.status === 'filled');
  const coin = trade.symbol.replace(/USDT$/, '');
  const edit = (next: Draft) => {
    setErrors([]);
    setRefusal(null);
    setDraft(next);
  };

  const parsed = current.levels.map((row) => ({
    trigger: typed(row.trigger),
    share: typed(row.share),
  }));
  const trailingTrigger = typed(current.trailingTrigger);
  const trailingDistance = typed(current.trailingDistance);
  const invalid =
    parsed.some((row) => row.trigger === null || row.share === null) ||
    (current.trailingTrigger.trim() !== '' && trailingTrigger === null) ||
    (current.trailingDistance.trim() !== '' && trailingDistance === null);

  const save = useMutation({
    mutationFn: (plan: TradePlan) => changeTradePlan(trade.id, plan),
    onSuccess: async (result) => {
      if (result.ok) {
        setErrors([]);
        setRefusal(null);
        await onRefresh();
        setDraft(null);
      } else {
        setErrors(result.errors);
        setRefusal(result.errors.length === 0 ? result.reason : null);
      }
    },
    onError: (failure) => setRefusal(failure.message),
  });
  const send = () =>
    save.mutate({
      levels: parsed.map((row) => ({ trigger: row.trigger ?? 0, share: row.share ?? 0 })),
      trailingTrigger,
      trailingDistance,
    });

  const errorOf = (field: string) =>
    errors
      .filter((one) => one.field === field)
      .map((one) => one.reason)
      .join('; ');
  const general = [
    ...errors
      .filter((one) => one.field === 'levels' || one.field === null)
      .map((one) => one.reason),
    ...(refusal === null ? [] : [refusal]),
  ];

  return (
    <div className="flex flex-col gap-2">
      <Row label="Рубежи" top>
        <div className="flex flex-col gap-2">
          {filled.length + current.levels.length > 0 && (
            <table className="w-full text-left text-xs">
              <thead className="text-faint uppercase">
                <tr>
                  <th className="pb-1 font-semibold">Порог</th>
                  <th className="pb-1 font-semibold">Доля</th>
                  <th className="pb-1 font-semibold">Цена</th>
                  <th className="pb-1 font-semibold">Кол-во</th>
                  <th className="pb-1 font-semibold">Состояние</th>
                  <th />
                </tr>
              </thead>
              <tbody>
                {filled.map((level) => (
                  <tr key={`filled-${String(level.level)}`} data-testid="level-row">
                    <td className="py-0.5 pr-2">
                      <input
                        aria-label={`Порог рубежа ${String(level.level)}`}
                        disabled
                        value={`+${fieldText(level.trigger)} %`}
                        readOnly
                        className={`${cell} border-line`}
                      />
                    </td>
                    <td className="py-0.5 pr-2">
                      <input
                        aria-label={`Доля рубежа ${String(level.level)}`}
                        disabled
                        value={`${fieldText(level.share)} %`}
                        readOnly
                        className={`${cell} border-line`}
                      />
                    </td>
                    <td className="pr-2">{priceWords(level.price)}</td>
                    <td className="pr-2">
                      {fieldText(level.quantity)} {coin}
                    </td>
                    <td className="pr-2 font-sans text-ok">исполнен</td>
                    <td>
                      <Button
                        variant="plain"
                        size="sm"
                        disabled
                        aria-label={`Убрать рубеж ${String(level.level)}`}
                      >
                        ×
                      </Button>
                    </td>
                  </tr>
                ))}
                {current.levels.map((row, index) => {
                  const number = filled.length + index + 1;
                  const source = trade.levels.find((level) => level.level === row.level);
                  const { trigger, share } = parsed[index] ?? { trigger: null, share: null };
                  const unchanged =
                    source !== undefined &&
                    trigger === Number(source.trigger) &&
                    share === Number(source.share);
                  const price =
                    unchanged && isNumber(source.price)
                      ? Number(source.price)
                      : trigger === null
                        ? null
                        : priceAt(trade, trigger);
                  const quantity = unchanged
                    ? Number(source.quantity)
                    : share === null
                      ? null
                      : (Number(trade.quantity) * share) / 100;
                  const state = levelState(source);
                  const problem = errorOf(`levels[${String(index)}]`);
                  const change = (patch: Partial<DraftLevel>) =>
                    edit({
                      ...current,
                      levels: current.levels.map((one, at) =>
                        at === index ? { ...one, ...patch } : one,
                      ),
                    });
                  return (
                    <RowWithError key={row.key} problem={problem}>
                      <td className="py-0.5 pr-2">
                        <input
                          aria-label={`Порог рубежа ${String(number)}`}
                          inputMode="decimal"
                          value={row.trigger}
                          onChange={(event) => change({ trigger: event.target.value })}
                          className={`${cell} ${problem === '' ? 'border-line' : 'border-err'}`}
                        />
                      </td>
                      <td className="py-0.5 pr-2">
                        <input
                          aria-label={`Доля рубежа ${String(number)}`}
                          inputMode="decimal"
                          value={row.share}
                          onChange={(event) => change({ share: event.target.value })}
                          className={`${cell} border-line`}
                        />
                      </td>
                      <td className="pr-2">{price === null ? '—' : priceWords(price)}</td>
                      <td className="pr-2">
                        {quantity === null ? '—' : `${String(Number(quantity.toFixed(6)))} ${coin}`}
                      </td>
                      <td className={`pr-2 font-sans ${state.refused ? 'text-err' : 'text-muted'}`}>
                        {state.text}
                      </td>
                      <td>
                        <Button
                          variant="plain"
                          size="sm"
                          aria-label={`Убрать рубеж ${String(number)}`}
                          onClick={() =>
                            edit({
                              ...current,
                              levels: current.levels.filter((_, at) => at !== index),
                            })
                          }
                        >
                          ×
                        </Button>
                      </td>
                    </RowWithError>
                  );
                })}
              </tbody>
            </table>
          )}
          <span className="flex items-center gap-3">
            {filled.length + current.levels.length === 0 && (
              <span className="font-sans text-muted">рубежей нет</span>
            )}
            <Button
              size="sm"
              onClick={() => {
                added.current += 1;
                edit({
                  ...current,
                  levels: [
                    ...current.levels,
                    { key: `new-${String(added.current)}`, level: null, trigger: '', share: '' },
                  ],
                });
              }}
            >
              + рубеж
            </Button>
          </span>
          {errorOf('levels') !== '' && (
            <span className="font-sans text-err">{errorOf('levels')}</span>
          )}
        </div>
      </Row>
      <Row label="Трейлинг" top>
        <div className="flex flex-col gap-1.5">
          <span className="flex flex-wrap items-center gap-x-4 gap-y-1">
            <label className="flex flex-col gap-0.5 font-sans text-[11px] text-muted">
              Включить после, %
              <span className="flex items-center gap-2 font-mono text-xs text-faint">
                <input
                  inputMode="decimal"
                  aria-label="Включить после, %"
                  value={current.trailingTrigger}
                  onChange={(event) => edit({ ...current, trailingTrigger: event.target.value })}
                  className={`${cell} text-[13px] text-text ${errorOf('trailingTrigger') === '' ? 'border-line' : 'border-err'}`}
                />
                {trailingTrigger !== null && `→ ${priceWords(priceAt(trade, trailingTrigger))}`}
              </span>
            </label>
            <label className="flex flex-col gap-0.5 font-sans text-[11px] text-muted">
              Расстояние, %
              <span className="flex items-center gap-2 font-mono text-xs text-faint">
                <input
                  inputMode="decimal"
                  aria-label="Расстояние, %"
                  value={current.trailingDistance}
                  onChange={(event) => edit({ ...current, trailingDistance: event.target.value })}
                  className={`${cell} text-[13px] text-text ${errorOf('trailingDistance') === '' ? 'border-line' : 'border-err'}`}
                />
                {trailingDistance !== null &&
                  `= ${inPrice(trade, (Number(trade.entryPrice) * trailingDistance) / 100)}`}
              </span>
            </label>
            {isNumber(trade.trailingTrigger) && (
              <span
                className={`font-sans text-xs ${trailingState(trade).refused ? 'text-err' : 'text-muted'}`}
              >
                {trailingState(trade).text}
              </span>
            )}
          </span>
          {['trailingTrigger', 'trailingDistance'].map((field) =>
            errorOf(field) === '' ? null : (
              <span key={field} className="font-sans text-xs text-err">
                {errorOf(field)}
              </span>
            ),
          )}
        </div>
      </Row>
      <div className="flex items-center gap-3">
        <span className="flex-1 text-xs text-muted">
          {filled.length > 0 ? 'Исполненные рубежи не меняются.' : ''}
        </span>
        <Button
          variant="primary"
          disabled={draft === null || invalid || save.isPending}
          onClick={send}
        >
          Сохранить план
        </Button>
      </div>
      {general.map((reason) => (
        <p key={reason} role="alert" className="text-err">
          {reason}
        </p>
      ))}
    </div>
  );
}

/** A row of the table of the levels, and under it the refusal of the server to that row. */
function RowWithError({
  problem,
  children,
}: {
  readonly problem: string;
  readonly children: ReactNode;
}) {
  return (
    <>
      <tr data-testid="level-row">{children}</tr>
      {problem !== '' && (
        <tr>
          <td colSpan={6} className="pb-1 font-sans text-err">
            {problem}
          </td>
        </tr>
      )}
    </>
  );
}

/** The plan of a trade that is not open, as text with no buttons. */
function PlanText({ trade }: { readonly trade: Trade }) {
  const shown = fieldStop(trade);
  const ideaStop = isNumber(shown) ? priceWords(shown) : '—';
  const levels = trade.levels.map((level) => {
    const head = isNumber(level.trigger)
      ? `+${String(Number(level.trigger))} %${isNumber(level.share) ? ` → ${String(Number(level.share))} %` : ''}`
      : `рубеж ${String(level.level)}`;
    const state = levelState(level).text;
    return state === '' ? head : `${head} ${state}`;
  });
  const trailing = isNumber(trade.trailingTrigger)
    ? `после +${String(Number(trade.trailingTrigger))} %${isNumber(trade.trailingDistance) ? `, расстояние ${String(Number(trade.trailingDistance))} %` : ''}`
    : 'не задан';
  return (
    <>
      <Row label={stopLabel(trade)}>{ideaStop}</Row>
      <Row label="Безубыток">{breakevenText(trade)}</Row>
      <Row label="Рубежи">{levels.length === 0 ? 'нет' : levels.join(' · ')}</Row>
      <Row label="Трейлинг">{trailing}</Row>
    </>
  );
}

/** A distance in the price with as many digits as the price of the entry shows: the server puts it on the step of the pair. */
function inPrice(trade: Trade, distance: number): string {
  const digits = (priceWords(trade.entryPrice).split('.')[1] ?? '').length;
  return distance.toFixed(digits);
}
