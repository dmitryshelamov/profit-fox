import type { MarketPair, PairLiquidations, PairLongShort } from '@/api/market';

import {
  changeText,
  changeTone,
  currencySign,
  fundingSumText,
  liquidationText,
  netBuysText,
  pointsText,
  signTone,
  statusTone,
  statusWords,
} from '../format';
import { liquidationDayOf, liquidationNote } from './PairHeader';

/** A row of the summary: its caption, its words and their tone; a row without a value is not shown. */
interface SummaryRow {
  readonly caption: string;
  readonly text: string | null;
  readonly tone: string;
}

/** The window of 24 hours of the answer of a pair: what the summary reads; undefined without it. */
export function dayWindowOf(pair: MarketPair | undefined) {
  return (pair?.windows ?? []).find((window) => Number(window.minutes) === 1440);
}

/**
 * The block «Сводка за 24 ч» of the column of a pair (change redesign-pair-page, spec pair-summary «Сводка за 24 часа»,
 * mockup 34): the status of the window of 24 hours, or «без явного движения» without one, and the rows of the change of
 * the price, the change of the open interest, the net buys, the liquidations with the share of longs, the share of longs
 * of the accounts and the funding paid; a row whose value is empty — liquidations that did not come — is not shown. It
 * reads the windows of the same answers as the header, so it is renewed with it. A share of MOEX (spec pair-page-layout
 * «Раскладка страницы акции») has the rows of the price and the net buys, and no status, which reads the open interest.
 * Nothing without a window of 24 hours.
 */
export function PairSummary({
  pair,
  longShort,
  liquidations,
  now = Date.now(),
}: {
  readonly pair: MarketPair;
  /** The long/short ratio of the pair: its last point and its change of a day (change redesign-pair-page). */
  readonly longShort?: PairLongShort;
  /** The liquidations of the pair: those of its day (change redesign-pair-page). */
  readonly liquidations?: PairLiquidations;
  readonly now?: number;
}) {
  const day = dayWindowOf(pair);
  if (day === undefined) {
    return null;
  }

  const share = pair.exchange === 'tinvest';
  const currency = share ? currencySign(pair.currency).trim() : '$';
  const rows: readonly SummaryRow[] = [
    { caption: 'Цена', text: valueOf(day.change, changeText), tone: changeTone(day.change) },
    ...(share
      ? []
      : [
          {
            caption: 'OI',
            text: valueOf(day.openInterestChange, (value) => changeText(value, 1)),
            tone: changeTone(day.openInterestChange, 1),
          },
        ]),
    {
      caption: 'Чистые покупки',
      text: valueOf(day.netBuys, (value) => `${netBuysText(value)} ${currency}`),
      tone: signTone(day.netBuys),
    },
    ...(share
      ? []
      : [{ caption: 'Ликвидации', text: liquidationsText(liquidations), tone: 'text-text' }]),
    { caption: 'Лонги', text: longsText(longShort, now), tone: 'text-text' },
    ...(share
      ? []
      : [
          {
            caption: 'Фандинг, выплаты',
            text: valueOf(day.fundingSum, fundingSumText),
            tone: fundingSumText(day.fundingSum) === '0' ? 'text-faint' : 'text-warn',
          },
        ]),
  ];
  const shown = rows.filter((row) => row.text !== null);

  return (
    <div className="flex flex-col gap-2">
      {!share && (
        <span
          aria-label="Статус за 24 ч"
          className={`self-start rounded-full bg-panel-2 px-2.5 py-0.5 text-[11px] font-semibold ${statusTone(day.status)}`}
        >
          {day.status === null
            ? 'без явного движения'
            : (statusWords[day.status] ?? 'без явного движения')}
        </span>
      )}
      <dl className="flex flex-col">
        {shown.map((row) => (
          <div
            key={row.caption}
            className="flex items-baseline justify-between gap-3 border-t border-line/60 py-1.5 text-[12px]"
          >
            <dt className="text-muted">{row.caption}</dt>
            <dd className={`font-mono ${row.tone}`}>{row.text}</dd>
          </div>
        ))}
      </dl>
    </div>
  );
}

/**
 * The share of longs of the accounts of the last point with its change of a day: `58 % (+2.1 п.п.)`; null without a point
 * or with one older than 15 minutes, as the tile.
 */
function longsText(ratio: PairLongShort | undefined, now: number): string | null {
  const last = ratio?.last ?? null;
  if (last === null || now - Number(last.time) > 15 * 60_000) {
    return null;
  }

  const day = ratio?.windows.find((window) => Number(window.minutes) === 1440)?.change ?? null;
  const share = `${Math.round(Number(last.long) * 100)} %`;
  return day === null ? share : `${share} (${pointsText(day)})`;
}

/** The liquidations of the day with the share of longs: `10.0 млн $ · лонги 61 %`; null until they come. */
function liquidationsText(liquidations: PairLiquidations | undefined): string | null {
  const day = liquidationDayOf(liquidations);
  if (day === undefined) {
    return null;
  }

  const sum = Number(day.longs) + Number(day.shorts);
  const note = liquidationNote(day);
  const amount = sum === 0 ? '0' : `${liquidationText(sum)} $`;
  return note === null ? amount : `${amount} · ${note}`;
}

/** The words of a value, or null for an empty one: its row is not shown. */
function valueOf<T>(value: T | null | undefined, text: (value: T) => string): string | null {
  return value === null || value === undefined ? null : text(value);
}
