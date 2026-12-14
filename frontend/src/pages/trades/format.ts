/** The words of the numbers of «Сделки», «Риск» and the entry dialog (change take-idea-trades). */

import { onDayClockText } from '@/pages/market/format';
import { localClock } from '@/shared/time';

type Value = number | string | null | undefined;

const none = (value: Value): value is null | undefined =>
  value === null || value === undefined || Number.isNaN(Number(value));

/** A number with a space between the thousands: `1 000`, `1 250.40`. */
export function grouped(text: string): string {
  const [whole = '0', fraction] = text.split('.');
  return `${whole.replace(/\B(?=(\d{3})+(?!\d))/g, ' ')}${fraction === undefined ? '' : `.${fraction}`}`;
}

/** An amount of USDT: whole numbers without digits after the point, others with two; `300`, `1 000`, `94.65`. */
export function amountWords(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  return grouped(Number.isInteger(amount) ? String(amount) : amount.toFixed(2));
}

/** A loss as a negative number of two digits: `−4.20`. */
export function lossWords(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Math.abs(Number(value));
  return amount === 0 ? '0.00' : `−${amount.toFixed(2)}`;
}

/** The plural form of a count: one, few, many. */
export function plural(count: number, forms: readonly [string, string, string]): string {
  const last = count % 10;
  const tens = count % 100;
  if (last === 1 && tens !== 11) {
    return forms[0];
  }

  return last >= 2 && last <= 4 && (tens < 12 || tens > 14) ? forms[1] : forms[2];
}

/** A signed number of USDT with two digits: `+1.18`. */
export function signedUsdt(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  return `${amount >= 0 ? '+' : ''}${amount.toFixed(2)}`;
}

/** A percent with its sign and `digits` digits: `+1.2 %`. */
export function signedPercent(percent: Value, digits = 1): string {
  if (none(percent)) {
    return '—';
  }

  const number = Number(percent);
  return `${number >= 0 ? '+' : ''}${number.toFixed(digits)} %`;
}

/** A percent without trailing zeros: `3`, `2.5`. */
export function plainPercent(percent: number): string {
  return String(Number(percent.toFixed(1)));
}

/**
 * A length of time in milliseconds without its empty parts: `1 д 2 ч`, `2 ч`, `4 ч 12 мин`, `45 мин` (change add-trade-window):
 * the days catch a mistyped date in the field of the end.
 */
export function spanText(ms: number): string {
  const minutes = Math.max(0, Math.floor(ms / 60_000));
  const days = Math.floor(minutes / (24 * 60));
  const hours = Math.floor(minutes / 60) % 24;
  const rest = minutes % 60;
  if (days > 0) {
    return hours > 0 ? `${days} д ${hours} ч` : `${days} д`;
  }

  if (hours > 0) {
    return rest > 0 ? `${hours} ч ${rest} мин` : `${hours} ч`;
  }

  return `${rest} мин`;
}

/** The sign of a currency in a sum: `USDT`, `₽`. */
export const currencyWord = (currency: string | null | undefined): string =>
  currency === 'RUB' ? '₽' : 'USDT';

/** A sum with its currency: `9 201 ₽`, `300 USDT`. */
export function moneyWords(value: Value, currency: string | null | undefined): string {
  return none(value) ? '—' : `${amountWords(value)} ${currencyWord(currency)}`;
}

/**
 * A loss as a negative number without the currency: `−4.20` of USDT as before, `−1 200` of roubles — whole roubles without
 * kopecks (change take-moex-idea-trades, spec trade-risk «Состояние набора Т-Инвест»).
 */
export function lossIn(value: Value, currency: string | null | undefined): string {
  if (currency !== 'RUB') {
    return lossWords(value);
  }

  if (none(value)) {
    return '—';
  }

  const amount = Math.abs(Number(value));
  return amount === 0 ? '0' : `−${amountWords(amount)}`;
}

/** A signed result with its currency: `+1.18 USDT` as before, `−28.50 ₽` for roubles with the thousands apart. */
export function signedIn(value: Value, currency: string | null | undefined): string {
  if (currency !== 'RUB') {
    return `${signedUsdt(value)} USDT`;
  }

  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  return `${amount < 0 ? '−' : '+'}${grouped(Math.abs(amount).toFixed(2))} ₽`;
}

/** A count of lots: `3 лота`. */
export const lotsWords = (lots: number): string =>
  `${lots} ${plural(lots, ['лот', 'лота', 'лотов'])}`;

/**
 * The moment the main session opens, said from now: `сегодня в 10:00`, `завтра в 10:00`, else the day of the week and the
 * time (`во вторник в 10:00`), in the zone of the browser.
 */
export function opensWords(ms: Value, now: number): string {
  if (none(ms)) {
    return '';
  }

  const at = new Date(Number(ms));
  const today = new Date(now);
  const midnight = (date: Date) =>
    new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
  const days = Math.round((midnight(at) - midnight(today)) / 86_400_000);
  const clock = localClock(at.getTime());
  if (days === 0) {
    return `сегодня в ${clock}`;
  }

  return days === 1 ? `завтра в ${clock}` : onDayClockText(at.getTime());
}

/**
 * A moment as the value of `<input type="datetime-local">` in the zone of the browser: «2026-11-29T18:00». The year has at
 * least four digits: while the owner types it the field reports «0002-11-29T18:00», and «2-11-29T18:00» would clear it.
 */
export function fieldValue(ms: number): string {
  const at = new Date(ms);
  const two = (value: number) => String(value).padStart(2, '0');
  return `${String(at.getFullYear()).padStart(4, '0')}-${two(at.getMonth() + 1)}-${two(at.getDate())}T${two(at.getHours())}:${two(at.getMinutes())}`;
}
