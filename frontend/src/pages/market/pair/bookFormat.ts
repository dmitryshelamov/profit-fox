/**
 * The words of the numbers of the order book (change add-pair-order-book, mockups 37 and 43): sizes in millions of dollars
 * with one decimal, steps on two significant digits, ages in the largest whole unit, the reach of the book in percents.
 */

type Value = number | string | null | undefined;

const none = (value: Value): value is null | undefined =>
  value === null || value === undefined || Number.isNaN(Number(value));

/**
 * An amount of dollars of the book without its sign: from a tenth of a million in millions with `digits` decimals —
 * `0.8 млн`, `11.5 млн`, `0.80 млн` —, past a billion in billions, under a tenth of a million in whole thousands and under a
 * thousand as it is; a dash for none.
 */
export function bookMoney(value: Value, digits = 1): string {
  if (none(value)) {
    return '—';
  }

  const amount = Math.abs(Number(value));
  if (Number((amount / 1e6).toFixed(digits)) >= 1000) {
    return `${(amount / 1e9).toFixed(2)} млрд`;
  }

  if (amount >= 1e5) {
    return `${(amount / 1e6).toFixed(digits)} млн`;
  }

  return amount >= 1e3 ? `${Math.round(amount / 1e3)} тыс` : String(Math.round(amount));
}

/** A step of the smallest wall on two significant digits: `0.81 млн`, `1.6 млн`, `81 млн`, `20 тыс`. */
export function stepText(value: number | string): string {
  const amount = Number(value);
  return amount >= 1e5
    ? `${Number((amount / 1e6).toPrecision(2))} млн`
    : `${Number((amount / 1e3).toPrecision(2))} тыс`;
}

/** How long a wall stands, in the largest whole unit (spec pair-order-book «Срок стены»): `40 мин`, `2 ч`, `2 д`. */
export function ageText(seconds: number | string): string {
  const value = Math.max(0, Number(seconds));
  if (value < 3600) {
    return `${Math.floor(value / 60)} мин`;
  }

  return value < 86_400 ? `${Math.floor(value / 3600)} ч` : `${Math.floor(value / 86_400)} д`;
}

/**
 * How long a wall stood (mockup 37, column «Простояла»): `48 мин`, `3 ч`, `2 ч 05 мин`, `1 д` — minutes under an hour,
 * hours and minutes under a day, whole days past it.
 */
export function stoodText(seconds: number | string): string {
  const value = Math.max(0, Number(seconds));
  if (value < 3600 || value >= 86_400) {
    return ageText(value);
  }

  const minutes = Math.floor((value % 3600) / 60);
  const hours = `${Math.floor(value / 3600)} ч`;
  return minutes === 0 ? hours : `${hours} ${String(minutes).padStart(2, '0')} мин`;
}

/** The words of the status of a wall (spec pair-order-book «Статус стены») and their tones. */
export const wallStatusWords: Readonly<Record<string, readonly [string, string]>> = {
  standing: ['стоит', 'text-muted'],
  filled: ['исполнена', 'text-ok'],
  cancelled: ['снята', 'text-warn'],
  outOfView: ['ушла из стакана', 'text-faint'],
  lost: ['потеряна', 'text-faint'],
};

/** The hint of a lost wall (scenario «Потерянная стена»). */
export const lostHint = 'Потеряна: связь с биржей рвалась, конец стены не видели';

/** The reach of the book, a fraction of the mid, as a percent with up to two decimals: `±0.21 %`, `±1.4 %`. */
export function reachText(value: number | string): string {
  return `±${Number((Number(value) * 100).toFixed(2))} %`;
}

/** The name of a band of `percent` percents: `±0.5 %`. */
export function bandName(percent: number | string): string {
  return `±${Number(percent)} %`;
}

/** The decimals the prices of the book take: as many as the longest of them has, two at least. */
export function bookDigits(prices: readonly (number | string)[]): number {
  return Math.min(
    8,
    Math.max(2, ...prices.map((price) => String(Number(price)).split('.')[1]?.length ?? 0)),
  );
}

/** The words of a side of the book: `покупка`, `продажа`. */
export function sideWord(side: string): string {
  return side === 'bid' ? 'покупка' : 'продажа';
}

/** The tone of a side of the book: the bids green, the asks red. */
export function sideTone(side: string): string {
  return side === 'bid' ? 'text-ok' : 'text-err';
}
