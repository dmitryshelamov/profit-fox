import type { BookWall, KeyLevel } from '@/api/market';

import { changeText, priceWords, signTone } from '../format';
import { ageText, bookMoney } from './bookFormat';

/** The names of the terms of a level (spec pair-summary «Ключевые уровни по свечам»). */
const termNames: Readonly<Record<number, string>> = { 1: '24 ч', 7: '7 д', 30: '30 д' };

/** The name of a level: `макс 7 д · 30 д` for one price that is the high of both terms. */
export function levelName(level: KeyLevel): string {
  const side = level.marks[0]?.side === 'low' ? 'мин' : 'макс';
  const terms = level.marks.map((mark) => termNames[Number(mark.days)] ?? `${mark.days} д`);
  return `${side} ${terms.join(' · ')}`;
}

/** How many walls of each side the block shows (spec pair-summary «Стены в ключевых уровнях»). */
const wallsPerSide = 3;

/**
 * The walls the block shows (change add-pair-order-book, spec pair-summary «Стены в ключевых уровнях»): of the open walls
 * of the book not smaller than the threshold of the pair, the three asks and the three bids nearest to `price`.
 */
export function levelWalls(
  walls: readonly BookWall[],
  threshold: number | null,
  price: number,
): BookWall[] {
  const large = walls.filter((wall) => threshold !== null && Number(wall.size) >= threshold);
  const nearest = (side: string) =>
    large
      .filter((wall) => wall.side === side)
      .sort(
        (left, right) =>
          Math.abs(Number(left.price) - price) - Math.abs(Number(right.price) - price),
      )
      .slice(0, wallsPerSide);
  return [...nearest('ask'), ...nearest('bid')];
}

/** How many digits past the point the prices of the block take: as many as the longest of them has. */
function digitsOf(prices: readonly number[]): number {
  return Math.max(0, ...prices.map((price) => priceWords(price).split('.')[1]?.length ?? 0));
}

/**
 * The block «Ключевые уровни» of the column of a pair (change redesign-pair-page, spec pair-summary «Ключевые уровни по
 * свечам», mockup 34): the highs and lows of 24 hours, 7 and 30 days from the highest down, the price now between them,
 * and the distance from it to each level, counted on the price of the header so that the row of the price stands where
 * it is now. A price that is several levels is one row with all their names.
 */
export function PairLevels({
  levels,
  walls = [],
  price,
}: {
  readonly levels: readonly KeyLevel[];
  /**
   * The walls of the book among the levels (change add-pair-order-book, design.md, decision 5): from the read of the book
   * of the page, renewed with it, without waiting for the levels of the candles.
   */
  readonly walls?: readonly BookWall[];
  /** The price now, as the header shows it. */
  readonly price: number;
}) {
  const digits = digitsOf([
    price,
    ...levels.map((level) => Number(level.price)),
    ...walls.map((wall) => Number(wall.price)),
  ]);
  type Row = { readonly level: KeyLevel } | { readonly wall: BookWall };
  const priceOf = (item: Row) => Number('level' in item ? item.level.price : item.wall.price);
  const rows: Row[] = [
    ...levels.map((level) => ({ level })),
    ...walls.map((wall) => ({ wall })),
  ].sort((left, right) => priceOf(right) - priceOf(left));
  const above = rows.filter((item) => priceOf(item) >= price);
  const below = rows.filter((item) => priceOf(item) < price);
  const row = (item: Row) => {
    if ('wall' in item) {
      const wall = item.wall;
      const distance = Number(wall.price) / price - 1;
      return (
        <li
          key={`wall:${wall.side}:${wall.price}`}
          className="grid grid-cols-[4.5rem_1fr_auto] items-baseline gap-2 py-1.5 text-[12px]"
        >
          <span className={`font-mono ${signTone(distance)}`}>{changeText(distance, 1)}</span>
          <span className="flex flex-col">
            <span className={wall.side === 'bid' ? 'text-ok' : 'text-err'}>
              {wall.side === 'bid' ? 'Стена покупок' : 'Стена продаж'}
            </span>
            <span className="text-[11px] text-faint">
              {`стакан · ${bookMoney(wall.size)} $ · стоит ${ageText(wall.seconds)}`}
            </span>
          </span>
          <span className="font-mono text-text">{Number(wall.price).toFixed(digits)}</span>
        </li>
      );
    }

    const level = item.level;
    const distance = Number(level.price) / price - 1;
    return (
      <li
        key={`${level.price}`}
        className="grid grid-cols-[4.5rem_1fr_auto] items-baseline gap-2 py-1.5 text-[12px]"
      >
        <span className={`font-mono ${signTone(distance)}`}>{changeText(distance, 1)}</span>
        <span className="text-text">{levelName(level)}</span>
        <span className="font-mono text-text">{Number(level.price).toFixed(digits)}</span>
      </li>
    );
  };

  return (
    <div className="flex flex-col">
      <div className="flex justify-between text-[11px] text-faint">
        <span>от цены</span>
        <span>цена</span>
      </div>
      <ol aria-label="Уровни" className="flex flex-col">
        {above.map(row)}
        <li className="grid grid-cols-[4.5rem_1fr_auto] items-baseline gap-2 rounded-md bg-panel-2 py-1.5 text-[12px]">
          <span className="text-muted">сейчас</span>
          <span className="font-semibold text-text">Текущая цена</span>
          <span className="font-mono font-semibold text-text">{price.toFixed(digits)}</span>
        </li>
        {below.map(row)}
      </ol>
    </div>
  );
}
