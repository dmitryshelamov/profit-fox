import type { ReactNode } from 'react';

import type {
  MarketPair,
  PairIndicators,
  PairLiquidations,
  PairLongShort,
  PairOrderBook,
} from '@/api/market';

import { IndicatorsNow } from './IndicatorsNow';
import { NoData } from './NoData';
import { levelWalls, PairLevels } from './PairLevels';
import { dayWindowOf, PairSummary } from './PairSummary';

/** A block of the column: its title, what stands on its right, and its rows — or that it has no data. */
function ColumnBlock({
  title,
  children,
}: {
  readonly title: string;
  readonly children?: ReactNode;
}) {
  return (
    <section
      aria-label={title}
      className="flex min-w-0 flex-col gap-3 rounded-[10px] border border-line bg-panel px-4 py-3.5"
    >
      <h2 className="text-[13px] font-bold">{title}</h2>
      {children ?? <NoData />}
    </section>
  );
}

/**
 * The column right of the chart of a pair (spec pair-page-layout «Блоки правой колонки», mockup 34): «Сводка за 24 ч»,
 * «Ключевые уровни» and «Индикаторы сейчас», from the top; on a screen narrower than 1200 pixels it stands under the chart
 * with its blocks in a row («Узкий экран»). A block whose data did not come says so in its place and hides no other.
 *
 * The summary reads the window of 24 hours of the answer of the pair (task 4.9); the levels and the indicators come from
 * their own request (task 8.5) and say that they have no data until it answers, while it still loads and after it fails.
 */
export function PairColumn({
  pair,
  longShort,
  liquidations,
  indicators,
  book,
  className = '',
}: {
  /** The answer of the pair: the summary reads its window of 24 hours. */
  readonly pair?: MarketPair;
  /** The long/short ratio of the pair: the summary reads its last point (change redesign-pair-page). */
  readonly longShort?: PairLongShort;
  /** The liquidations of the pair: the summary reads those of its day (change redesign-pair-page). */
  readonly liquidations?: PairLiquidations;
  /** The key levels and the indicators now of the pair; undefined until they answer and after a failure. */
  readonly indicators?: PairIndicators;
  /**
   * The book of the pair at the step of its threshold (change add-pair-order-book): the walls of the key levels; undefined
   * until it answers, after a failure and on a share.
   */
  readonly book?: PairOrderBook;
  readonly className?: string;
}) {
  const ready = indicators !== undefined && !indicators.loading ? indicators : undefined;
  const price = pair?.price == null ? null : Number(pair.price);
  return (
    <aside
      aria-label="Колонка пары"
      className={`grid grid-cols-3 content-start gap-4 min-[1200px]:grid-cols-1 ${className}`}
    >
      <ColumnBlock title="Сводка за 24 ч">
        {pair !== undefined && dayWindowOf(pair) !== undefined ? (
          <PairSummary pair={pair} longShort={longShort} liquidations={liquidations} />
        ) : undefined}
      </ColumnBlock>
      <ColumnBlock title="Ключевые уровни">
        {(() => {
          if (price === null || price <= 0) {
            return undefined;
          }

          // The walls do not wait for the levels of the candles (spec pair-summary «Обновление стен в ключевых уровнях»,
          // second review, finding I): they stand while those load or after they failed.
          const levels = ready?.levels ?? [];
          const walls =
            book && book.time !== null
              ? levelWalls(
                  book.walls,
                  book.wallThreshold === null ? null : Number(book.wallThreshold),
                  price,
                )
              : [];
          return levels.length > 0 || walls.length > 0 ? (
            <PairLevels levels={levels} walls={walls} price={price} />
          ) : undefined;
        })()}
      </ColumnBlock>
      <ColumnBlock title="Индикаторы сейчас">
        {ready && ready.rsi.length > 0 ? <IndicatorsNow indicators={ready} /> : undefined}
      </ColumnBlock>
    </aside>
  );
}
