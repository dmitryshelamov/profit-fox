import type { BookWall } from '@/api/market';

import { coinOf, momentText } from '../format';
import { ageText, bookMoney, lostHint, sideTone, wallStatusWords } from './bookFormat';

/**
 * The width of the card in pixels, as the browser lays it out: its longest rows — the status «ушла из стакана · простояла
 * 11 д» with 25 pixels to spare, «Поставлено 99.9 тыс $ · 1 234 567 890 PEPE» with 29 and «Исполнено · 123 сделки | 99.9
 * тыс $ | 100 %» with 30 — on one line.
 */
export const wallCardWidth = 336;

/**
 * The height of the card in pixels with its bar, as the browser lays it out (224.5): every row of it stays on one line, so
 * it does not change with the wall. The chart keeps the card above its bottom edge by it.
 */
export const wallCardHeight = 225;

/**
 * An amount of dollars of the card (owner's look at the stand 2026-12-13): less than a thousand whole, `96 $`; up to a
 * hundred thousand in thousands with one digit, `13.4 тыс $`, so that the three parts add up to what was placed by eye;
 * more in millions with two digits, `0.10 млн $`, or billions, `2.50 млрд $`. Only the card: `bookMoney` of the tables,
 * tiles and labels stays.
 */
export function wallCardDollars(value: number | string): string {
  const amount = Math.abs(Number(value));
  if (Math.round(amount) < 1e3) {
    return `${Math.round(amount)} $`;
  }

  const thousands = (amount / 1e3).toFixed(1);
  if (Number(thousands) < 100) {
    return `${thousands} тыс $`;
  }

  return amount < 1e5 ? `${(amount / 1e6).toFixed(2)} млн $` : `${bookMoney(value, 2)} $`;
}

/**
 * The shares of the parts of what was placed, whole percents. When the parts add up to what was placed, as the service
 * keeps them, the shares add up to 100 %: the percents left by rounding down go to the largest remainders. Should they
 * not, each is its own honest share of what was placed, not fitted. Nothing placed, `0 %` each.
 */
export function wallCardShares(
  parts: readonly (number | string)[],
  placed: number | string,
): readonly string[] {
  const whole = Number(placed);
  if (!(whole > 0)) {
    return parts.map(() => '0 %');
  }

  const exact = parts.map((part) => (Number(part) / whole) * 100);
  const sum = parts.reduce<number>((total, part) => total + Number(part), 0);
  if (Math.abs(sum - whole) > whole * 1e-9) {
    return exact.map((share) => `${Math.round(share)} %`);
  }

  const shares = exact.map(Math.floor);
  const left = 100 - shares.reduce((total, share) => total + share, 0);
  exact
    .map((share, index) => ({ index, remainder: share - Math.floor(share) }))
    .sort((one, other) => other.remainder - one.remainder || one.index - other.index)
    .slice(0, Math.max(0, left))
    .forEach(({ index }) => (shares[index] = (shares[index] ?? 0) + 1));
  return shares.map((share) => `${share} %`);
}

/** Coins with spaces between the thousands: `3 333`. */
function coins(value: number | string): string {
  return Math.round(Number(value))
    .toString()
    .replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
}

/** The words of the number of trades: `0 сделок`, `1 сделка`, `3 сделки`. */
function tradesText(count: number): string {
  const tens = count % 100;
  const ones = count % 10;
  const word =
    tens >= 11 && tens <= 14
      ? 'сделок'
      : ones === 1
        ? 'сделка'
        : ones >= 2 && ones <= 4
          ? 'сделки'
          : 'сделок';
  return `${count} ${word}`;
}

/**
 * The parts of the bar, in percents of its width: remaining, filled and cancelled of what was placed. The service keeps
 * them adding up to it; should they be more, they share the bar by their sum, so it never runs past its width. Nothing
 * placed, no bar.
 */
export function barParts(wall: BookWall): readonly [number, number, number] | null {
  const parts = [wall.remaining, wall.filled, wall.cancelled].map((part) =>
    Math.max(0, Number(part)),
  );
  const whole = Math.max(
    Number(wall.placed),
    parts.reduce((sum, part) => sum + part, 0),
  );
  if (!(Number(wall.placed) > 0) || !(whole > 0)) {
    return null;
  }

  const [remaining = 0, filled = 0, cancelled = 0] = parts.map((part) => (part / whole) * 100);
  return [remaining, filled, cancelled];
}

