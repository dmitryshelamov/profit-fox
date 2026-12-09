import type { ReactNode } from 'react';

import type { MarketPair, PairLongShort } from '@/api/market';

import { NoData } from './NoData';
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
 * their request (task 8.5) and until then say that they have no data.
 */
export function PairColumn({
  pair,
  longShort,
  className = '',
}: {
  /** The answer of the pair: the summary reads its window of 24 hours. */
  readonly pair?: MarketPair;
  /** The long/short ratio of the pair: the summary reads its last point (change redesign-pair-page). */
  readonly longShort?: PairLongShort;
  readonly className?: string;
}) {
  return (
    <aside
      aria-label="Колонка пары"
      className={`grid grid-cols-3 content-start gap-4 min-[1200px]:grid-cols-1 ${className}`}
    >
      <ColumnBlock title="Сводка за 24 ч">
        {pair !== undefined && dayWindowOf(pair) !== undefined ? (
          <PairSummary pair={pair} longShort={longShort} />
        ) : undefined}
      </ColumnBlock>
      <ColumnBlock title="Ключевые уровни" />
      <ColumnBlock title="Индикаторы сейчас" />
    </aside>
  );
}
