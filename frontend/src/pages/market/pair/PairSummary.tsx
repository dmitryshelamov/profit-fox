import type { MarketPair, PairLiquidations, PairLongShort } from '@/api/market';

import {
  changeText,
  changeTone,
  currencySign,
  fundingSumText,
  liquidationText,
  netBuysText,
  signTone,
  statusTone,
  statusWords,
} from '../format';
import { liquidationDayOf } from './PairHeader';

/**
 * A row of the summary: its caption, its words and their tone, and the explanation under it, if any; a row without a value
 * is not shown.
 */
interface SummaryRow {
  readonly caption: string;
  readonly text: string | null;
  readonly tone: string;
  readonly note?: string | null;
}

/** What the crowd does by the status of the window of 24 hours (spec «Пояснения цены, лонгов и фандинга в сводке»). */
const statusNotes: Readonly<Record<string, string>> = {
  longsOpening: 'лонги набирают позиции',
  shortsOpening: 'шорты набирают позиции',
  shortsClosing: 'шорты закрывают позиции',
  longsClosing: 'лонги закрывают позиции',
};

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
    {
      caption: 'Цена',
      text: valueOf(day.change, changeText),
      tone: changeTone(day.change),
      note: day.status == null ? null : (statusNotes[day.status] ?? null),
    },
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
      note: buysNote(day.buyShare),
    },
    ...(share
      ? []
      : [
          {
            caption: 'Ликвидации',
            text: liquidationsText(liquidations),
            tone: 'text-text',
            note: liquidationsNote(liquidations),
          },
        ]),
    {
      caption: 'Лонги',
      text: longsText(longShort, now),
      tone: 'text-text',
      note: longsNote(longShort),
    },
    ...(share
      ? []
      : [
          {
            caption: 'Фандинг, выплаты',
            text: valueOf(day.fundingSum, fundingSumText),
            tone: fundingSumText(day.fundingSum) === '0' ? 'text-faint' : 'text-warn',
            note: fundingNote(day.fundingSum),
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
            className="grid grid-cols-[1fr_auto] items-baseline gap-x-3 border-t border-line/60 py-1.5 text-[12px]"
          >
            <dt className="text-muted">{row.caption}</dt>
            <dd className={`font-mono ${row.tone}`}>{row.text}</dd>
            {row.note != null && (
              // The explanation, a quiet second line under the caption (mockup 34).
              <dd aria-label="Пояснение" className="col-span-2 text-[11px] leading-4 text-faint">
                {row.note}
              </dd>
            )}
          </div>
        ))}
      </dl>
    </div>
  );
}

/**
 * The share of longs of the accounts of the last point: `58 %`; null without a point or with one older than 15 minutes,
 * as the tile.
 */
function longsText(ratio: PairLongShort | undefined, now: number): string | null {
  const last = ratio?.last ?? null;
  if (last === null || now - Number(last.time) > 15 * 60_000) {
    return null;
  }

  return `${Math.round(Number(last.long) * 100)} %`;
}

/**
 * Under the longs: «аккаунтов в лонге, сутки назад 54 %» — the last share less its change of the window of 24 hours —, or
 * «аккаунтов в лонге» without that change.
 */
function longsNote(ratio: PairLongShort | undefined): string | null {
  const last = ratio?.last ?? null;
  if (last === null) {
    return null;
  }

  const day = ratio?.windows.find((window) => Number(window.minutes) === 1440)?.change ?? null;
  return day === null
    ? 'аккаунтов в лонге'
    : `аккаунтов в лонге, сутки назад ${Math.round((Number(last.long) - Number(day)) * 100)} %`;
}

/** The liquidations of the day: `10.0 млн $`, `0` for none; null until they come. */
function liquidationsText(liquidations: PairLiquidations | undefined): string | null {
  const day = liquidationDayOf(liquidations);
  if (day === undefined) {
    return null;
  }

  const sum = Number(day.longs) + Number(day.shorts);
  return sum === 0 ? '0' : `${liquidationText(sum)} $`;
}

/**
 * Under the liquidations: the shares of longs and shorts, «лонги 61 %, шорты 39 %», and «неполные» for a day heard not
 * wholly; under a zero «неполные» alone, or nothing for a day heard wholly.
 */
function liquidationsNote(liquidations: PairLiquidations | undefined): string | null {
  const day = liquidationDayOf(liquidations);
  if (day === undefined) {
    return null;
  }

  // A zero heard not wholly keeps «неполные» (review of group 11).
  const sum = Number(day.longs) + Number(day.shorts);
  if (sum === 0) {
    return day.incomplete ? 'неполные' : null;
  }

  const longs = Math.round((Number(day.longs) / sum) * 100);
  const shares = `лонги ${longs} %, шорты ${100 - longs} %`;
  return day.incomplete ? `${shares} · неполные` : shares;
}

/**
 * Under the net buys: the share of buys of the window of 24 hours in whole percent and its word, chosen by the percent
 * shown (spec «Пояснения покупок и ликвидаций в сводке»); nothing without the share.
 */
function buysNote(buyShare: number | string | null | undefined): string | null {
  if (buyShare == null) {
    return null;
  }

  const percent = Math.round(Number(buyShare) * 100);
  const word =
    percent >= 55
      ? 'покупок заметно больше'
      : percent > 50
        ? 'покупок чуть больше продаж'
        : percent === 50
          ? 'поровну'
          : percent > 45
            ? 'продаж чуть больше покупок'
            : 'продаж заметно больше';
  return `покупки ${percent} % оборота · ${word}`;
}

/** Under the funding: who pays whom by the sign of the sum of the payments of the day; nothing for zero. */
function fundingNote(sum: number | string | null | undefined): string | null {
  if (sum == null || Number(sum) === 0) {
    return null;
  }

  return Number(sum) > 0 ? 'лонги платят шортам' : 'шорты платят лонгам';
}

/** The words of a value, or null for an empty one: its row is not shown. */
function valueOf<T>(value: T | null | undefined, text: (value: T) => string): string | null {
  return value === null || value === undefined ? null : text(value);
}
