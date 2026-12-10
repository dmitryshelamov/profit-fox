/**
 * The words of the numbers of «Рынок», «Идеи» and the page of a pair (change add-ideas-and-market): the API gives shares,
 * the page shows percents; amounts of USDT go in millions and billions; moments are in the zone of the browser.
 */

import { localClock, localClockSeconds, localMoment } from '@/shared/time';

type Value = number | string | null | undefined;

const none = (value: Value): value is null | undefined =>
  value === null || value === undefined || Number.isNaN(Number(value));

/** A share as a percent with its sign: `+0.21 %`; a dash for none. */
export function changeText(value: Value, digits = 2): string {
  if (none(value)) {
    return '—';
  }

  // A change that rounds to zero has no sign (review of the stand): `0.00 %`, not `-0.00 %`.
  const percent = Number((Number(value) * 100).toFixed(digits));
  return percent === 0
    ? `${(0).toFixed(digits)} %`
    : `${percent > 0 ? '+' : ''}${percent.toFixed(digits)} %`;
}

/** The tone of a change as {@link changeText} writes it: none for one that rounds to zero. */
export function changeTone(value: Value, digits = 2): string {
  return none(value) ? 'text-text' : signTone(Number((Number(value) * 100).toFixed(digits)));
}

/** A rate of funding as a percent with four digits: `0.0100 %`. */
export function rateText(value: Value): string {
  return none(value) ? '—' : `${(Number(value) * 100).toFixed(4)} %`;
}

/** An amount of USDT in billions or millions: `12.4 млрд`, `842 млн`. */
export function amountText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  const billions = amount / 1e9;
  if (Math.abs(billions) >= 1) {
    return `${billions.toFixed(billions >= 10 ? 1 : 2)} млрд`;
  }

  const millions = amount / 1e6;
  return Math.abs(millions) >= 1
    ? `${Math.round(millions)} млн`
    : `${(amount / 1e3).toFixed(0)} тыс`;
}

/**
 * An amount without its sign (change redesign-pair-page): past a billion in billions with two decimals, past a million in
 * millions with `millionDigits` decimals, past a thousand in whole thousands, and under a thousand whole, as it is — trailing
 * zeros dropped: `3.1 млрд`, `98 млн`, `4.78 млн`, `412 тыс`, `477`.
 */
export function sizeText(amount: number, millionDigits = 0): string {
  const size = Math.abs(amount);
  const trimmed = (value: number, digits: number) => String(Number(value.toFixed(digits)));
  // The unit is that of the rounded amount (review of group 5): 999 999 is `1 млн`, not `1000 тыс`.
  if (Number((size / 1e6).toFixed(millionDigits)) >= 1000) {
    return `${trimmed(size / 1e9, 2)} млрд`;
  }

  if (Math.round(size / 1e3) >= 1000) {
    return `${trimmed(size / 1e6, millionDigits)} млн`;
  }

  return Math.round(size) >= 1e3 ? `${Math.round(size / 1e3)} тыс` : `${Math.round(size)}`;
}

/**
 * The net buys of a window with their sign (change redesign-pair-page, mockup 34): from a tenth of a million in millions
 * with one decimal, without a trailing `.0` — `-0.8 млн`, `+28.8 млн`, `+62 млн`, `+124 млн` —, in billions past a
 * billion; under a tenth of a million in thousands, as the amounts — `+17 тыс` —, and under a thousand as they are. An
 * even zero is `0`.
 */
export function netBuysText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  if (amount === 0) {
    return '0';
  }

  const sign = amount > 0 ? '+' : '-';
  const size = Math.abs(amount);
  // The unit is that of the rounded amount (review of group 5): 999.96 million is `1.00 млрд`, not `1000 млн`.
  const millions = Math.round(size / 1e5) / 10;
  const shown = millions >= 100 ? Math.round(millions) : millions;
  if (shown >= 1000) {
    return `${sign}${(size / 1e9).toFixed(2)} млрд`;
  }

  if (Math.round(size / 1e3) >= 100) {
    return `${sign}${shown} млн`;
  }

  return `${sign}${sizeText(size)}`;
}

/**
 * An amount of liquidations in USDT (change redesign-pair-page, spec pair-liquidations): `10.0 млн` with one decimal from a
 * million, `550 тыс` from a thousand, the number below it, `0` without any; a dash for none.
 */
export function liquidationText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  // The unit is that of the rounded amount (review of group 5): 999 999 is `1.0 млн`, not `1000 тыс`.
  const amount = Math.abs(Number(value));
  if (Number((amount / 1e6).toFixed(1)) >= 1000) {
    return `${(amount / 1e9).toFixed(2)} млрд`;
  }

  if (Math.round(amount / 1e3) >= 1000) {
    return `${(amount / 1e6).toFixed(1)} млн`;
  }

  return Math.round(amount) >= 1e3 ? `${Math.round(amount / 1e3)} тыс` : String(Math.round(amount));
}

/** The share of longs in the liquidations, `лонги 61 %`; null when nothing was liquidated. */
export function liquidationLongsText(longs: Value, shorts: Value): string | null {
  const sum = Number(longs ?? 0) + Number(shorts ?? 0);
  return sum > 0 ? `лонги ${Math.round((Number(longs) / sum) * 100)} %` : null;
}

