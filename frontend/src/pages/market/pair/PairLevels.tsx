import type { KeyLevel } from '@/api/market';

import { changeText, priceWords, signTone } from '../format';

/** The names of the terms of a level (spec pair-summary «Ключевые уровни по свечам»). */
const termNames: Readonly<Record<number, string>> = { 1: '24 ч', 7: '7 д', 30: '30 д' };

/** The name of a level: `макс 7 д · 30 д` for one price that is the high of both terms. */
export function levelName(level: KeyLevel): string {
  const side = level.marks[0]?.side === 'low' ? 'мин' : 'макс';
  const terms = level.marks.map((mark) => termNames[Number(mark.days)] ?? `${mark.days} д`);
  return `${side} ${terms.join(' · ')}`;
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
  price,
}: {
  readonly levels: readonly KeyLevel[];
  /** The price now, as the header shows it. */
  readonly price: number;
}) {
  const digits = digitsOf([price, ...levels.map((level) => Number(level.price))]);
  const above = levels.filter((level) => Number(level.price) >= price);
  const below = levels.filter((level) => Number(level.price) < price);
  const row = (level: KeyLevel) => {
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