/** The fills of the side of a wall and of its other parts: the colours of the tokens of the application. */
function partFills(side: string): readonly [string, string, string] {
  return [side === 'bid' ? 'bg-ok' : 'bg-err', 'bg-text', 'bg-muted'];
}

/**
 * The card of a wall under the cursor (change add-pair-order-book, spec pair-indicators «Карточка стены»; its layout after
 * the owner's word «Да, делать» 2026-12-13, not the tiles 2×2 of mockup 43): the side and the price to the digits of the
 * prices of the walls, the distance from the price of the pair and the status with how long the wall stands or stood; a
 * bar of what remains, was filled and was cancelled; their dollars and shares of what was placed; what was placed in
 * dollars and in coins; the exchange and when the wall came.
 */
export function WallCard({
  symbol,
  wall,
  digits,
}: {
  /** The pair, for the name of its coin. */
  readonly symbol: string;
  readonly wall: BookWall;
  /** The decimals of the prices of the walls (`bookDigits`), as the table of the tab «Стакан» writes them. */
  readonly digits: number;
}) {
  const coin = coinOf(symbol);
  const [word, tone] = wallStatusWords[wall.status] ?? [wall.status, 'text-muted'];
  const distance = Number(wall.distance ?? 0) * 100;
  const open = wall.endedAt === null;
  const fills = partFills(wall.side);
  const bar = barParts(wall);
  const shares = wallCardShares([wall.remaining, wall.filled, wall.cancelled], wall.placed);
  const rows = [
    ['Осталось', wall.remainingUsd],
    [`Исполнено · ${tradesText(Number(wall.fills))}`, wall.filledUsd],
    ['Снято', wall.cancelledUsd],
  ] as const;
  return (
    <div
      role="dialog"
      aria-label="Стена"
      className="pointer-events-none flex flex-col gap-2.5 rounded-[10px] border border-line bg-panel px-3.5 py-3 text-[12px] whitespace-nowrap shadow-lg"
      style={{ width: wallCardWidth }}
    >
      <div className="flex items-baseline justify-between gap-3">
        <span className={`text-[13px] font-semibold ${sideTone(wall.side)}`}>
          {wall.side === 'bid' ? 'Стена покупок' : 'Стена продаж'}
        </span>
        <span aria-label="Цена стены" className="font-mono text-[16px] font-semibold text-text">
          {Number(wall.price).toFixed(digits)}
        </span>
      </div>
      <div className="flex items-center justify-between gap-3">
        <span className="text-muted">{`${distance > 0 ? '+' : ''}${distance.toFixed(1)} % от цены`}</span>
        <span
          aria-label="Статус"
          className={`rounded-[6px] bg-chip px-2 py-0.5 text-[11px] font-semibold ${tone}`}
          title={wall.status === 'lost' ? lostHint : undefined}
        >
          {open
            ? `${word} ${ageText(wall.seconds)}`
            : `${word} · простояла ${ageText(wall.seconds)}`}
        </span>
      </div>
      {bar !== null && (
        <div
          role="img"
          aria-label="Полоса стены"
          className="flex h-1.5 w-full overflow-hidden rounded-full bg-chip"
        >
          {(['remaining', 'filled', 'cancelled'] as const).map((part, index) => (
            <div
              key={part}
              data-part={part}
              className={`h-full ${fills[index]}`}
              style={{ width: `${bar[index]}%` }}
            />
          ))}
        </div>
      )}
      <div
        role="table"
        aria-label="Доли стены"
        className="grid grid-cols-[1fr_auto_auto] items-center gap-x-3 gap-y-1"
      >
        {rows.map(([name, usd], index) => (
          <div key={name} role="row" className="contents">
            <span role="cell" className="flex items-center gap-1.5">
              <span aria-hidden className={`size-2 shrink-0 rounded-[2px] ${fills[index]}`} />
              {name}
            </span>
            <span role="cell" className="text-right font-mono">
              {wallCardDollars(usd)}
            </span>
            <span role="cell" className="text-right font-mono text-muted">
              {shares[index]}
            </span>
          </div>
        ))}
      </div>
      <div className="flex flex-col gap-1 border-t border-line pt-2 text-[11px] text-muted">
        <div className="flex justify-between gap-3">
          <span>Поставлено</span>
          <span className="font-mono text-text">{`${wallCardDollars(wall.placedUsd)} · ${coins(wall.placed)} ${coin}`}</span>
        </div>
        <div className="flex justify-between gap-3">
          <span>Bybit · бессрочный</span>
          <span>{`с ${momentText(wall.startedAt)}`}</span>
        </div>
      </div>
    </div>
  );
}