/** A change of a share in percentage points with its sign and one decimal: `+2.1 п.п.`; a dash for none. */
export function pointsText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  // A change that rounds to zero has no sign (review of the stand): `0.0 п.п.`.
  const points = Number((Number(value) * 100).toFixed(1));
  return points === 0 ? '0.0 п.п.' : `${points > 0 ? '+' : '-'}${Math.abs(points).toFixed(1)} п.п.`;
}

/** The tone of a change in points as {@link pointsText} writes it: none for one that rounds to zero. */
export function pointsTone(value: Value): string {
  return changeTone(value, 1);
}

/** The words of the status of a window or of a day (change redesign-pair-page, spec pair-summary «Статус по цене и OI»). */
export const statusWords: Readonly<Record<string, string>> = {
  longsOpening: 'набор лонгов',
  shortsOpening: 'набор шортов',
  shortsClosing: 'закрытие шортов',
  longsClosing: 'закрытие лонгов',
};

/** The tone of a status: by the side of the price — green as it rose, red as it fell. */
export function statusTone(status: string | null | undefined): string {
  return status === 'longsOpening' || status === 'shortsClosing'
    ? 'text-ok'
    : status === 'shortsOpening' || status === 'longsClosing'
      ? 'text-err'
      : 'text-faint';
}

/** The sign of the currency of a share (change add-moex-shares): `₽` for roubles; nothing for USDT, as before. */
export function currencySign(currency: string | null | undefined): string {
  return currency === 'RUB' ? ' ₽' : '';
}

/** A price in its currency: `301.50 ₽` for a share, `238.42` for a pair (change add-moex-shares). */
export function priceIn(value: Value, currency: string | null | undefined): string {
  const text = priceWords(value);
  return text === '—' ? text : `${text}${currencySign(currency)}`;
}

/** An amount in its currency: `12.4 млрд ₽` for a share, `842 млн` of USDT for a pair (change add-moex-shares). */
export function amountIn(value: Value, currency: string | null | undefined): string {
  const text = amountText(value);
  return text === '—' ? text : `${text}${currencySign(currency)}`;
}

/** A price as the exchange writes it, without trailing zeros past its digits. */
export function priceWords(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const price = Number(value);
  const size = Math.abs(price);
  const digits = size >= 1000 ? 1 : size >= 100 ? 2 : size >= 1 ? 4 : 6;
  const [whole = '', fraction] = price.toFixed(digits).split('.');
  return `${whole.replace(/\B(?=(\d{3})+(?!\d))/g, ' ')}${fraction === undefined ? '' : `.${fraction}`}`;
}

/** A moment in milliseconds as «22.11 14:30», in the zone of the browser. */
export function momentText(ms: Value): string {
  return none(ms) ? '—' : localMoment(Number(ms));
}

/** A moment in milliseconds as «14:32:05», in the zone of the browser. */
export function clockText(ms: Value): string {
  return none(ms) ? '—' : localClockSeconds(Number(ms));
}

/** A length of time in milliseconds as «1 ч 58 мин» or «43 мин». */
export function leftText(ms: number): string {
  const minutes = Math.max(0, Math.floor(ms / 60_000));
  const hours = Math.floor(minutes / 60);
  return hours > 0 ? `${hours} ч ${minutes % 60} мин` : `${minutes} мин`;
}

/** The tone of a signed number: green above zero, red below, plain at zero or none. */
export function signTone(value: Value): string {
  return none(value) || Number(value) === 0
    ? 'text-text'
    : Number(value) > 0
      ? 'text-ok'
      : 'text-err';
}

/** An amount with two digits and its sign: `-86.52`. */
export function signedAmount(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  return `${amount >= 0 ? '+' : ''}${amount.toFixed(2)}`;
}

/** An amount with its sign and the sign of its currency: `+120 ₽`; whole roubles without kopecks, USDT as `signedAmount`. */
export function signedMoney(value: Value, currency: string | null | undefined): string {
  if (none(value)) {
    return '—';
  }

  if (currency !== 'RUB') {
    return signedAmount(value);
  }

  const amount = Number(value);
  const text = Number.isInteger(amount) ? String(Math.abs(amount)) : Math.abs(amount).toFixed(2);
  return `${amount < 0 ? '-' : '+'}${text} ₽`;
}

/** The days of the week as «вт», from Sunday, as `Date.getDay` counts them. */
const dayShort = ['вс', 'пн', 'вт', 'ср', 'чт', 'пт', 'сб'];

/** A moment as «вт 12:00»: the short day of the week and the time, in the zone of the browser. */
export function dayClockText(ms: number): string {
  return `${dayShort[new Date(ms).getDay()]} ${localClock(ms)}`;
}

/** Trading time left, in milliseconds, as «2 ч торгов», «1 ч 30 мин торгов» or «45 мин торгов». */
export function tradingLeftText(ms: number): string {
  const minutes = Math.max(0, Math.floor(ms / 60_000));
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  const parts = [
    ...(hours > 0 ? [`${hours} ч`] : []),
    ...(rest > 0 || hours === 0 ? [`${rest} мин`] : []),
  ];
  return `${parts.join(' ')} торгов`;
}

// The days of the week as «откроются во вторник», from Sunday, as `Date.getDay` counts them.
const onDay = [
  'в воскресенье',
  'в понедельник',
  'во вторник',
  'в среду',
  'в четверг',
  'в пятницу',
  'в субботу',
];

/** A moment as «во вторник в 10:00»: the day of the week and the time, in the zone of the browser. */
export function onDayClockText(ms: number): string {
  return `${onDay[new Date(ms).getDay()]} в ${localClock(ms)}`;
}

/**
 * The state of the trading of a share (change add-moex-shares, spec market-overview «Страница акции»): «идут торги» in the
 * main session, else «торги закрыты» with the day and the time of the next open in the zone of the browser when the
 * schedule knows it.
 */
export function tradingText(
  trading:
    { readonly open: boolean; readonly nextOpen?: number | string | null } | null | undefined,
): string {
  if (trading?.open === true) {
    return 'идут торги';
  }

  if (trading?.nextOpen === null || trading?.nextOpen === undefined) {
    return 'торги закрыты';
  }

  const next = Number(trading.nextOpen);
  return `торги закрыты · откроются ${onDay[new Date(next).getDay()]} в ${localClock(next)}`;
}

/**
 * The age of an event of the pump (change add-pump-events, spec pump-events «Колонка „Памп“ в „Рынке“»): «сейчас» under
 * a minute, then whole minutes under an hour, then whole hours.
 */
export function pumpAgeText(ms: number): string {
  if (ms < 60_000) {
    return 'сейчас';
  }

  return ms < 3_600_000 ? `${Math.floor(ms / 60_000)} мин` : `${Math.floor(ms / 3_600_000)} ч`;
}

/** The badge of an event of the pump: its rise in whole percent and its age, «🚀 +34 % · 12 мин». */
export function pumpBadgeText(rise: number, ageMs: number): string {
  const percent = Math.round(rise * 100);
  return `🚀 ${percent >= 0 ? '+' : ''}${percent} % · ${pumpAgeText(ageMs)}`;
}

/** The change of the price since an event of the pump, a tenth of a percent with a comma: «с тех пор +11,9 %». */
export function pumpSinceText(eventPrice: Value, price: Value): string {
  if (none(eventPrice) || none(price) || Number(eventPrice) === 0) {
    return '';
  }

  const percent = (Number(price) / Number(eventPrice) - 1) * 100;
  return `с тех пор ${percent >= 0 ? '+' : ''}${percent.toFixed(1).replace('.', ',')} %`;
}

/**
 * A count, as the volume of a window in coins (change add-pair-window-stats): three digits in thousands, millions or
 * billions from one of each, `756 тыс`, `10.9 млн`; a small count as it is. The scale is taken after the rounding, so
 * `999 600` reads `1.00 млн`, not `1000 тыс`.
 */
export function countText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const count = Number(value);
  // Three significant digits, the places chosen by the rounded amount: 99.96 reads 100, 9.996 reads 10.0.
  const three = (amount: number) =>
    amount.toFixed(Math.abs(amount) >= 99.95 ? 0 : Math.abs(amount) >= 9.995 ? 1 : 2);
  const scales = [
    { size: 1e3, word: 'тыс' },
    { size: 1e6, word: 'млн' },
    { size: 1e9, word: 'млрд' },
  ] as const;
  if (count === 0) {
    return '0';
  }

  // The largest scale the count reaches, then up while the rounded amount reads a thousand of it.
  let scale: { readonly size: number; readonly word: string } = { size: 1, word: '' };
  for (const next of scales) {
    if (Math.abs(count) >= next.size || Math.abs(Number(three(count / scale.size))) >= 1000) {
      scale = next;
    }
  }

  return scale.word === '' ? three(count) : `${three(count / scale.size)} ${scale.word}`;
}

/** The share of the volume the buyers started in whole percent: `58 %`; a dash for none. */
export function buyShareText(value: Value): string {
  return none(value) ? '—' : `${Math.round(Number(value) * 100)} %`;
}

/** The tone of the share of buys by its whole percent: green above 50 %, red below, plain at 50 % or none. */
export function buyShareTone(value: Value): string {
  if (none(value)) {
    return 'text-text';
  }

  const percent = Math.round(Number(value) * 100);
  return percent === 50 ? 'text-text' : percent > 50 ? 'text-ok' : 'text-err';
}

/**
 * The sum of the funding payments of a window as a percent with its sign and four digits; `0` for a window without one and
 * for a sum that rounds to `0.0000 %`.
 */
export function fundingSumText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const percent = Number(value) * 100;
  const digits = percent.toFixed(4);
  return Number(digits) === 0 ? '0' : `${percent > 0 ? '+' : ''}${digits} %`;
}

/** The coin of a USDT pair: its symbol without `USDT`. */
export function coinOf(symbol: string): string {
  return symbol.endsWith('USDT') ? symbol.slice(0, -4) : symbol;
}
